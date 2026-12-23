using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;
using CodeBreaker.Sandbox.Security;
using CodeBreaker.Shared.Contracts;
using CodeBreaker.Shared.Models;

namespace CodeBreaker.Sandbox;

public sealed class SandboxExecutor(SandboxOptions options) : ISandboxExecutor
{
    // Bound the number of simultaneous compilers, including sample runs.
    private readonly SemaphoreSlim slots = new(Math.Clamp(Environment.ProcessorCount / 2, 1, 4));
    private const int DefaultTimeoutMs = 3000;
    private const int DefaultMemoryLimitMb = 128;
    private const int MaxStderrLength = 1000;
    private const int MemoryMonitorIntervalMs = 50;

    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true
    };

    private readonly SandboxOptions _options = options ?? new SandboxOptions();

    public SandboxExecutor() : this(new SandboxOptions())
    {
    }

    public async Task<SandboxExecutionResult> ExecuteAsync(SandboxRequest request, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(request.PlayerCode))
            return CreateError("CompilationError", "Код решения пуст.");

        // 1. Проверка безопасности (AST) до старта процесса или контейнера
        var (isSafe, errorMessage) = AstSecurityValidator.Validate(request.PlayerCode);
        if (!isSafe)
        {
            return CreateError(
                "SecurityViolation",
                string.IsNullOrWhiteSpace(errorMessage)
                    ? "Обнаружена запрещённая конструкция или обращение к недоступному API."
                    : errorMessage);
        }

        request = request with
        {
            TimeLimitMs = request.TimeLimitMs > 0 ? Math.Min(5000, request.TimeLimitMs) : DefaultTimeoutMs,
            MemoryLimitMb = Math.Clamp(request.MemoryLimitMb > 0 ? request.MemoryLimitMb : DefaultMemoryLimitMb,
                1, Math.Clamp(_options.MemoryLimitMb, 1, DefaultMemoryLimitMb))
        };
        await slots.WaitAsync(ct);
        try
        {
            return _options.Mode == SandboxMode.Docker
                ? await ExecuteInDockerAsync(request, ct)
                : await ExecuteInProcessAsync(request, ct);
        }
        finally { slots.Release(); }
    }

    public static IReadOnlyList<string> BuildDockerArguments(
        SandboxOptions options,
        string containerName,
        int memoryLimitMb)
    {
        var cpus = options.Cpus > 0 ? options.Cpus : 0.5;
        var pids = options.PidsLimit > 0 ? options.PidsLimit : 64;
        var tmpfsSizeMb = options.TmpfsSizeMb > 0 ? options.TmpfsSizeMb : 16;
        var user = string.IsNullOrWhiteSpace(options.User) ? "1000:1000" : options.User.Trim();

        return
        [
            "run",
            "--rm",
            "-i",
            "--name", containerName,
            $"--memory={memoryLimitMb}m",
            $"--memory-swap={memoryLimitMb}m",
            $"--cpus={cpus.ToString(CultureInfo.InvariantCulture)}",
            "--network=none",
            "--read-only",
            "--tmpfs", $"/tmp:rw,noexec,nosuid,size={tmpfsSizeMb}m",
            $"--pids-limit={pids}",
            "--user", user,
            "--cap-drop=ALL",
            "--security-opt=no-new-privileges",
            options.DockerImage
        ];
    }

    private async Task<SandboxExecutionResult> ExecuteInDockerAsync(SandboxRequest request, CancellationToken ct)
    {
        var dockerExe = string.IsNullOrWhiteSpace(_options.DockerExecutable)
            ? "docker"
            : _options.DockerExecutable.Trim();

        var timeoutMs = request.TimeLimitMs > 0 ? request.TimeLimitMs : DefaultTimeoutMs;
        var effectiveTimeoutMs = timeoutMs + Math.Max(0, _options.StartupGraceMs);

        var configuredMemory = _options.MemoryLimitMb > 0 ? _options.MemoryLimitMb : DefaultMemoryLimitMb;
        var requestedMemory = request.MemoryLimitMb > 0 ? request.MemoryLimitMb : configuredMemory;
        var memoryLimitMb = Math.Clamp(Math.Min(requestedMemory, configuredMemory), 16, 1024);

        var containerName = $"cb-sb-{Guid.NewGuid():N}";
        var startInfo = new ProcessStartInfo
        {
            FileName = dockerExe,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardInputEncoding = Utf8NoBom,
            StandardOutputEncoding = Utf8NoBom,
            StandardErrorEncoding = Utf8NoBom,
            UseShellExecute = false,
            CreateNoWindow = true
        };

        foreach (var arg in BuildDockerArguments(_options, containerName, memoryLimitMb))
            startInfo.ArgumentList.Add(arg);

        using var process = new Process { StartInfo = startInfo };

        try
        {
            if (!process.Start())
                return CreateError("WorkerCrash", "Не удалось запустить процесс Docker.");
        }
        catch (Win32Exception ex)
        {
            return CreateError(
                "WorkerNotFound",
                $"Docker CLI ('{dockerExe}') не найден: {ex.Message}. Установите Docker Desktop или переключите Sandbox:Mode на Process.");
        }
        catch (Exception ex)
        {
            return CreateError("WorkerCrash", $"Ошибка запуска Docker-контейнера: {ex.Message}");
        }

        var stdoutTask = process.StandardOutput.ReadToEndAsync();
        var stderrTask = process.StandardError.ReadToEndAsync();

        try
        {
            var requestJson = JsonSerializer.Serialize(request, JsonOptions);
            await process.StandardInput.WriteAsync(requestJson.AsMemory(), ct);
            await process.StandardInput.FlushAsync(ct);
            process.StandardInput.Close();
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            await TryKillDockerContainerAsync(containerName);
            TryKillProcessTree(process);
            throw;
        }
        catch (IOException)
        {
            // Docker мог завершиться сразу (например, нет образа или не запущен демон) — дочитаем stderr ниже
        }
        catch (Exception ex)
        {
            await TryKillDockerContainerAsync(containerName);
            TryKillProcessTree(process);
            return CreateError("WorkerCrash", $"Ошибка передачи данных Docker-воркеру: {ex.Message}");
        }

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(effectiveTimeoutMs);

        try
        {
            await process.WaitForExitAsync(timeoutCts.Token);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            await TryKillDockerContainerAsync(containerName);
            TryKillProcessTree(process);
            return CreateError("TimeLimitExceeded", $"Превышено время выполнения ({timeoutMs} мс).");
        }
        catch (OperationCanceledException)
        {
            await TryKillDockerContainerAsync(containerName);
            TryKillProcessTree(process);
            throw;
        }

        var stdout = await stdoutTask;
        var stderr = await stderrTask;

        if (string.IsNullOrWhiteSpace(stdout) && process.ExitCode == 137)
        {
            return CreateError("MemoryLimitExceeded", $"Превышен лимит памяти ({memoryLimitMb} МБ).");
        }

        if (process.ExitCode == 124)
            return CreateError("TimeLimitExceeded", $"Превышено время выполнения ({timeoutMs} мс).");

        return ParseWorkerResponse(stdout, stderr, process.ExitCode);
    }

    private async Task<SandboxExecutionResult> ExecuteInProcessAsync(SandboxRequest request, CancellationToken ct)
    {
        var timeoutMs = request.TimeLimitMs > 0 ? request.TimeLimitMs : DefaultTimeoutMs;
        var configuredMemory = _options.MemoryLimitMb > 0 ? _options.MemoryLimitMb : DefaultMemoryLimitMb;
        var memoryLimitMb = request.MemoryLimitMb > 0 ? request.MemoryLimitMb : configuredMemory;
        var memoryLimitBytes = memoryLimitMb * 1024L * 1024L;
        var workerPath = ResolveWorkerExecutablePath();

        if (workerPath is null)
        {
            return CreateError(
                "WorkerNotFound",
                "Исполняемый файл CodeBreaker.Sandbox.Worker не найден. Проверьте сборку решения.");
        }

        var startInfo = CreateProcessStartInfo(workerPath);
        using var process = new Process { StartInfo = startInfo };

        try
        {
            if (!process.Start())
                return CreateError("WorkerCrash", "Не удалось запустить процесс CodeBreaker.Sandbox.Worker.");

            var requestJson = JsonSerializer.Serialize(request, JsonOptions);
            await process.StandardInput.WriteAsync(requestJson.AsMemory(), ct);
            await process.StandardInput.FlushAsync(ct);
            process.StandardInput.Close();
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            TryKillProcessTree(process);
            throw;
        }
        catch (Exception ex)
        {
            TryKillProcessTree(process);
            return CreateError("WorkerCrash", $"Ошибка запуска или передачи данных воркеру: {ex.Message}");
        }

        var stdoutTask = process.StandardOutput.ReadToEndAsync();
        var stderrTask = process.StandardError.ReadToEndAsync();

        using var memoryCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var memoryExceeded = false;
        var memoryMonitorTask = Task.Run(async () =>
        {
            while (!memoryCts.IsCancellationRequested)
            {
                try
                {
                    if (process.HasExited)
                        break;

                    process.Refresh();
                    if (process.WorkingSet64 > memoryLimitBytes)
                    {
                        memoryExceeded = true;
                        TryKillProcessTree(process);
                        break;
                    }
                }
                catch
                {
                    break;
                }

                try
                {
                    await Task.Delay(MemoryMonitorIntervalMs, memoryCts.Token);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
            }
        }, CancellationToken.None);

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(timeoutMs + Math.Max(0, _options.StartupGraceMs));

        try
        {
            await process.WaitForExitAsync(timeoutCts.Token);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            TryKillProcessTree(process);
            memoryCts.Cancel();

            if (memoryExceeded)
                return CreateError("MemoryLimitExceeded", $"Превышен лимит памяти ({memoryLimitMb} МБ).");

            return CreateError("TimeLimitExceeded", $"Превышено время выполнения ({timeoutMs} мс).");
        }
        catch (OperationCanceledException)
        {
            TryKillProcessTree(process);
            memoryCts.Cancel();
            throw;
        }

        memoryCts.Cancel();
        try
        {
            await memoryMonitorTask;
        }
        catch
        {
            // Мониторинг мог завершиться одновременно с процессом
        }

        if (memoryExceeded)
            return CreateError("MemoryLimitExceeded", $"Превышен лимит памяти ({memoryLimitMb} МБ).");

        var stdout = await stdoutTask;
        var stderr = await stderrTask;

        if (process.ExitCode == 124)
            return CreateError("TimeLimitExceeded", $"Превышено время выполнения ({timeoutMs} мс).");

        return ParseWorkerResponse(stdout, stderr, process.ExitCode);
    }

    private static SandboxExecutionResult ParseWorkerResponse(string stdout, string stderr, int exitCode)
    {
        if (string.IsNullOrWhiteSpace(stdout))
        {
            var trimmedError = Truncate(stderr.Trim(), MaxStderrLength);
            return CreateError(
                "WorkerCrash",
                string.IsNullOrWhiteSpace(trimmedError)
                    ? $"Воркер завершился без ответа (код {exitCode})."
                    : $"Ошибка процесса воркера: {trimmedError}");
        }

        try
        {
            var result = JsonSerializer.Deserialize<SandboxExecutionResult>(stdout, JsonOptions);
            return result ?? CreateError("ProtocolError", "Пустой JSON-ответ от воркера.");
        }
        catch (JsonException ex)
        {
            return CreateError("ProtocolError", $"Не удалось разобрать JSON-ответ от воркера: {ex.Message}");
        }
    }

    private async Task TryKillDockerContainerAsync(string containerName)
    {
        try
        {
            var dockerExe = string.IsNullOrWhiteSpace(_options.DockerExecutable)
                ? "docker"
                : _options.DockerExecutable.Trim();

            var killInfo = new ProcessStartInfo
            {
                FileName = dockerExe,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true
            };
            killInfo.ArgumentList.Add("kill");
            killInfo.ArgumentList.Add(containerName);

            using var killProcess = Process.Start(killInfo);
            if (killProcess is null)
                return;

            using var killCts = new CancellationTokenSource(TimeSpan.FromSeconds(3));
            await killProcess.WaitForExitAsync(killCts.Token);
        }
        catch
        {
            // Контейнер мог уже завершиться и удалиться из-за --rm
        }
    }

    private static SandboxExecutionResult CreateError(string status, string message) =>
        new(Success: false, Status: status, Message: message, Outcomes: []);

    private static string Truncate(string value, int maxLength) =>
        value.Length <= maxLength ? value : $"{value[..maxLength]}...";

    private static ProcessStartInfo CreateProcessStartInfo(string workerPath)
    {
        var isDll = workerPath.EndsWith(".dll", StringComparison.OrdinalIgnoreCase);

        return new ProcessStartInfo
        {
            FileName = isDll ? "dotnet" : workerPath,
            Arguments = isDll ? $"\"{workerPath}\"" : string.Empty,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardInputEncoding = Utf8NoBom,
            StandardOutputEncoding = Utf8NoBom,
            StandardErrorEncoding = Utf8NoBom,
            UseShellExecute = false,
            CreateNoWindow = true
        };
    }

    private static string? ResolveWorkerExecutablePath()
    {
        var baseDir = AppContext.BaseDirectory;
        var directExe = Path.Combine(baseDir, "CodeBreaker.Sandbox.Worker.exe");
        if (File.Exists(directExe))
            return directExe;

        var directDll = Path.Combine(baseDir, "CodeBreaker.Sandbox.Worker.dll");
        if (File.Exists(directDll))
            return directDll;

        var dir = new DirectoryInfo(baseDir);
        while (dir is not null)
        {
            var workerProjectDir = Path.Combine(dir.FullName, "CodeBreaker.Sandbox.Worker");
            if (Directory.Exists(workerProjectDir))
            {
                var foundExe = Directory
                    .EnumerateFiles(workerProjectDir, "CodeBreaker.Sandbox.Worker.exe", SearchOption.AllDirectories)
                    .FirstOrDefault();
                if (foundExe is not null)
                    return foundExe;

                var foundDll = Directory
                    .EnumerateFiles(workerProjectDir, "CodeBreaker.Sandbox.Worker.dll", SearchOption.AllDirectories)
                    .FirstOrDefault();
                if (foundDll is not null)
                    return foundDll;
            }

            dir = dir.Parent;
        }

        return null;
    }

    private static void TryKillProcessTree(Process process)
    {
        try
        {
            if (!process.HasExited)
                process.Kill(entireProcessTree: true);
        }
        catch
        {
            // Процесс мог завершиться сам в момент вызова Kill
        }
    }
}

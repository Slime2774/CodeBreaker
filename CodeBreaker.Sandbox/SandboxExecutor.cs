using System.Diagnostics;
using System.Text;
using System.Text.Json;
using CodeBreaker.Sandbox.Security;
using CodeBreaker.Shared.Contracts;
using CodeBreaker.Shared.Models;

namespace CodeBreaker.Sandbox;

public sealed class SandboxExecutor : ISandboxExecutor
{
    private const int DefaultTimeoutMs = 3000;
    private const int MaxStderrLength = 1000;

    // Интервал мониторинга памяти воркера (по ТЗ S-04: каждые 50 мс)
    private const int MemoryMonitorIntervalMs = 50;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true
    };

    public async Task<SandboxExecutionResult> ExecuteAsync(SandboxRequest request, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(request.PlayerCode))
            return CreateError("CompilationError", "Код решения пуст.");

        // 1. Проверка безопасности (AST)
        var (isSafe, errorMessage) = AstSecurityValidator.Validate(request.PlayerCode);
        if (!isSafe)
        {
            return CreateError(
                "SecurityViolation",
                string.IsNullOrWhiteSpace(errorMessage)
                    ? "Обнаружена запрещённая конструкция или обращение к недоступному API."
                    : errorMessage);
        }

        var timeoutMs = request.TimeLimitMs > 0 ? request.TimeLimitMs : DefaultTimeoutMs;
        var memoryLimitBytes = (request.MemoryLimitMb > 0 ? request.MemoryLimitMb : 128L) * 1024L * 1024L;
        var workerPath = ResolveWorkerExecutablePath();

        if (workerPath is null)
        {
            return CreateError(
                "WorkerNotFound",
                "Исполняемый файл CodeBreaker.Sandbox.Worker не найден. Проверьте сборку решения.");
        }

        var startInfo = CreateStartInfo(workerPath);
        using var process = new Process { StartInfo = startInfo };

        // 2. Запуск воркера и передача запроса
        try
        {
            if (!process.Start())
                return CreateError("WorkerCrash", "Не удалось запустить процесс CodeBreaker.Sandbox.Worker.");

            var requestJson = JsonSerializer.Serialize(request, JsonOptions);
            await process.StandardInput.WriteAsync(requestJson);
            await process.StandardInput.FlushAsync();
            process.StandardInput.Close();
        }
        catch (Exception ex)
        {
            TryKillProcessTree(process);
            return CreateError("WorkerCrash", $"Ошибка запуска или передачи данных воркеру: {ex.Message}");
        }

        var stdoutTask = process.StandardOutput.ReadToEndAsync();
        var stderrTask = process.StandardError.ReadToEndAsync();

        // 3. Запуск фонового мониторинга памяти (S-04)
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
                    var workingSet = process.WorkingSet64;

                    if (workingSet > memoryLimitBytes)
                    {
                        memoryExceeded = true;
                        TryKillProcessTree(process);
                        break;
                    }
                }
                catch
                {
                    // Процесс мог завершиться в момент чтения — выходим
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

        // 4. Ожидание с таймаутом
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(timeoutMs);

        try
        {
            await process.WaitForExitAsync(timeoutCts.Token);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            TryKillProcessTree(process);
            memoryCts.Cancel();

            if (memoryExceeded)
            {
                return CreateError(
                    "MemoryLimitExceeded",
                    $"Превышен лимит памяти ({request.MemoryLimitMb} МБ).");
            }

            return CreateError("TimeLimitExceeded", $"Превышено время выполнения ({timeoutMs} мс).");
        }
        catch (OperationCanceledException)
        {
            TryKillProcessTree(process);
            memoryCts.Cancel();
            throw;
        }

        // Дожидаемся завершения мониторинга памяти, если он ещё жив
        memoryCts.Cancel();
        try
        {
            await memoryMonitorTask;
        }
        catch
        {
            // Мониторинг мог упасть при завершении процесса — это нормально
        }

        // Если процесс был убит из-за превышения памяти — возвращаем соответствующий статус
        if (memoryExceeded)
        {
            return CreateError(
                "MemoryLimitExceeded",
                $"Превышен лимит памяти ({request.MemoryLimitMb} МБ).");
        }

        var stdout = await stdoutTask;
        var stderr = await stderrTask;

        // 5. Разбор ответа воркера
        if (string.IsNullOrWhiteSpace(stdout))
        {
            var trimmedError = Truncate(stderr.Trim(), MaxStderrLength);
            return CreateError(
                "WorkerCrash",
                string.IsNullOrWhiteSpace(trimmedError)
                    ? $"Воркер завершился без ответа (код {process.ExitCode})."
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

    private static SandboxExecutionResult CreateError(string status, string message) =>
        new(Success: false, Status: status, Message: message, Outcomes: []);

    private static string Truncate(string value, int maxLength) =>
        value.Length <= maxLength ? value : $"{value[..maxLength]}...";

    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    private static ProcessStartInfo CreateStartInfo(string workerPath)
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

        // Резервный поиск по дереву каталогов решения (удобно при запуске из xUnit-тестов)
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
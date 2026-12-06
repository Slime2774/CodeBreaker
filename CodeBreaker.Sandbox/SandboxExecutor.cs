using CodeBreaker.Sandbox.Security;
using CodeBreaker.Shared.Contracts;
using CodeBreaker.Shared.Models;
using System.Diagnostics;
using System.Text;
using System.Text.Json;
using CodeBreaker.Sandbox.Security;

namespace CodeBreaker.Sandbox;

public sealed class SandboxExecutor : ISandboxExecutor
{

    private const int DefaultTimeoutMs = 3000;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true
    };

    public async Task<SandboxExecutionResult> ExecuteAsync(SandboxRequest request, CancellationToken ct)
    {

        // === ДОБАВИТЬ ЭТОТ БЛОК В НАЧАЛО ===
        var (isSafe, errorMessage) = AstSecurityValidator.Validate(request.PlayerCode);
        if (!isSafe)
        {
            return new SandboxExecutionResult(
                Success: false,
                Status: "SecurityViolation",
                Message: errorMessage!,
                Outcomes: []);
        }
        // ===================================

        var timeoutMs = request.TimeLimitMs > 0 ? request.TimeLimitMs : DefaultTimeoutMs;
        var workerPath = ResolveWorkerExecutablePath();

        if (workerPath is null)
        {
            return new SandboxExecutionResult(
                Success: false,
                Status: "WorkerNotFound",
                Message: "Исполняемый файл CodeBreaker.Sandbox.Worker не найден. Проверьте сборку решения.",
                Outcomes: []);
        }

        var startInfo = CreateStartInfo(workerPath);

        using var process = new Process { StartInfo = startInfo };
        process.Start();

        var requestJson = JsonSerializer.Serialize(request, JsonOptions);
        await process.StandardInput.WriteAsync(requestJson);
        await process.StandardInput.FlushAsync();
        process.StandardInput.Close();

        var stdoutTask = process.StandardOutput.ReadToEndAsync();
        var stderrTask = process.StandardError.ReadToEndAsync();

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(timeoutMs);

        try
        {
            await process.WaitForExitAsync(timeoutCts.Token);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            TryKillProcessTree(process);
            return new SandboxExecutionResult(
                Success: false,
                Status: "TimeLimitExceeded",
                Message: $"Превышено время выполнения ({timeoutMs} мс).",
                Outcomes: []);
        }
        catch (OperationCanceledException)
        {
            TryKillProcessTree(process);
            throw;
        }

        var stdout = await stdoutTask;
        var stderr = await stderrTask;

        if (string.IsNullOrWhiteSpace(stdout))
        {
            return new SandboxExecutionResult(
                Success: false,
                Status: "WorkerCrash",
                Message: string.IsNullOrWhiteSpace(stderr)
                    ? $"Воркер завершился без ответа (код {process.ExitCode})."
                    : $"Ошибка процесса воркера: {stderr.Trim()}",
                Outcomes: []);
        }

        var result = JsonSerializer.Deserialize<SandboxExecutionResult>(stdout, JsonOptions);
        return result ?? new SandboxExecutionResult(
            Success: false,
            Status: "ProtocolError",
            Message: "Не удалось разобрать JSON-ответ от воркера.",
            Outcomes: []);
    }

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
            StandardInputEncoding = Encoding.UTF8,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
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
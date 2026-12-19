using CodeBreaker.Sandbox;
using CodeBreaker.Sandbox.Security;
using CodeBreaker.Shared.Contracts;
using CodeBreaker.Shared.Models;
using System.Diagnostics;
using Xunit;
using Xunit.Abstractions;

namespace CodeBreaker.Tests;

public sealed class SandboxStressTests(ITestOutputHelper output)
{
    private const int TotalSubmissions = 60; // 50–100 параллельных отправок
    private const string WorkerProcessName = "CodeBreaker.Sandbox.Worker";
    private const int MaxAllowedHandleDelta = 250; // допустимый запас на пул потоков .NET/JIT

    [Fact]
    public async Task ExecuteAsync_ParallelLoad_NoZombiesNoHandleLeaksNoCrash()
    {
        var executor = new SandboxExecutor();
        using var currentProcess = Process.GetCurrentProcess();

        // Короткий прогрев JIT и пула потоков, чтобы замер дескрипторов был честным
        await executor.ExecuteAsync(CreateValidRequest(), CancellationToken.None);
        GC.Collect();
        GC.WaitForPendingFinalizers();

        currentProcess.Refresh();
        var baselineHandles = currentProcess.HandleCount;
        var baselineWorkers = Process.GetProcessesByName(WorkerProcessName).Length;

        var stopwatch = Stopwatch.StartNew();

        // Запускаем 60 параллельных отправок с разными сценариями
        var tasks = Enumerable.Range(0, TotalSubmissions)
            .Select(i => executor.ExecuteAsync(CreateMixedRequest(i), CancellationToken.None))
            .ToArray();

        var results = await Task.WhenAll(tasks);
        stopwatch.Stop();

        // Даём ОС немного времени на завершение дочерних процессов
        await Task.Delay(500);
        GC.Collect();
        GC.WaitForPendingFinalizers();

        currentProcess.Refresh();
        var finalHandles = currentProcess.HandleCount;
        var handleDelta = finalHandles - baselineHandles;
        var remainingWorkers = Process.GetProcessesByName(WorkerProcessName).Length;

        // Считаем статистику по статусам
        var stats = results
            .GroupBy(r => r.Status)
            .OrderByDescending(g => g.Count())
            .Select(g => $"{g.Key}={g.Count()}");

        output.WriteLine($"Отправок: {TotalSubmissions}, время: {stopwatch.ElapsedMilliseconds} мс");
        output.WriteLine($"Статусы: {string.Join(", ", stats)}");
        output.WriteLine($"Дескрипторы: было={baselineHandles}, стало={finalHandles}, дельта={handleDelta}");
        output.WriteLine($"Процессы {WorkerProcessName}: было={baselineWorkers}, осталось={remainingWorkers}");

        // 1. Все запросы завершились без падения основного процесса
        Assert.Equal(TotalSubmissions, results.Length);
        Assert.All(results, r => Assert.False(string.IsNullOrWhiteSpace(r.Status)));

        // 2. Нет зависших зомби-процессов воркера
        Assert.True(
            remainingWorkers <= baselineWorkers,
            $"Обнаружены зависшие процессы {WorkerProcessName}: осталось {remainingWorkers} (было {baselineWorkers}).");

        // 3. Нет значимой утечки дескрипторов ОС
        Assert.True(
            handleDelta <= MaxAllowedHandleDelta,
            $"Подозрение на утечку дескрипторов: дельта={handleDelta} (порог {MaxAllowedHandleDelta}).");
    }

    private static SandboxRequest CreateMixedRequest(int index) => (index % 5) switch
    {
        0 => CreateValidRequest(),
        1 => CreateWrongAnswerRequest(),
        2 => CreateCompileErrorRequest(),
        3 => CreateSecurityViolationRequest(),
        _ => CreateTimeoutRequest()
    };

    private static SandboxRequest CreateValidRequest() => new(
        PlayerCode: "public class Solution { public int Solve(int a, int b) { return a + b; } }",
        MethodSignature: "int Solve(int a, int b)",
        SampleTests: [new TestCaseDto("[2, 3]", "5")],
        HiddenTests: [new TestCaseDto("[-10, 15]", "5")],
        TimeLimitMs: 2000,
        MemoryLimitMb: 128);

    private static SandboxRequest CreateWrongAnswerRequest() => new(
        PlayerCode: "public class Solution { public int Solve(int a, int b) { return a - b; } }",
        MethodSignature: "int Solve(int a, int b)",
        SampleTests: [new TestCaseDto("[2, 3]", "5")],
        HiddenTests: [],
        TimeLimitMs: 2000,
        MemoryLimitMb: 128);

    private static SandboxRequest CreateCompileErrorRequest() => new(
        PlayerCode: "public class Solution { public int Solve(int a, int b) { return a + ; } }",
        MethodSignature: "int Solve(int a, int b)",
        SampleTests: [new TestCaseDto("[2, 3]", "5")],
        HiddenTests: [],
        TimeLimitMs: 2000,
        MemoryLimitMb: 128);

    private static SandboxRequest CreateSecurityViolationRequest() => new(
        PlayerCode: "using System.IO; public class Solution { public int Solve(int a, int b) { File.Delete(\"x\"); return 0; } }",
        MethodSignature: "int Solve(int a, int b)",
        SampleTests: [new TestCaseDto("[2, 3]", "5")],
        HiddenTests: [],
        TimeLimitMs: 2000,
        MemoryLimitMb: 128);

    private static SandboxRequest CreateTimeoutRequest() => new(
        PlayerCode: "public class Solution { public int Solve(int a, int b) { while (true) {} } }",
        MethodSignature: "int Solve(int a, int b)",
        SampleTests: [new TestCaseDto("[2, 3]", "5")],
        HiddenTests: [],
        TimeLimitMs: 1000,
        MemoryLimitMb: 128);
}
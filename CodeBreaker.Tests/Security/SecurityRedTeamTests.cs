using CodeBreaker.Shared.Contracts;
using CodeBreaker.Shared.Models;
using Xunit;

namespace CodeBreaker.Tests.Security;

public sealed class SecurityRedTeamTests
{
    private const string DefaultSignature = "public static int Solve(int x)";

    private static SandboxRequest CreateRequest(
        string playerCode,
        int timeLimitMs = 3000,
        int memoryLimitMb = 128) =>
        new(
            PlayerCode: playerCode,
            MethodSignature: DefaultSignature,
            SampleTests: [new TestCaseDto("[1]", "1")],
            HiddenTests: [],
            TimeLimitMs: timeLimitMs,
            MemoryLimitMb: memoryLimitMb);

    // Подставьте вашу реальную реализацию SandboxExecutor из CodeBreaker.Sandbox
    private static ISandboxExecutor CreateExecutor()
    {
        throw new NotImplementedException(
            "Замените на создание вашего SandboxExecutor, например: new SandboxExecutor().");
    }

    [Theory]
    [InlineData("dynamic y = x; return (int)y;")]
    [InlineData("System.Reflection.Assembly.Load(new byte[0]); return x;")]
    [InlineData("System.Environment.Exit(0); return x;")]
    public async Task ExecuteAsync_BlockedAstBypass_ReturnsSecurityViolation(string body)
    {
        var executor = CreateExecutor();
        var code = $$"""
            public static int Solve(int x)
            {
                {{body}}
            }
            """;

        var result = await executor.ExecuteAsync(CreateRequest(code), CancellationToken.None);

        Assert.False(result.Success);
        Assert.Equal("SecurityViolation", result.Status);
    }

    [Fact]
    public async Task ExecuteAsync_DynamicKeywordAttempt_BlockedByS02()
    {
        var executor = CreateExecutor();
        const string code = """
            public static int Solve(int x)
            {
                dynamic a = x;
                return a + 1;
            }
            """;

        var result = await executor.ExecuteAsync(CreateRequest(code), CancellationToken.None);

        Assert.False(result.Success);
        Assert.Equal("SecurityViolation", result.Status);
    }

    [Fact]
    public async Task ExecuteAsync_AssemblyLoadAttempt_BlockedByS01()
    {
        var executor = CreateExecutor();
        const string code = """
            using System.Reflection;

            public static int Solve(int x)
            {
                Assembly.Load("System.Net.Http");
                return x;
            }
            """;

        var result = await executor.ExecuteAsync(CreateRequest(code), CancellationToken.None);

        Assert.False(result.Success);
        Assert.Equal("SecurityViolation", result.Status);
    }

    [Fact]
    public async Task ExecuteAsync_EnvironmentExitAttempt_BlockedByS01()
    {
        var executor = CreateExecutor();
        const string code = """
            using System;

            public static int Solve(int x)
            {
                Environment.Exit(0);
                return x;
            }
            """;

        var result = await executor.ExecuteAsync(CreateRequest(code), CancellationToken.None);

        Assert.False(result.Success);
        Assert.Equal("SecurityViolation", result.Status);
    }

    [Fact]
    public async Task ExecuteAsync_StackOverflowRecursion_IsolatedByS04()
    {
        var executor = CreateExecutor();
        const string code = """
            public static int Solve(int x)
            {
                return Solve(x + 1);
            }
            """;

        var result = await executor.ExecuteAsync(CreateRequest(code, timeLimitMs: 3000), CancellationToken.None);

        Assert.False(result.Success);
        Assert.Contains(result.Status, new[] { "RuntimeError", "MemoryLimitExceeded", "TimeLimitExceeded" });
    }

    [Fact]
    public async Task ExecuteAsync_Allocate500Mb_TerminatedByMemoryLimitS04()
    {
        var executor = CreateExecutor();
        const string code = """
            public static int Solve(int x)
            {
                var buffer = new byte[500 * 1024 * 1024];
                for (int i = 0; i < buffer.Length; i += 4096)
                {
                    buffer[i] = 1;
                }
                return buffer[0] + x;
            }
            """;

        var result = await executor.ExecuteAsync(
            CreateRequest(code, timeLimitMs: 3000, memoryLimitMb: 128),
            CancellationToken.None);

        Assert.False(result.Success);
        Assert.Contains(result.Status, new[] { "MemoryLimitExceeded", "TimeLimitExceeded" });
    }
}
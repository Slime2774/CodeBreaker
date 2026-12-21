using System.Globalization;
using CodeBreaker.Sandbox;
using CodeBreaker.Shared.Contracts;
using Xunit;

namespace CodeBreaker.Tests;

public sealed class SandboxDockerTests
{
    [Fact]
    public void BuildDockerArguments_ContainsAllHardeningFlags()
    {
        var options = new SandboxOptions
        {
            Mode = SandboxMode.Docker,
            DockerImage = "codebreaker-sandbox-worker:latest",
            MemoryLimitMb = 128,
            Cpus = 0.5,
            PidsLimit = 64,
            User = "1000:1000",
            TmpfsSizeMb = 16
        };

        var args = SandboxExecutor.BuildDockerArguments(options, "cb-sb-test", 128);

        Assert.Contains("--rm", args);
        Assert.Contains("-i", args);
        Assert.Contains("--memory=128m", args);
        Assert.Contains("--memory-swap=128m", args);
        Assert.Contains("--cpus=0.5", args);
        Assert.Contains("--network=none", args);
        Assert.Contains("--read-only", args);
        Assert.Contains("--pids-limit=64", args);
        Assert.Contains("1000:1000", args);
        Assert.Contains("--user", args);
        Assert.Contains("--cap-drop=ALL", args);
        Assert.Contains("--security-opt=no-new-privileges", args);
        Assert.Equal("codebreaker-sandbox-worker:latest", args[^1]);
    }

    [Fact]
    public void BuildDockerArguments_UsesInvariantCultureForCpus()
    {
        var previous = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = new CultureInfo("ru-RU");
            var args = SandboxExecutor.BuildDockerArguments(new SandboxOptions { Cpus = 0.5 }, "cb-sb-ru", 128);
            Assert.Contains("--cpus=0.5", args);
        }
        finally
        {
            CultureInfo.CurrentCulture = previous;
        }
    }

    [Fact]
    public void SandboxOptions_DefaultModeIsProcess()
    {
        var options = new SandboxOptions();
        Assert.Equal(SandboxMode.Process, options.Mode);
    }

    [Fact]
    public async Task ExecuteAsync_WhenDockerBinaryMissing_ReturnsWorkerNotFound()
    {
        var executor = new SandboxExecutor(new SandboxOptions
        {
            Mode = SandboxMode.Docker,
            DockerExecutable = "nonexistent-docker-binary-codebreaker"
        });

        var request = new SandboxRequest(
            PlayerCode: "public class Solution { public int Solve(int a, int b) => a + b; }",
            MethodSignature: "int Solve(int a, int b)",
            SampleTests: [],
            HiddenTests: [],
            TimeLimitMs: 1000,
            MemoryLimitMb: 128);

        var result = await executor.ExecuteAsync(request, CancellationToken.None);

        Assert.False(result.Success);
        Assert.Equal("WorkerNotFound", result.Status);
    }
}
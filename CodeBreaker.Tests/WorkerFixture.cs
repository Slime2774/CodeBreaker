using CodeBreaker.Sandbox;

namespace CodeBreaker.Tests;

internal static class WorkerFixture
{
    internal static SandboxExecutor Create()
    {
        bool docker = Environment.GetEnvironmentVariable("CODEBREAKER_DOCKER_TESTS") == "1";
        return new SandboxExecutor(new SandboxOptions
        {
            Mode = docker ? SandboxMode.Docker : SandboxMode.Process,
            StartupGraceMs = docker ? 12000 : 5000
        });
    }
}

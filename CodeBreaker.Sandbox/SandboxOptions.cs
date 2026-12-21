namespace CodeBreaker.Sandbox;

public enum SandboxMode
{
    Process = 0,
    Docker = 1
}

public sealed class SandboxOptions
{
    public const string SectionName = "Sandbox";

    public SandboxMode Mode { get; set; } = SandboxMode.Process;
    public string DockerExecutable { get; set; } = "docker";
    public string DockerImage { get; set; } = "codebreaker-sandbox-worker:latest";
    public int MemoryLimitMb { get; set; } = 128;
    public double Cpus { get; set; } = 0.5;
    public int PidsLimit { get; set; } = 64;
    public string User { get; set; } = "1000:1000";
    public int StartupGraceMs { get; set; } = 3000;
    public int TmpfsSizeMb { get; set; } = 16;
}
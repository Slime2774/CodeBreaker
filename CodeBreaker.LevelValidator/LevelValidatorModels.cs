namespace CodeBreaker.LevelValidator;

public sealed class LevelValidatorConfig
{
    public int LevelId { get; set; }
    public string Difficulty { get; init; } = "";
    public string Category { get; init; } = "";
    public string[] Tags { get; init; } = [];
    public string Title { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;
    public string MethodSignature { get; set; } = string.Empty;
    public string StarterCode { get; set; } = string.Empty;
    public List<LevelValidatorTestCase> SampleTests { get; set; } = new();
    public List<LevelValidatorTestCase> HiddenTests { get; set; } = new();
    public string TargetAlgorithm { get; set; } = string.Empty;
    public int TimeLimitMs { get; set; } = 3000;
    public int MemoryLimitMb { get; set; } = 128;
}

public sealed class LevelValidatorTestCase
{
    public string InputJson { get; set; } = string.Empty;
    public string ExpectedOutputJson { get; set; } = string.Empty;
}

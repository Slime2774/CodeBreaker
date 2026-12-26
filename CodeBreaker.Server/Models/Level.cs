using System.Text.Json.Serialization;
using CodeBreaker.Shared.Models;

namespace CodeBreaker.Server.Models;

public sealed class LevelTestCase
{
    public string InputJson { get; init; } = string.Empty;
    public string ExpectedOutputJson { get; init; } = string.Empty;
}

public sealed class LevelConfig
{
    public int LevelId { get; init; }
    public string Difficulty { get; init; } = "";
    public string Category { get; init; } = "";
    public string[] Tags { get; init; } = [];
    public string Title { get; init; } = string.Empty;
    public string Description { get; init; } = string.Empty;
    public string MethodSignature { get; init; } = string.Empty;
    public string StarterCode { get; init; } = string.Empty;
    public List<LevelTestCase> SampleTests { get; init; } = new();
    public List<LevelTestCase> HiddenTests { get; init; } = new();
    public string TargetAlgorithm { get; init; } = string.Empty;
    public int TimeLimitMs { get; init; } = 3000;
    public int MemoryLimitMb { get; init; } = 128;

    public LevelDto ToDto() => new(
        LevelId,
        Title,
        Description,
        MethodSignature,
        StarterCode,
        SampleTests.Select(t => new TestCaseDto(t.InputJson, t.ExpectedOutputJson)).ToList()
    );
}

public sealed record BankSnapshot(Guid Revision, IReadOnlyList<LevelConfig> Levels);

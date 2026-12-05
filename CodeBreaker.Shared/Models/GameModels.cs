namespace CodeBreaker.Shared.Models;

public record TestCaseDto(
    string InputJson,
    string ExpectedOutputJson
);

public record LevelDto(
    int LevelId,
    string Title,
    string Description,
    string MethodSignature,
    string StarterCode,
    IReadOnlyList<TestCaseDto> SampleTests
);

public record PlayerDto(
    string ConnectionId,
    string Name,
    int CurrentLevel,
    int Attempts,
    bool IsFinished
);

public record RoomStateDto(
    string RoomId,
    int TotalLevels,
    IReadOnlyList<PlayerDto> Players
);

public record JoinRoomResponse(
    bool Success,
    string? ErrorMessage,
    RoomStateDto? RoomState,
    LevelDto? CurrentLevel
);

public record TestOutcomeDto(
    int TestIndex,
    bool Passed,
    bool IsHidden,
    string? Input,
    string? ActualOutput,
    string? ExpectedOutput
);

public record SubmissionResultDto(
    bool Success,
    string Status,
    string Message,
    IReadOnlyList<TestOutcomeDto> Outcomes,
    LevelDto? NextLevel,
    bool GameCompleted
);

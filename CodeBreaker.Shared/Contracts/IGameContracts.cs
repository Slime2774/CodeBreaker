using CodeBreaker.Shared.Models;

namespace CodeBreaker.Shared.Contracts;

public interface IGameHubServer
{
    Task<JoinRoomResponse> CreateRoom(string playerName);
    Task<JoinRoomResponse> JoinRoom(string roomId, string playerName);
    Task<SubmissionResultDto> SubmitCode(string code);
    Task LeaveRoom();
}

public interface IGameHubClient
{
    Task RoomStateUpdated(RoomStateDto state);
    Task PlayerSolvedLevel(string playerName, int levelId);
}

public interface ISandboxExecutor
{
    Task<SandboxExecutionResult> ExecuteAsync(
        SandboxRequest request,
        CancellationToken cancellationToken);
}

public record SandboxRequest(
    string PlayerCode,
    string MethodSignature,
    IReadOnlyList<TestCaseDto> SampleTests,
    IReadOnlyList<TestCaseDto> HiddenTests,
    int TimeLimitMs = 3000,
    int MemoryLimitMb = 128
);

public record SandboxExecutionResult(
    bool Success,
    string Status,
    string Message,
    IReadOnlyList<TestOutcomeDto> Outcomes
);

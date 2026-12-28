using CodeBreaker.Shared.Models;

namespace CodeBreaker.Shared.Contracts;

public interface IGameHubServer
{
    Task<JoinRoomResponse> CreateRoom(string playerName);
    Task<JoinRoomResponse> JoinRoom(string roomId, string playerName);
    Task<SubmissionResultDto> SubmitCode(string code);
    Task<JoinRoomResponse> CreateRoomWithSettings(string playerName, RoomSettingsDto? settings)
        => CreateRoom(playerName);
    Task StartMatch(string roomId) => Task.CompletedTask;
    Task<IReadOnlyList<OpenRoomDto>> GetOpenRooms()
        => Task.FromResult<IReadOnlyList<OpenRoomDto>>([]);
    Task<IReadOnlyList<OpenRoomDto>> GetReturnRooms(Dictionary<string, string> tickets);
    Task LeaveRoom();
    Task<SubmissionResultDto> RunSamples(string code);
    Task<SubmissionResultDto> RunCustom(string code, string input);
    Task<LevelDto?> GetCurrentLevel();
    Task<LevelDto> SelectTask(int matchNumber, int fromId, int position);
    Task<JoinRoomResponse> ResumeRoom(string roomId, string token);
    Task<SolutionDto[]> GetOpponentSolutions(int levelId);
    Task<LeaderDto[]> GetLeaderboard();
    Task<HistoryDto[]> GetMatchHistory(string nickname);
    Task<int[]> GetSolvedLevels(string nickname);
}

public interface IGameHubClient
{
    Task RoomStateUpdated(RoomStateDto state);
    Task PlayerSolvedLevel(string playerName, int levelId);
    Task TimerTick(MatchTimerDto timer) => Task.CompletedTask;
    Task RoomStateV4Updated(RoomStateV4Dto state) => Task.CompletedTask;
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
    int MemoryLimitMb = 128,
    bool CustomRun = false
);

public record SandboxExecutionResult(
    bool Success,
    string Status,
    string Message,
    IReadOnlyList<TestOutcomeDto> Outcomes
);

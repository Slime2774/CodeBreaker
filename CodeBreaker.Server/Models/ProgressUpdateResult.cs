namespace Server.Progress;

public sealed record ProgressUpdateResult(
    bool IsSuccess,
    string RoomId,
    string PlayerId,
    string PlayerName,
    int SolvedLevel,
    int CurrentLevel,
    int NextLevel,
    bool IsDuplicateSubmission = false,
    string? ErrorMessage = null);

public sealed record PlayerSolvedLevelEvent(
    string RoomId,
    string PlayerId,
    string PlayerName,
    int SolvedLevel,
    int CurrentLevel,
    int NextLevel);
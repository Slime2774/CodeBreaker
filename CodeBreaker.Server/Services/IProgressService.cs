namespace Server.Progress;

public interface IProgressService
{
    Task<ProgressUpdateResult> HandleSubmitCodeAsync(
        string roomId,
        string playerId,
        string playerName,
        int submittedLevel,
        bool isPassed,
        string? senderConnectionId = null,
        CancellationToken cancellationToken = default);
}
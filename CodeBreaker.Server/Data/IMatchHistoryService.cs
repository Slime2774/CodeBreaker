namespace CodeBreaker.Server.Data;

public interface IMatchHistoryService
{
    Task<int> GetOrCreatePlayerAsync(string nickname, CancellationToken ct = default);
    Task<MatchEntity> StartMatchAsync(string roomId, string mode, string difficulty, string settingsJson, CancellationToken ct = default);
    Task FinishMatchAsync(int matchId, IReadOnlyList<MatchParticipantEntity> participants, CancellationToken ct = default);
    Task SaveSubmissionAsync(int playerId, string roomId, int levelId, string code, string status, long durationMs, CancellationToken ct = default);
}
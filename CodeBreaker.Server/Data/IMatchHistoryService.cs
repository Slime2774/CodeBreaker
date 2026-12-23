using CodeBreaker.Shared.Models;
namespace CodeBreaker.Server.Data;

public interface IMatchHistoryService
{
    Task<LeaderDto[]> GetLeaderboard() => Task.FromResult<LeaderDto[]>([]);
    Task<HistoryDto[]> GetMatchHistory(string name) => Task.FromResult<HistoryDto[]>([]);
    Task<int[]> GetSolvedLevels(string name) => Task.FromResult<int[]>([]);
    Task<int> GetOrCreatePlayerAsync(string nickname, CancellationToken ct = default);
    Task<MatchEntity> StartMatchAsync(string roomId, string mode, string difficulty, string settingsJson, DateTime startedAt, CancellationToken ct = default);
    Task FinishMatchAsync(int matchId, IReadOnlyList<MatchParticipantEntity> participants, CancellationToken ct = default);
    Task SaveSubmissionAsync(int playerId, string roomId, int levelId, string code, string status, long durationMs, int? matchId = null, CancellationToken ct = default);
}

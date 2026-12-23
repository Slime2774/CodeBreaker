using CodeBreaker.Shared.Models;
using Microsoft.EntityFrameworkCore;

namespace CodeBreaker.Server.Data;

public sealed class MatchHistoryService(CodeBreakerDbContext db) : IMatchHistoryService
{
    public Task<LeaderDto[]> GetLeaderboard() => db.PlayerStats.AsNoTracking()
        .Where(s => s.TotalMatches > 0)
        .OrderByDescending(s => s.LeaderboardPoints).ThenByDescending(s => s.Wins).ThenBy(s => s.Player!.Nickname)
        .Take(100).Select(s => new LeaderDto(s.Player!.Nickname, s.TotalMatches, s.Wins,
            s.UniqueSolvedTasks, s.LeaderboardPoints)).ToArrayAsync();

    public Task<HistoryDto[]> GetMatchHistory(string name) => db.MatchParticipants.AsNoTracking()
        .Where(p => p.Player!.Nickname == name).OrderByDescending(p => p.Match!.StartedAt)
        .Take(100).Select(p => new HistoryDto(p.Match!.StartedAt, p.Match.RoomId,
            p.Match.GameMode, p.Place, p.Score, p.SolvedLevels)).ToArrayAsync();

    public Task<int[]> GetSolvedLevels(string name) => db.Submissions.AsNoTracking()
        .Where(s => s.Player!.Nickname == name && s.Status == "Accepted")
        .Select(s => s.LevelId).Distinct().OrderBy(id => id).ToArrayAsync();

    public async Task<int> GetOrCreatePlayerAsync(string nickname, CancellationToken ct = default)
    {
        var existing = await db.Players.FirstOrDefaultAsync(p => p.Nickname == nickname, ct);
        if (existing is not null)
        {
            existing.LastActiveAt = DateTime.UtcNow;
            await db.SaveChangesAsync(ct);
            return existing.Id;
        }

        var player = new PlayerEntity { Nickname = nickname };
        db.Players.Add(player);
        await db.SaveChangesAsync(ct);

        db.PlayerStats.Add(new PlayerStatsEntity
        {
            PlayerId = player.Id
        });
        await db.SaveChangesAsync(ct);

        return player.Id;
    }

    public async Task<MatchEntity> StartMatchAsync(string roomId, string mode, string difficulty, string settingsJson, DateTime startedAt, CancellationToken ct = default)
    {
        var match = new MatchEntity
        {
            RoomId = roomId,
            GameMode = mode,
            Difficulty = difficulty,
            SettingsJson = settingsJson,
            StartedAt = startedAt,
            Status = "InProgress"
        };
        db.Matches.Add(match);
        await db.SaveChangesAsync(ct);
        return match;
    }

    public async Task FinishMatchAsync(int matchId, IReadOnlyList<MatchParticipantEntity> participants, CancellationToken ct = default)
    {
        var match = await db.Matches.FirstOrDefaultAsync(m => m.Id == matchId, ct);
        if (match is null || match.Status == "Finished") return;

        match.FinishedAt = DateTime.UtcNow;
        match.Status = "Finished";

        foreach (var p in participants)
        {
            p.MatchId = matchId;
            db.MatchParticipants.Add(p);
        }

        foreach (var p in participants)
        {
            var stats = await db.PlayerStats.FirstOrDefaultAsync(s => s.PlayerId == p.PlayerId, ct);
            if (stats is null)
            {
                stats = new PlayerStatsEntity { PlayerId = p.PlayerId };
                db.PlayerStats.Add(stats);
            }

            stats.TotalMatches++;
            if (p.Place == 1) stats.Wins++;
            stats.UniqueSolvedTasks = await db.Submissions
                .Where(s => s.PlayerId == p.PlayerId && s.Status == "Accepted")
                .Select(s => s.LevelId).Distinct().CountAsync(ct);

            var points = p.SolvedLevels * 10;
            if (p.Place == 1) points += 50;
            else if (p.Place == 2) points += 30;
            else if (p.Place == 3) points += 20;
            stats.LeaderboardPoints += points;
        }

        await db.SaveChangesAsync(ct);
    }

    public async Task SaveSubmissionAsync(int playerId, string roomId, int levelId, string code, string status, long durationMs, int? matchId = null, CancellationToken ct = default)
    {
        db.Submissions.Add(new SubmissionEntity
        {
            PlayerId = playerId,
            MatchId = matchId,
            RoomId = roomId,
            LevelId = levelId,
            Code = code,
            Status = status,
            DurationMs = durationMs,
            CreatedAt = DateTime.UtcNow
        });
        await db.SaveChangesAsync(ct);
    }
}

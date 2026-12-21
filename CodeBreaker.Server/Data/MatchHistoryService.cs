using Microsoft.EntityFrameworkCore;

namespace CodeBreaker.Server.Data;

public sealed class MatchHistoryService(CodeBreakerDbContext db) : IMatchHistoryService
{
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
        return player.Id;
    }

    public async Task<MatchEntity> StartMatchAsync(string roomId, string mode, string difficulty, string settingsJson, CancellationToken ct = default)
    {
        var match = new MatchEntity
        {
            RoomId = roomId,
            GameMode = mode,
            Difficulty = difficulty,
            SettingsJson = settingsJson,
            StartedAt = DateTime.UtcNow,
            Status = "InProgress"
        };
        db.Matches.Add(match);
        await db.SaveChangesAsync(ct);
        return match;
    }

    public async Task FinishMatchAsync(int matchId, IReadOnlyList<MatchParticipantEntity> participants, CancellationToken ct = default)
    {
        var match = await db.Matches.FirstOrDefaultAsync(m => m.Id == matchId, ct);
        if (match is null) return;

        match.FinishedAt = DateTime.UtcNow;
        match.Status = "Finished";

        foreach (var p in participants)
        {
            p.MatchId = matchId;
            db.MatchParticipants.Add(p);
        }

        await db.SaveChangesAsync(ct);
    }

    public async Task SaveSubmissionAsync(int playerId, string roomId, int levelId, string code, string status, long durationMs, CancellationToken ct = default)
    {
        db.Submissions.Add(new SubmissionEntity
        {
            PlayerId = playerId,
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
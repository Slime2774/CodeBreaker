namespace CodeBreaker.Server.Data;

public class PlayerEntity
{
    public int Id { get; set; }
    public string Nickname { get; set; } = string.Empty;
    public DateTime FirstSeenAt { get; set; } = DateTime.UtcNow;
    public DateTime LastActiveAt { get; set; } = DateTime.UtcNow;

    public List<MatchParticipantEntity> Participations { get; set; } = new();
    public List<SubmissionEntity> Submissions { get; set; } = new();
    public PlayerStatsEntity? Stats { get; set; }
}

public class MatchEntity
{
    public int Id { get; set; }
    public string RoomId { get; set; } = string.Empty;
    public string GameMode { get; set; } = "Race";
    public string Difficulty { get; set; } = "Mix";
    public string SettingsJson { get; set; } = "{}";
    public DateTime StartedAt { get; set; } = DateTime.UtcNow;
    public DateTime? FinishedAt { get; set; }
    public string Status { get; set; } = "InProgress";

    public List<MatchParticipantEntity> Participants { get; set; } = new();
    public List<SubmissionEntity> Submissions { get; set; } = new();
}

public class MatchParticipantEntity
{
    public int Id { get; set; }
    public int MatchId { get; set; }
    public MatchEntity? Match { get; set; }

    public int PlayerId { get; set; }
    public PlayerEntity? Player { get; set; }

    public int Place { get; set; }
    public int Score { get; set; }
    public int PenaltySeconds { get; set; }
    public int Attempts { get; set; }
    public int SolvedLevels { get; set; }
}

public class SubmissionEntity
{
    public int Id { get; set; }
    public int PlayerId { get; set; }
    public PlayerEntity? Player { get; set; }

    public int? MatchId { get; set; }
    public MatchEntity? Match { get; set; }

    public string RoomId { get; set; } = string.Empty;
    public int LevelId { get; set; }
    public string Code { get; set; } = string.Empty;
    public string Status { get; set; } = string.Empty;
    public long DurationMs { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
}

public class PlayerStatsEntity
{
    public int PlayerId { get; set; }
    public PlayerEntity? Player { get; set; }

    public int TotalMatches { get; set; }
    public int Wins { get; set; }
    public int UniqueSolvedTasks { get; set; }
    public int LeaderboardPoints { get; set; }
}
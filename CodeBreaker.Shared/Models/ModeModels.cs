namespace CodeBreaker.Shared.Models;

public enum GameMode
{
    Race = 0,
    Sprint = 1,
    Blitz = 2,
    BattleRoyale = 3,
    Exam = 4
}

public static class ModeNames
{
    public static string Russian(this GameMode mode) => mode switch
    {
        GameMode.Race => "Гонка",
        GameMode.Sprint => "Спринт",
        GameMode.Blitz => "Блиц",
        GameMode.BattleRoyale => "Королевская битва",
        GameMode.Exam => "Экзамен",
        _ => "Неизвестный режим"
    };

    public static bool CanSkip(this GameMode mode) => mode is GameMode.Race or GameMode.Exam;
}

public enum BracketMode
{
    AnyEven = 0,
    PowerOfTwoOnly = 1
}

public sealed record RoomSettingsDto(
    GameMode Mode = GameMode.Race,
    string Difficulty = "Mix",
    int LevelCount = 5,
    int DurationSec = 900,
    bool AllowViewOpponentCode = false,
    bool EnableFreeze = false,
    BracketMode BracketMode = BracketMode.PowerOfTwoOnly,
    bool Unlimited = false);

public sealed record MatchTimerDto(
    bool IsRunning,
    int RemainingSeconds,
    int TotalSeconds,
    int RoundNumber = 1,
    bool IsBoardFrozen = false);

public sealed record OpenRoomDto(
    string RoomId,
    GameMode Mode,
    string Difficulty,
    int PlayersCount,
    int MaxPlayers,
    string Status,
    int? ReturnSeconds = null);

public sealed record RoomStateV4Dto(
    string RoomId,
    int TotalLevels,
    RoomSettingsDto Settings,
    MatchTimerDto Timer,
    IReadOnlyList<PlayerDto> Players,
    int MatchNumber = 0, bool Finished = false, string? Host = null,
    IReadOnlyList<DuelDto>? Bracket = null, IReadOnlyList<int>? LevelIds = null);

public record DuelDto(int Round, string Left, string? Right, string? Winner, bool Bronze);
public record TaskResultDto(int LevelId, int Attempts, bool Accepted, int Points);
public record SolutionDto(string Player, string Code);
public record LeaderDto(string Player, int Matches, int Wins, int Solved, int Points);
public record HistoryDto(DateTime Date, string Room, string Mode, int Place, int Score, int Solved);

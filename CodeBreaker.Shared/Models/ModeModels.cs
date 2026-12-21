namespace CodeBreaker.Shared.Models;

public enum GameMode
{
    Race = 0,
    Sprint = 1,
    Blitz = 2,
    BattleRoyale = 3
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
    BracketMode BracketMode = BracketMode.PowerOfTwoOnly);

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
    string Status);

public sealed record RoomStateV4Dto(
    string RoomId,
    int TotalLevels,
    RoomSettingsDto Settings,
    MatchTimerDto Timer,
    IReadOnlyList<PlayerDto> Players);

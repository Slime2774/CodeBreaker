using System.Collections.Concurrent;
using CodeBreaker.Shared.Models;

namespace CodeBreaker.Server.Models;

public class Room
{
    public string RoomId { get; }
    public DateTime CreatedAt { get; } = DateTime.UtcNow;
    public ConcurrentDictionary<string, Player> Players { get; } = new();

    public RoomSettingsDto Settings { get; set; } = new();
    public int? CurrentMatchId { get; set; }
    public DateTimeOffset? MatchEndsAtUtc { get; set; }
    public int DurationSec { get; set; } = 900;
    public int RoundNumber { get; set; } = 1;
    public bool IsMatchRunning { get; set; }
    public bool IsBoardFrozen { get; set; }
    public DateTimeOffset? FreezeUntilUtc { get; set; }

    public Room(string roomId)
    {
        RoomId = roomId;
    }

    public int GetRemainingSeconds(DateTimeOffset nowUtc)
    {
        if (!IsMatchRunning || MatchEndsAtUtc is null)
            return DurationSec;

        var diff = (int)Math.Ceiling((MatchEndsAtUtc.Value - nowUtc).TotalSeconds);
        return Math.Max(0, diff);
    }

    public bool IsFrozen(DateTimeOffset nowUtc)
    {
        if (!Settings.EnableFreeze)
            return false;

        if (FreezeUntilUtc is not null && nowUtc < FreezeUntilUtc.Value)
            return true;

        return IsBoardFrozen;
    }

    public MatchTimerDto ToTimerDto(DateTimeOffset nowUtc) => new(
        IsRunning: IsMatchRunning,
        RemainingSeconds: GetRemainingSeconds(nowUtc),
        TotalSeconds: DurationSec,
        RoundNumber: RoundNumber,
        IsBoardFrozen: IsFrozen(nowUtc));

    public RoomStateDto ToDto(int totalLevels)
    {
        var playerDtos = Players.Values
            .OrderBy(p => p.Name)
            .Select(p => p.ToDto())
            .ToList();

        return new RoomStateDto(RoomId, totalLevels, playerDtos);
    }

    public RoomStateV4Dto ToV4Dto(int totalLevels, DateTimeOffset nowUtc)
    {
        var playerDtos = Players.Values
            .OrderBy(p => p.Name)
            .Select(p => p.ToDto())
            .ToList();

        return new RoomStateV4Dto(
            RoomId: RoomId,
            TotalLevels: totalLevels,
            Settings: Settings,
            Timer: ToTimerDto(nowUtc),
            Players: playerDtos);
    }
}
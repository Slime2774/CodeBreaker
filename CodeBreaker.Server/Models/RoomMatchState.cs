using System.Threading;
using CodeBreaker.Shared.Models;

namespace CodeBreaker.Server.Models;

public sealed class RoomMatchState
{
    public const int SprintFreezeThresholdSeconds = 120;

    private int _matchFinishedSaved;

    public RoomSettingsDto Settings { get; set; } = new();
    public DateTimeOffset? EndsAtUtc { get; set; }
    public int DurationSec { get; set; } = 900;
    public int RoundNumber { get; set; } = 1;
    public bool IsRunning { get; set; }
    public bool IsBoardFrozen { get; set; }
    public DateTimeOffset? FreezeUntilUtc { get; set; }
    public bool IsExpired { get; set; }

    public bool TryMarkMatchFinishedSaved() =>
        Interlocked.Exchange(ref _matchFinishedSaved, 1) == 0;

    public void ResetMatchFinishedFlag() =>
        Interlocked.Exchange(ref _matchFinishedSaved, 0);

    public int GetRemainingSeconds(DateTimeOffset nowUtc)
    {
        if (IsExpired)
            return 0;

        if (!IsRunning || EndsAtUtc is null)
            return DurationSec;

        var diff = (int)Math.Ceiling((EndsAtUtc.Value - nowUtc).TotalSeconds);
        return Math.Max(0, diff);
    }

    public bool IsFrozen(DateTimeOffset nowUtc)
    {
        if (!Settings.EnableFreeze || IsExpired)
            return false;

        if (FreezeUntilUtc is not null && nowUtc < FreezeUntilUtc.Value)
            return true;

        if (IsRunning && Settings.Mode == GameMode.Blitz && RoundNumber == Settings.LevelCount)
            return true;

        if (IsBoardFrozen)
            return true;

        return IsRunning
            && Settings.Mode == GameMode.Sprint
            && GetRemainingSeconds(nowUtc) <= SprintFreezeThresholdSeconds;
    }

    public MatchTimerDto ToTimerDto(DateTimeOffset nowUtc) => new(
        IsRunning: IsRunning,
        RemainingSeconds: GetRemainingSeconds(nowUtc),
        TotalSeconds: DurationSec,
        RoundNumber: RoundNumber,
        IsBoardFrozen: IsFrozen(nowUtc));
}

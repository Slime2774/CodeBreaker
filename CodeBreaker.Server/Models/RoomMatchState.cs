using CodeBreaker.Shared.Models;

namespace CodeBreaker.Server.Models;

public sealed class RoomMatchState
{
    public RoomSettingsDto Settings { get; set; } = new(); // Настройки комнаты
    public DateTimeOffset? EndsAtUtc { get; set; } // Время окончания матча в UTC
    public int DurationSec { get; set; } = 900; // Продолжительность матча в секундах (по умолчанию 15 минут)
    public int RoundNumber { get; set; } = 1; // Номер текущего раунда (начиная с 1)
    public bool IsRunning { get; set; } // Флаг, указывающий, запущен ли матч
    public bool IsBoardFrozen { get; set; } // Флаг, указывающий, заморожена ли доска (игровое поле)
    public DateTimeOffset? FreezeUntilUtc { get; set; } // Время, до которого доска будет заморожена (если включена функция заморозки)
    public bool IsExpired { get; set; } // Флаг, указывающий, истек ли матч (например, если время вышло или все игроки завершили игру)

    public int GetRemainingSeconds(DateTimeOffset nowUtc)
    {
        if (IsExpired)
            return 0;

        if (!IsRunning || EndsAtUtc is null)
            return DurationSec;

        var diff = (int)Math.Ceiling((EndsAtUtc.Value - nowUtc).TotalSeconds);
        return Math.Max(0, diff);
    }

    public bool IsFrozen(DateTimeOffset nowUtc) // Метод для проверки, заморожена ли доска в данный момент
    {
        if (!Settings.EnableFreeze)
            return false;

        if (FreezeUntilUtc is not null && nowUtc < FreezeUntilUtc.Value)
            return true;

        return IsBoardFrozen;
    }

    public MatchTimerDto ToTimerDto(DateTimeOffset nowUtc) => new(
        IsRunning: IsRunning,
        RemainingSeconds: GetRemainingSeconds(nowUtc),
        TotalSeconds: DurationSec,
        RoundNumber: RoundNumber,
        IsBoardFrozen: IsFrozen(nowUtc)); // Метод для преобразования состояния матча в DTO (Data Transfer Object) для передачи клиенту
}

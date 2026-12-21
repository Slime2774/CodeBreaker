using System.Collections.Concurrent;
using CodeBreaker.Server.Models;
using CodeBreaker.Shared.Contracts;
using CodeBreaker.Shared.Models;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace CodeBreaker.Server.Services;

public sealed class MatchTimerService(
    IRoomManager roomManager,
    IHubContext<Hubs.GameHub, IGameHubClient> hubContext,
    ILogger<MatchTimerService> logger) : BackgroundService
{
    private readonly ConcurrentDictionary<string, RoomMatchState> _roomStates = new();

    public RoomMatchState GetOrCreateState(string roomId, RoomSettingsDto? settings = null)
    {
        var normalized = roomId.Trim().ToUpperInvariant();
        return _roomStates.GetOrAdd(normalized, _ =>
        {
            var cfg = settings ?? new RoomSettingsDto();
            var duration = NormalizeDuration(cfg);
            return new RoomMatchState
            {
                Settings = cfg with { DurationSec = duration },
                DurationSec = duration,
                IsRunning = false,
                RoundNumber = 1
            };
        });
    }

    public void StartMatch(string roomId, RoomSettingsDto? settings = null)
    {
        var state = GetOrCreateState(roomId, settings);
        var now = DateTimeOffset.UtcNow;
        state.DurationSec = NormalizeDuration(state.Settings);
        state.EndsAtUtc = now.AddSeconds(state.DurationSec);
        state.IsExpired = false;
        state.IsRunning = true;
        state.IsBoardFrozen = false;
        state.FreezeUntilUtc = null;

    }

    public void RemoveRoom(string roomId) =>
        _roomStates.TryRemove(roomId.Trim().ToUpperInvariant(), out _);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(1));

        while (!stoppingToken.IsCancellationRequested &&
               await timer.WaitForNextTickAsync(stoppingToken))
        {
            var now = DateTimeOffset.UtcNow;

            foreach (var (roomId, state) in _roomStates)
            {
                if (!state.IsRunning)
                    continue;

                var room = roomManager.GetRoom(roomId);
                if (room is null || room.Players.IsEmpty)
                {
                    RemoveRoom(roomId);
                    continue;
                }

                var remaining = state.GetRemainingSeconds(now);
                if (remaining <= 0)
                {
                    state.IsRunning = false;
                    state.IsExpired = true;
                    state.EndsAtUtc = null;
                    room.IsMatchRunning = false;
                    room.MatchEndsAtUtc = null;
                    logger.LogInformation("Таймер матча в комнате {RoomId} завершён.", roomId);
                }

                try
                {
                    await hubContext.Clients.Group(roomId).TimerTick(state.ToTimerDto(now));
                }
                catch (Exception ex)
                {
                    logger.LogDebug(ex, "Не удалось отправить TimerTick в комнату {RoomId}.", roomId);
                }
            }
        }
    }

    private static int NormalizeDuration(RoomSettingsDto settings) => settings.Mode switch
    {
        GameMode.Sprint => settings.DurationSec > 0 ? settings.DurationSec : 900,
        GameMode.Blitz => settings.DurationSec > 0 ? settings.DurationSec : 180,
        _ => settings.DurationSec > 0 ? settings.DurationSec : 1800
    };
}

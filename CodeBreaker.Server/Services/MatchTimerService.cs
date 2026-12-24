using System.Collections.Concurrent;
using System.Text.Json;
using CodeBreaker.Server.Data;
using CodeBreaker.Server.Models;
using CodeBreaker.Shared.Contracts;
using CodeBreaker.Shared.Models;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace CodeBreaker.Server.Services;

public sealed class MatchTimerService(
    IRoomManager roomManager,
    IHubContext<Hubs.GameHub, IGameHubClient> hubContext,
    ILogger<MatchTimerService> logger,
    IServiceScopeFactory? scopeFactory = null) : BackgroundService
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

    public RoomMatchState? GetState(string roomId)
    {
        if (string.IsNullOrWhiteSpace(roomId))
            return null;

        _roomStates.TryGetValue(roomId.Trim().ToUpperInvariant(), out var state);
        return state;
    }

    public void StartMatch(string roomId, RoomSettingsDto? settings = null)
    {
        var state = GetOrCreateState(roomId, settings);
        if (settings is not null)
        {
            var normalizedDuration = NormalizeDuration(settings);
            state.Settings = settings with { DurationSec = normalizedDuration };
        }

        var now = DateTimeOffset.UtcNow;
        state.DurationSec = NormalizeDuration(state.Settings);
        state.EndsAtUtc = state.Settings.Mode == GameMode.Race && state.Settings.Unlimited
            ? null : now.AddSeconds(state.DurationSec);
        state.RoundNumber = 1;
        state.ResetMatchFinishedFlag();
        state.IsExpired = false;
        state.IsRunning = true;
        state.IsBoardFrozen = false;
        state.FreezeUntilUtc = null;
    }

    public void RemoveRoom(string roomId) =>
        _roomStates.TryRemove(roomId.Trim().ToUpperInvariant(), out _);

    public async Task SaveFinishedMatchAsync(
        Room room,
        RoomMatchState state,
        int? totalLevels,
        IMatchHistoryService matchHistory,
        CancellationToken ct = default)
    {
        var playersSnapshot = room.Players.Values.ToList();
        if (playersSnapshot.Count == 0)
            return;

        if (!state.TryMarkMatchFinishedSaved())
            return;

        List<Player> rankedPlayers;
        lock (room)
        {
            rankedPlayers = room.Game.Standings(room);
            if (room.Settings.Mode == GameMode.Exam) rankedPlayers.RemoveAll(p => p.Spectating);
        }

        int matchId;
        if (room.CurrentMatchId is int existingId)
        {
            matchId = existingId;
        }
        else
        {
            var match = await matchHistory.StartMatchAsync(
                room.RoomId,
                state.Settings.Mode.ToString(),
                state.Settings.Difficulty,
                JsonSerializer.Serialize(state.Settings),
                DateTime.UtcNow,
                ct);
            matchId = match.Id;
            room.CurrentMatchId = matchId;
        }

        var participants = new List<MatchParticipantEntity>(rankedPlayers.Count);
        for (var i = 0; i < rankedPlayers.Count; i++)
        {
            var p = rankedPlayers[i];
            var pId = await matchHistory.GetOrCreatePlayerAsync(p.Name, ct);
            participants.Add(new MatchParticipantEntity
            {
                PlayerId = pId,
                Place = i + 1,
                Score = p.Score,
                PenaltySeconds = p.AppliedPenalty,
                Attempts = p.Attempts,
                SolvedLevels = GetSolvedLevels(p, totalLevels)
            });
        }

        await matchHistory.FinishMatchAsync(matchId, participants, ct);
    }

    public async Task ProcessTickAsync(DateTimeOffset now, CancellationToken ct = default)
    {
        foreach (var (roomId, state) in _roomStates)
        {
            var room = roomManager.GetRoom(roomId);
            if (room == null) { RemoveRoom(roomId); continue; }
            bool save, changed = false;
            RoomStateV4Dto snapshot;
            lock (room)
            {
                foreach (var p in room.Players.Values.Where(p => p.ReconnectUntil <= now).ToArray())
                {
                    // Держим результаты отключившихся до записи экзамена, даже после срока возврата.
                    if (state.IsRunning && room.Settings.Mode == GameMode.Exam) continue;
                    if (state.IsRunning && room.Settings.Mode == GameMode.BattleRoyale)
                        room.Game.Withdraw(room, state, p.Name, now);
                    roomManager.RemovePlayer(p.ConnectionId);
                    changed = true;
                }
                if (room.Players.IsEmpty) { RemoveRoom(roomId); continue; }
                if (changed) room.Game.AdvanceBlitzIfSolved(room, state, now);
                if (!state.IsRunning && !changed) continue;
                if (state.IsRunning && state.GetRemainingSeconds(now) <= 0)
                {
                    room.Game.Advance(room, state, now, true);
                    changed = true;
                }
                if (state.IsFrozen(now) && !state.IsBoardFrozen)
                {
                    room.Game.Freeze(room, state, now);
                    state.IsBoardFrozen = room.IsBoardFrozen = true;
                    changed = true;
                }
                save = state.IsExpired && !room.Saving;
                if (save) room.Saving = true;
                snapshot = room.ToV4Dto(room.Settings.LevelCount, now) with { Timer = state.ToTimerDto(now) };
            }
            if (save)
            {
                try { await SaveFinishedMatchFromScopeAsync(room, state, ct); }
                finally { room.Saving = false; }
            }
            try
            {
                var group = hubContext.Clients.Group(roomId);
                if (changed)
                {
                    await group.RoomStateV4Updated(snapshot);
                    await group.RoomStateUpdated(new(roomId, snapshot.TotalLevels, snapshot.Players));
                }
                await group.TimerTick(snapshot.Timer);
            }
            catch (Exception ex)
            {
                logger.LogDebug(ex, "Не удалось отправить TimerTick в комнату {RoomId}.", roomId);
            }
        }
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(1));

        while (!stoppingToken.IsCancellationRequested &&
               await timer.WaitForNextTickAsync(stoppingToken))
        {
            await ProcessTickAsync(DateTimeOffset.UtcNow, stoppingToken);
        }
    }

    private async Task SaveFinishedMatchFromScopeAsync(Room room, RoomMatchState state, CancellationToken ct)
    {
        if (scopeFactory is null)
            return;

        try
        {
            using var scope = scopeFactory.CreateScope();
            var matchHistory = scope.ServiceProvider.GetService<IMatchHistoryService>();
            if (matchHistory is null)
                return;

            var totalLevels = room.Settings.LevelCount > 0 ? room.Settings.LevelCount : (int?)null;
            await SaveFinishedMatchAsync(room, state, totalLevels, matchHistory, ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Не удалось сохранить завершённый по таймеру матч в SQLite для комнаты {RoomId}.", room.RoomId);
        }
    }

    private static int GetSolvedLevels(Player player, int? totalLevels) =>
        player.IsFinished && totalLevels is not null
            ? Math.Max(player.SolvedCount, totalLevels.Value)
            : player.SolvedCount;

    private static int NormalizeDuration(RoomSettingsDto settings) => settings.Mode switch
    {
        GameMode.Sprint => settings.DurationSec > 0 ? settings.DurationSec : 900,
        GameMode.Blitz => settings.DurationSec > 0 ? settings.DurationSec : 180,
        _ => settings.DurationSec > 0 ? settings.DurationSec : 1800
    };
}

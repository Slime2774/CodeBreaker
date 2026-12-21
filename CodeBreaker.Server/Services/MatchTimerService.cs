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
        state.EndsAtUtc = now.AddSeconds(state.DurationSec);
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

        var rankedPlayers = RankPlayers(playersSnapshot, state.Settings.Mode, totalLevels);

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
                PenaltySeconds = p.PenaltySeconds,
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
                state.IsBoardFrozen = false;
                state.FreezeUntilUtc = null;
                room.IsMatchRunning = false;
                room.MatchEndsAtUtc = null;
                room.IsBoardFrozen = false;
                room.FreezeUntilUtc = null;

                logger.LogInformation("Таймер матча в комнате {RoomId} завершён.", roomId);
                await SaveFinishedMatchFromScopeAsync(room, state, ct);
            }
            else if (state.IsFrozen(now) && !state.IsBoardFrozen)
            {
                state.IsBoardFrozen = true;
                room.IsBoardFrozen = true;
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

    private static List<Player> RankPlayers(List<Player> players, GameMode mode, int? totalLevels) =>
        mode switch
        {
            GameMode.Blitz => players
                .OrderByDescending(p => p.Score)
                .ThenByDescending(p => GetSolvedLevels(p, totalLevels))
                .ThenBy(p => p.PenaltySeconds)
                .ThenBy(p => p.Attempts)
                .ToList(),
            GameMode.Sprint => players
                .OrderByDescending(p => GetSolvedLevels(p, totalLevels))
                .ThenBy(p => p.PenaltySeconds)
                .ThenByDescending(p => p.Score)
                .ThenBy(p => p.Attempts)
                .ToList(),
            _ => players
                .OrderByDescending(p => p.IsFinished)
                .ThenByDescending(p => GetSolvedLevels(p, totalLevels))
                .ThenBy(p => p.PenaltySeconds)
                .ThenByDescending(p => p.Score)
                .ThenBy(p => p.Attempts)
                .ToList()
        };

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

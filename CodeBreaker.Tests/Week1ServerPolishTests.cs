using System.Text.Json;
using CodeBreaker.Sandbox;
using CodeBreaker.Server.Data;
using CodeBreaker.Server.Hubs;
using CodeBreaker.Server.Models;
using CodeBreaker.Server.Services;
using CodeBreaker.Shared.Contracts;
using CodeBreaker.Shared.Models;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace CodeBreaker.Tests;

public sealed class Week1ServerPolishTests
{
    [Fact]
    public void RoomMatchState_SprintFreeze_TurnsOnAtLastTwoMinutesAndUnfreezesOnExpiry()
    {
        var now = DateTimeOffset.UtcNow;
        var state = new RoomMatchState
        {
            Settings = new RoomSettingsDto(Mode: GameMode.Sprint, DurationSec: 900, EnableFreeze: true),
            DurationSec = 900,
            IsRunning = true,
            EndsAtUtc = now.AddSeconds(121)
        };

        Assert.False(state.IsFrozen(now));

        state.EndsAtUtc = now.AddSeconds(120);
        Assert.True(state.IsFrozen(now));

        state.IsExpired = true;
        Assert.Equal(0, state.GetRemainingSeconds(now));
        Assert.False(state.IsFrozen(now));
    }

    [Fact]
    public void SandboxOptions_DefaultDockerImage_UsesV4Tag()
    {
        var options = new SandboxOptions();
        Assert.Equal("codebreaker-sandbox-worker:v4", options.DockerImage);
    }

    [Fact]
    public void RoomManager_GetAllRooms_ReturnsActiveRooms()
    {
        var manager = new RoomManager();
        var r1 = manager.CreateRoom();
        var r2 = manager.CreateRoom();

        var ids = manager.GetAllRooms().Select(r => r.RoomId).ToHashSet();
        Assert.Contains(r1.RoomId, ids);
        Assert.Contains(r2.RoomId, ids);
    }

    [Fact]
    public async Task MatchTimerService_OnTimerExpiry_CallsFinishMatchOnceWithPlacesAndSettingsJson()
    {
        var roomManager = new RoomManager();
        var room = roomManager.CreateRoom();
        var settings = new RoomSettingsDto(
            Mode: GameMode.Sprint,
            Difficulty: "Medium",
            LevelCount: 5,
            DurationSec: 900,
            AllowViewOpponentCode: true,
            EnableFreeze: true);
        room.Settings = settings;

        var p1 = roomManager.JoinRoom(room.RoomId, "c1", "Alice").Player!;
        var p2 = roomManager.JoinRoom(room.RoomId, "c2", "Bob").Player!;

        p1.SolvedCount = 2;
        p1.PenaltySeconds = 300;
        p1.Attempts = 3;
        p1.Score = 200;

        p2.SolvedCount = 3;
        p2.PenaltySeconds = 0;
        p2.Attempts = 3;
        p2.Score = 300;

        var history = new RecordingMatchHistoryService();
        var scopeFactory = new SingleServiceScopeFactory(typeof(IMatchHistoryService), history);
        var service = new MatchTimerService(
            roomManager,
            new NoOpHubContext(),
            NullLogger<MatchTimerService>.Instance,
            scopeFactory);

        var startTime = DateTimeOffset.UtcNow;
        service.StartMatch(room.RoomId, settings);
        var state = service.GetState(room.RoomId)!;
        state.EndsAtUtc = startTime.AddSeconds(60);

        await service.ProcessTickAsync(startTime);
        Assert.True(state.IsFrozen(startTime));
        Assert.True(state.IsBoardFrozen);
        Assert.Equal(0, history.FinishCalls);

        await service.ProcessTickAsync(startTime.AddSeconds(61));
        Assert.True(state.IsExpired);
        Assert.False(state.IsRunning);
        Assert.False(state.IsBoardFrozen);
        Assert.Equal(1, history.StartCalls);
        Assert.Equal(1, history.FinishCalls);
        Assert.Equal(history.StartCalls, room.CurrentMatchId);

        var savedSettings = JsonSerializer.Deserialize<RoomSettingsDto>(history.LastSettingsJson!);
        Assert.NotNull(savedSettings);
        Assert.True(savedSettings!.AllowViewOpponentCode);
        Assert.True(savedSettings.EnableFreeze);

        // В SaveFinishedMatchAsync игроки сохраняются после сортировки: Bob (1-е место) -> id 1, Alice (2-е место) -> id 2
        Assert.Equal(1, history.LastParticipants.Single(p => p.PlayerId == 1).Place);
        Assert.Equal(3, history.LastParticipants.Single(p => p.PlayerId == 1).SolvedLevels);
        Assert.Equal(2, history.LastParticipants.Single(p => p.PlayerId == 2).Place);
        Assert.Equal(2, history.LastParticipants.Single(p => p.PlayerId == 2).SolvedLevels);

        await service.ProcessTickAsync(startTime.AddSeconds(120));
        Assert.Equal(1, history.FinishCalls);
    }

    private sealed class RecordingMatchHistoryService : IMatchHistoryService
    {
        private readonly Dictionary<string, int> _players = new(StringComparer.Ordinal);
        public int StartCalls { get; private set; }
        public int FinishCalls { get; private set; }
        public string? LastSettingsJson { get; private set; }
        public List<MatchParticipantEntity> LastParticipants { get; private set; } = [];

        public Task<int> GetOrCreatePlayerAsync(string nickname, CancellationToken ct = default)
        {
            if (!_players.TryGetValue(nickname, out var id))
            {
                id = _players.Count + 1;
                _players[nickname] = id;
            }
            return Task.FromResult(id);
        }

        public Task<MatchEntity> StartMatchAsync(
            string roomId,
            string mode,
            string difficulty,
            string settingsJson,
            DateTime startedAt,
            CancellationToken ct = default)
        {
            StartCalls++;
            LastSettingsJson = settingsJson;
            return Task.FromResult(new MatchEntity
            {
                Id = StartCalls,
                RoomId = roomId,
                GameMode = mode,
                Difficulty = difficulty,
                SettingsJson = settingsJson,
                StartedAt = startedAt,
                Status = "InProgress"
            });
        }

        public Task FinishMatchAsync(int matchId, IReadOnlyList<MatchParticipantEntity> participants, CancellationToken ct = default)
        {
            FinishCalls++;
            LastParticipants = participants.ToList();
            return Task.CompletedTask;
        }

        public Task SaveSubmissionAsync(
            int playerId,
            string roomId,
            int levelId,
            string code,
            string status,
            long durationMs,
            int? matchId = null,
            CancellationToken ct = default) => Task.CompletedTask;
    }

    private sealed class SingleServiceScopeFactory(Type serviceType, object instance) : IServiceScopeFactory
    {
        public IServiceScope CreateScope() => new SingleServiceScope(serviceType, instance);

        private sealed class SingleServiceScope(Type t, object inst) : IServiceScope, IServiceProvider
        {
            public IServiceProvider ServiceProvider => this;
            public object? GetService(Type serviceType) => serviceType == t ? inst : null;
            public void Dispose() { }
        }
    }

    private sealed class NoOpHubContext : IHubContext<GameHub, IGameHubClient>
    {
        private static readonly IGameHubClient NoOpClient = new NoOpHubClientImpl();
        public IHubClients<IGameHubClient> Clients { get; } = new NoOpClients(NoOpClient);
        public IGroupManager Groups { get; } = new NoOpGroups();

        private sealed class NoOpClients(IGameHubClient client) : IHubClients<IGameHubClient>
        {
            public IGameHubClient All => client;
            public IGameHubClient AllExcept(IReadOnlyList<string> excludedConnectionIds) => client;
            public IGameHubClient Client(string connectionId) => client;
            public IGameHubClient Clients(IReadOnlyList<string> connectionIds) => client;
            public IGameHubClient Group(string groupName) => client;
            public IGameHubClient GroupExcept(string groupName, IReadOnlyList<string> excludedConnectionIds) => client;
            public IGameHubClient Groups(IReadOnlyList<string> groupNames) => client;
            public IGameHubClient User(string userId) => client;
            public IGameHubClient Users(IReadOnlyList<string> userIds) => client;
        }

        private sealed class NoOpGroups : IGroupManager
        {
            public Task AddToGroupAsync(string connectionId, string groupName, CancellationToken cancellationToken = default) => Task.CompletedTask;
            public Task RemoveFromGroupAsync(string connectionId, string groupName, CancellationToken cancellationToken = default) => Task.CompletedTask;
        }

        private sealed class NoOpHubClientImpl : IGameHubClient
        {
            public Task RoomStateUpdated(RoomStateDto state) => Task.CompletedTask;
            public Task PlayerSolvedLevel(string playerName, int levelId) => Task.CompletedTask;
            public Task TimerTick(MatchTimerDto timer) => Task.CompletedTask;
            public Task RoomStateV4Updated(RoomStateV4Dto state) => Task.CompletedTask;
        }
    }
}

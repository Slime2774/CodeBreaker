using System.Security.Claims;
using System.Text.Json;
using Microsoft.Extensions.Hosting;
using CodeBreaker.Server.Data;
using CodeBreaker.Server.Hubs;
using CodeBreaker.Server.Models;
using CodeBreaker.Server.Services;
using CodeBreaker.Shared.Contracts;
using CodeBreaker.Shared.Models;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace CodeBreaker.Tests;

public sealed class GameHubCooldownTests
{
    [Fact]
    public async Task SubmitCode_WithinCooldown_ReturnsCooldownStatus()
    {
        var roomManager = new RoomManager();
        var room = roomManager.CreateRoom();
        var (_, _, _, player) = roomManager.JoinRoom(room.RoomId, "conn-1", "Alice");
        player!.LastSubmitTime = DateTime.UtcNow;

        var (hub, _) = CreateHub(roomManager, new FakeSandboxExecutor());
        var result = await hub.SubmitCode("public class Solution { public int Solve(int a, int b) => a + b; }");

        Assert.False(result.Success);
        Assert.Equal("Cooldown", result.Status);
    }

    [Fact]
    public async Task SubmitCode_AfterCooldownElapsed_ExecutesSandbox()
    {
        var roomManager = new RoomManager();
        var room = roomManager.CreateRoom();
        var (_, _, _, player) = roomManager.JoinRoom(room.RoomId, "conn-1", "Alice");
        player!.LastSubmitTime = DateTime.UtcNow - TimeSpan.FromSeconds(3);

        var sandbox = new FakeSandboxExecutor();
        var (hub, _) = CreateHub(roomManager, sandbox);

        var result = await hub.SubmitCode("public class Solution { public int Solve(int a, int b) => a + b; }");

        Assert.True(sandbox.Called);
        Assert.True(result.Success);
        Assert.Equal("Accepted", result.Status);
        Assert.Equal(1, player.Attempts);
        Assert.Equal(1, player.SolvedCount);
    }

    [Fact]
    public async Task SubmitCode_ExceedsMaxCodeSize_ReturnsCodeTooLarge()
    {
        var roomManager = new RoomManager();
        var room = roomManager.CreateRoom();
        roomManager.JoinRoom(room.RoomId, "conn-1", "Alice");

        var sandbox = new FakeSandboxExecutor();
        var (hub, _) = CreateHub(roomManager, sandbox);

        var oversizedCode = new string('a', 10 * 1024 + 1);
        var result = await hub.SubmitCode(oversizedCode);

        Assert.False(sandbox.Called);
        Assert.False(result.Success);
        Assert.Equal("CodeTooLarge", result.Status);
    }

    [Theory]
    [InlineData(GameMode.Race, 1800)]
    [InlineData(GameMode.Sprint, 900)]
    [InlineData(GameMode.Blitz, 180)]
    public async Task CreateRoomWithSettings_AppliesModeAndDefaultDuration(GameMode mode, int expectedDurationSec)
    {
        var roomManager = new RoomManager();
        var (hub, timerService) = CreateHub(roomManager, new FakeSandboxExecutor());

        var response = await hub.CreateRoomWithSettings("Alice", new RoomSettingsDto(Mode: mode, DurationSec: 0));

        Assert.True(response.Success);
        Assert.NotNull(response.RoomState);

        var room = roomManager.GetRoom(response.RoomState!.RoomId);
        var state = timerService.GetOrCreateState(response.RoomState.RoomId);

        Assert.NotNull(room);
        Assert.Equal(mode, room!.Settings.Mode);
        Assert.Equal(expectedDurationSec, room.DurationSec);
        Assert.Equal(expectedDurationSec, state.DurationSec);
    }

    [Fact]
    public async Task Blitz_ReservedPlayerBlocksEarlyAdvanceOnlyUntilSeatExpires()
    {
        var manager = new RoomManager();
        var (hub, timer) = CreateHub(manager, new FakeSandboxExecutor());
        var created = await hub.CreateRoomWithSettings("Alice", new(Mode: GameMode.Blitz));
        var id = created.RoomState!.RoomId;
        var room = manager.GetRoom(id)!;
        room.LevelIds = [1, 2, 3];
        room.Settings = room.Settings with { LevelCount = 3 };
        manager.JoinRoom(id, "conn-2", "Bob");
        await hub.StartMatch(id);
        var now = DateTimeOffset.UtcNow;
        Assert.True(manager.ReserveSeat(room, "conn-2", now));
        Assert.True((await hub.SubmitCode("ok")).Success);
        var state = timer.GetState(id)!;
        await timer.ProcessTickAsync(now.AddSeconds(59));
        Assert.Equal(1, state.RoundNumber);
        await timer.ProcessTickAsync(now.AddMinutes(1));
        Assert.Equal(2, state.RoundNumber);
        Assert.Equal(2, Assert.Single(room.Players.Values).CurrentLevel);
        Assert.Equal(state.DurationSec, state.GetRemainingSeconds(now.AddMinutes(1)));
    }

    [Fact]
    public async Task SubmitCode_WhenTimerExpired_ReturnsTimeExpired()
    {
        var roomManager = new RoomManager();
        var room = roomManager.CreateRoom();
        roomManager.JoinRoom(room.RoomId, "conn-1", "Alice");

        var sandbox = new FakeSandboxExecutor();
        var (hub, timerService) = CreateHub(roomManager, sandbox);

        await hub.StartMatch(room.RoomId);
        var state = timerService.GetOrCreateState(room.RoomId);
        state.EndsAtUtc = DateTimeOffset.UtcNow.AddSeconds(-1);

        var result = await hub.SubmitCode("public class Solution { public int Solve(int a, int b) => a + b; }");

        Assert.False(sandbox.Called);
        Assert.False(result.Success);
        Assert.Equal("TimeExpired", result.Status);
    }

    [Fact]
    public async Task SubmitCode_WrongAnswer_AddsPenaltyAndWrongAttempt()
    {
        var roomManager = new RoomManager();
        var room = roomManager.CreateRoom();
        var (_, _, _, player) = roomManager.JoinRoom(room.RoomId, "conn-1", "Alice");

        var sandbox = new FakeSandboxExecutor(succeed: false, status: "WrongAnswer");
        var (hub, _) = CreateHub(roomManager, sandbox);

        var result = await hub.SubmitCode("public class Solution { public int Solve(int a, int b) => a - b; }");

        Assert.True(sandbox.Called);
        Assert.False(result.Success);
        Assert.Equal(1, player!.Attempts);
        Assert.Equal(1, player.WrongAttempts);
        Assert.Equal(300, player.PenaltySeconds);
    }

    [Fact]
    public async Task Samples_DoNotReadHiddenTestsOrChangeProgress()
    {
        var manager = new RoomManager();
        var sandbox = new FakeSandboxExecutor();
        var (hub, _) = CreateHub(manager, sandbox);
        var join = await hub.CreateRoom("Alice");
        await hub.StartMatch(join.RoomState!.RoomId);
        var p = manager.GetByConnectionId("conn-1").Player!;
        p.LastSubmitTime = DateTime.UtcNow;
        var before = p.LastSubmitTime;
        Assert.True((await hub.RunSamples("code")).Success);
        Assert.Empty(sandbox.Request!.HiddenTests);
        Assert.Single(sandbox.Request.SampleTests);
        Assert.Equal(before, p.LastSubmitTime);
        Assert.Equal(0, p.Attempts);
        Assert.Equal(0, p.SolvedCount);
        Assert.Empty(p.Solutions);
        await Assert.ThrowsAsync<HubException>(() => hub.GetOpponentSolutions(1));
    }

    [Fact]
    public async Task Room_StartAndRematchRequireHost_AndSamplesCannotStartEarly()
    {
        var manager = new RoomManager();
        var (hub, timer) = CreateHub(manager, new FakeSandboxExecutor());
        var join = await hub.CreateRoomWithSettings("Alice", new RoomSettingsDto(Unlimited: true));
        string id = join.RoomState!.RoomId;
        Assert.Equal("Waiting", (await hub.RunSamples("code")).Status);
        manager.JoinRoom(id, "other", "Bob");
        hub.Context = new FakeHubCallerContext("other");
        await Assert.ThrowsAsync<HubException>(() => hub.StartMatch(id));
        hub.Context = new FakeHubCallerContext("conn-1");
        await hub.StartMatch(id);
        Assert.Null(timer.GetState(id)!.EndsAtUtc);
        await Assert.ThrowsAsync<HubException>(() => hub.StartMatch(id));
        Assert.True((await hub.SubmitCode("code")).GameCompleted);
        await hub.StartMatch(id);
        Assert.Equal(0, manager.GetByConnectionId("conn-1").Player!.Attempts);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RunningMatch_ReturnIsPrivateAndPreservesProgress(bool disconnect)
    {
        var manager = new RoomManager();
        var (hub, _) = CreateHub(manager, new FakeSandboxExecutor());
        var created = await hub.CreateRoom("Alice");
        var id = created.RoomState!.RoomId;
        await hub.StartMatch(id);
        var player = manager.GetByConnectionId("conn-1").Player!;
        player.Attempts = 7;
        var before = DateTimeOffset.UtcNow;
        if (disconnect) await hub.OnDisconnectedAsync(null);
        else await hub.LeaveRoom();

        Assert.InRange(player.ReconnectUntil!.Value, before.AddMinutes(1), DateTimeOffset.UtcNow.AddMinutes(1));
        Assert.Null(manager.GetByConnectionId("conn-1").Room);
        Assert.Empty(await hub.GetOpenRooms());
        Assert.Empty(await hub.GetReturnRooms(new() { [id] = "wrong" }));
        Assert.False((await hub.JoinRoom(id, "Bob")).Success);
        Assert.False((await hub.ResumeRoom(id, "wrong")).Success);
        var ticket = created.ResumeToken!;
        var available = Assert.Single(await hub.GetReturnRooms(new() { [id] = ticket }));
        Assert.Equal(id, available.RoomId);
        Assert.InRange(available.ReturnSeconds!.Value, 1, 60);

        var connection = disconnect ? "conn-2" : "conn-1";
        hub.Context = new FakeHubCallerContext(connection);
        var resumed = await hub.ResumeRoom(id, ticket);
        Assert.True(resumed.Success);
        Assert.Equal(7, Assert.Single(resumed.RoomState!.Players).Attempts);
        Assert.NotNull(resumed.CurrentLevel);
        Assert.Same(player, manager.GetByConnectionId(connection).Player);
        Assert.Equal("Alice", manager.GetRoom(id)!.Host);
        Assert.Null(player.ReconnectUntil);
        await hub.LeaveRoom();
        Assert.False((await hub.ResumeRoom(id, ticket)).Success);
        Assert.True((await hub.ResumeRoom(id, resumed.ResumeToken!)).Success);
    }

    [Fact]
    public async Task ExpiringSeatDoesNotRemoveAnotherRoomOnSameConnection()
    {
        var manager = new RoomManager();
        var (hub, timer) = CreateHub(manager, new FakeSandboxExecutor());
        var created = await hub.CreateRoom("Alice");
        var id = created.RoomState!.RoomId;
        manager.JoinRoom(id, "conn-2", "Bob");
        await hub.StartMatch(id);
        await hub.LeaveRoom();
        var deadline = manager.GetRoom(id)!.Players.Values.Single(p => p.Name == "Alice").ReconnectUntil!.Value;
        var other = await hub.CreateRoom("Alice");
        Assert.True(other.Success);
        await timer.ProcessTickAsync(deadline.AddMilliseconds(-1));
        Assert.Equal(2, manager.GetRoom(id)!.Players.Count);
        await timer.ProcessTickAsync(deadline);
        Assert.Equal("Bob", Assert.Single(manager.GetRoom(id)!.Players.Values).Name);
        Assert.Equal("Bob", manager.GetRoom(id)!.Host);
        Assert.Equal(other.RoomState!.RoomId, manager.GetByConnectionId("conn-1").Room!.RoomId);
        await hub.LeaveRoom();
        Assert.Null(manager.GetRoom(other.RoomState.RoomId));
        Assert.False((await hub.ResumeRoom(id, created.ResumeToken!)).Success);
    }

    [Fact]
    public async Task Exam_HidesTasksUntilStart_GradesStudentsAtDeadline()
    {
        var manager = new RoomManager();
        var (hub, timer) = CreateHub(manager, new FakeSandboxExecutor());
        var settings = new RoomSettingsDto(GameMode.Exam, "Easy", 1, 18000, true, true, Unlimited: true);
        Assert.False((await hub.CreateRoomWithSettings("Teacher", settings with { LevelCount = 2 })).Success);
        Assert.False((await hub.CreateRoomWithSettings("Teacher", settings with { DurationSec = 0 })).Success);
        Assert.False((await hub.CreateRoomWithSettings("Teacher", settings with { Difficulty = "Hard" })).Success);
        var created = await hub.CreateRoomWithSettings("Teacher", settings);
        Assert.True(created.Success);
        Assert.Null(created.CurrentLevel);
        string id = created.RoomState!.RoomId;
        var room = manager.GetRoom(id)!;
        Assert.False(room.Settings.AllowViewOpponentCode || room.Settings.Unlimited || room.Settings.EnableFreeze);
        manager.JoinRoom(id, "student", "Bob");
        await hub.StartMatch(id);
        Assert.Null(await hub.GetCurrentLevel());
        Assert.False((await hub.SubmitCode("code")).Success);
        hub.Context = new FakeHubCallerContext("student");
        Assert.NotNull(await hub.GetCurrentLevel());
        var state = timer.GetState(id)!;
        Assert.Equal(18000, state.DurationSec);
        Assert.True((await hub.SubmitCode("ok")).Success);
        Assert.True(state.IsRunning);
        await hub.LeaveRoom();
        var end = state.EndsAtUtc!.Value;
        await timer.ProcessTickAsync(end.AddSeconds(-1));
        Assert.Equal(2, room.Players.Count);
        await timer.ProcessTickAsync(end);
        Assert.True(room.Game.Finished);
        Assert.False(state.IsRunning);
        var history = new FakeMatchHistoryService();
        await timer.SaveFinishedMatchAsync(room, state, 1, history);
        Assert.Equal(1, Assert.Single(history.Saved).SolvedLevels);
        Assert.Equal("TimeExpired", (await SubmitLate()).Status);

        async Task<SubmissionResultDto> SubmitLate()
        {
            hub.Context = new FakeHubCallerContext("conn-1");
            return await hub.SubmitCode("late");
        }
    }

    [Fact]
    public async Task Custom_OnlyRunsProvidedArguments_NoProgressOrPenalty()
    {
        var manager = new RoomManager();
        var executor = new FakeSandboxExecutor();
        var (hub, _) = CreateHub(manager, executor);
        var created = await hub.CreateRoom("Student");
        await hub.StartMatch(created.RoomState!.RoomId);
        Assert.False((await hub.RunCustom("test", "bad")).Success);
        Assert.False((await hub.RunCustom("test", "{}")).Success);
        Assert.False(executor.Called);
        Assert.True((await hub.RunCustom("test", "[25,13]")).Success);
        Assert.True(executor.Request!.CustomRun);
        Assert.Empty(executor.Request.HiddenTests);
        Assert.Equal("[25,13]", Assert.Single(executor.Request.SampleTests).InputJson);
        var p = manager.GetByConnectionId("conn-1").Player!;
        Assert.Equal(0, p.Attempts);
        Assert.Equal(0, p.SolvedCount);
        Assert.Equal(0, p.PenaltySeconds);
        Assert.True((await hub.SubmitCode("answer")).Success);
        Assert.False(executor.Request!.CustomRun);
        Assert.NotEmpty(executor.Request.HiddenTests);
    }

    [Fact]
    public async Task Exam_TimerWritesOneResultPerStudentToSqlite()
    {
        await using var db = new SqliteConnection("Data Source=:memory:");
        await db.OpenAsync();
        await using var services = new ServiceCollection()
            .AddDbContext<CodeBreakerDbContext>(o => o.UseSqlite(db))
            .AddScoped<IMatchHistoryService, MatchHistoryService>()
            .BuildServiceProvider();
        using var scope = services.CreateScope();
        var context = scope.ServiceProvider.GetRequiredService<CodeBreakerDbContext>();
        await context.Database.EnsureCreatedAsync();
        var manager = new RoomManager();
        var room = manager.CreateRoom();
        room.Settings = new(GameMode.Exam, "Easy", 2, 60);
        room.LevelIds = [1, 2];
        manager.JoinRoom(room.RoomId, "teacher", "Host");
        var student = manager.JoinRoom(room.RoomId, "one", "Alice").Player!;
        manager.JoinRoom(room.RoomId, "two", "Bob");
        var timer = new MatchTimerService(manager,
            new FakeHubContext(new FakeHubCallerClients(), new FakeGroupManager()),
            NullLogger<MatchTimerService>.Instance, services.GetRequiredService<IServiceScopeFactory>());
        timer.StartMatch(room.RoomId, room.Settings);
        var state = timer.GetState(room.RoomId)!;
        room.IsMatchRunning = true;
        room.Game.Start(room, state, DateTimeOffset.UtcNow);
        room.Game.Record(room, state, student, 1, "code", true, "Accepted", DateTimeOffset.UtcNow);
        var deadline = state.EndsAtUtc!.Value;
        await timer.ProcessTickAsync(deadline);
        await timer.ProcessTickAsync(deadline.AddSeconds(1));
        var history = scope.ServiceProvider.GetRequiredService<IMatchHistoryService>();
        Assert.Equal(1, Assert.Single(await history.GetMatchHistory("Alice")).Solved);
        Assert.Equal(0, Assert.Single(await history.GetMatchHistory("Bob")).Solved);
        Assert.Empty(await history.GetMatchHistory("Host"));
        Assert.Equal(2, await context.MatchParticipants.CountAsync());
    }

    [Fact]
    public async Task Reload_PreservesExistingExamAndRejectsBrokenBank()
    {
        var path = Path.GetTempFileName();
        try
        {
            var host = Host.CreateApplicationBuilder();
            host.Configuration["LevelsPath"] = path;
            var executor = new FakeSandboxExecutor();
            using var loader = new LevelLoader(executor, NullLogger<LevelLoader>.Instance,
                host.Environment, host.Configuration);
            var test = new LevelTestCase { InputJson = "[1]", ExpectedOutputJson = "1" };
            LevelConfig TaskFor(int id) => new()
            {
                LevelId = id, Title = $"Task {id}", Description = "Identity", Difficulty = "Easy", Category = "Numbers",
                MethodSignature = "public int Solve(int x)", StarterCode = "return default;",
                TargetAlgorithm = "return x;", SampleTests = [test, test], HiddenTests = [test, test, test]
            };
            File.WriteAllText(path, JsonSerializer.Serialize(new[] { TaskFor(1) }));
            await loader.InitializeAsync();
            var (hub, _) = CreateHub(new RoomManager(), executor, loader);
            var settings = new RoomSettingsDto(GameMode.Exam, "Easy", 1, 120);
            var first = await hub.CreateRoomWithSettings("Alice", settings);
            await hub.StartMatch(first.RoomState!.RoomId);

            File.WriteAllText(path, "[");
            await Assert.ThrowsAnyAsync<JsonException>(() => loader.InitializeAsync());
            Assert.Equal(1, Assert.Single(loader.Levels).LevelId);

            File.WriteAllText(path, JsonSerializer.Serialize(new[] { TaskFor(2), TaskFor(3) }));
            await loader.InitializeAsync();
            Assert.Equal("Task 1", (await hub.GetCurrentLevel())!.Title);
            Assert.True((await hub.SubmitCode("return x;")).Success);
            var manager = new RoomManager();
            var (other, _) = CreateHub(manager, executor, loader);
            var second = await other.CreateRoomWithSettings("Bob", settings with { LevelCount = 2 });
            Assert.Equal(new[] { 2, 3 }, manager.GetRoom(second.RoomState!.RoomId)!.LevelIds.Order());
        }
        finally { File.Delete(path); }
    }

    [Theory]
    [InlineData(GameMode.Race)]
    [InlineData(GameMode.Exam)]
    public async Task Skip_SolveLastFourThenReturnToFirst(GameMode mode)
    {
        var manager = new RoomManager();
        var (hub, timer) = CreateHub(manager, new FakeSandboxExecutor(), new FakeLevelLoader(5));
        var entry = await hub.CreateRoomWithSettings("Alice", new(mode, "Easy", 5, 600));
        var room = manager.GetRoom(entry.RoomState!.RoomId)!;
        var me = room.Players["conn-1"];
        await Assert.ThrowsAsync<HubException>(() => hub.SelectTask(0, room.LevelId(1), 2));
        await hub.StartMatch(room.RoomId);
        int match = room.Game.Number, first = room.LevelId(1);
        var deadline = timer.GetState(room.RoomId)!.EndsAtUtc;
        await Assert.ThrowsAsync<HubException>(() => hub.SelectTask(match, first, 6));
        await Assert.ThrowsAsync<HubException>(() => hub.SelectTask(match - 1, first, 2));
        await hub.SelectTask(match, first, 5);
        Assert.Equal(first, (await hub.SelectTask(match, room.LevelId(5), 1)).LevelId);
        await hub.SelectTask(match, first, 2);
        Assert.Equal(0, me.Attempts);
        Assert.Equal(0, me.PenaltySeconds);
        Assert.Equal(0, me.Score);
        Assert.Equal(deadline, timer.GetState(room.RoomId)!.EndsAtUtc);
        for (int i = 2; i <= 5; i++)
        {
            me.LastSubmitTime = DateTime.MinValue;
            var result = await hub.SubmitCode("ok");
            Assert.True(result.Success);
            Assert.Equal(room.LevelId(i % 5 + 1), result.NextLevel!.LevelId);
            Assert.False(room.Game.Finished);
        }
        Assert.Equal(4, me.SolvedCount);
        Assert.False(me.IsFinished);
        await Assert.ThrowsAsync<HubException>(() => hub.SelectTask(match, first, 3));
        me.LastSubmitTime = DateTime.MinValue;
        Assert.True((await hub.SubmitCode("ok")).Success);
        Assert.True(me.IsFinished);
        Assert.Equal(5, me.Attempts);
        Assert.Equal(500, me.Score);
        Assert.Equal(mode == GameMode.Race, room.Game.Finished);
        await Assert.ThrowsAsync<HubException>(() => hub.SelectTask(match, first, 2));
    }

    [Theory]
    [InlineData(GameMode.Blitz)]
    [InlineData(GameMode.BattleRoyale)]
    [InlineData(GameMode.Sprint)]
    public async Task Skip_DisabledInOtherModes(GameMode mode)
    {
        var manager = new RoomManager();
        var (hub, _) = CreateHub(manager, new FakeSandboxExecutor(), new FakeLevelLoader(5));
        var entry = await hub.CreateRoomWithSettings("Alice", new(mode));
        var room = manager.GetRoom(entry.RoomState!.RoomId)!;
        manager.JoinRoom(room.RoomId, "conn-2", "Bob");
        await hub.StartMatch(room.RoomId);
        await Assert.ThrowsAsync<HubException>(() => hub.SelectTask(room.Game.Number, room.LevelId(1), 2));
        Assert.Equal(1, room.Players["conn-1"].CurrentLevel);
    }

    [Fact]
    public async Task Skip_ExamRejectsHostAndLateSwitchAndKeepsOtherStudentOnFirstTask()
    {
        var manager = new RoomManager();
        var (hub, timer) = CreateHub(manager, new FakeSandboxExecutor(), new FakeLevelLoader(5));
        var created = await hub.CreateRoomWithSettings("Teacher", new(GameMode.Exam));
        var room = manager.GetRoom(created.RoomState!.RoomId)!;
        manager.JoinRoom(room.RoomId, "b", "Bob");
        manager.JoinRoom(room.RoomId, "c", "Carol");
        await hub.StartMatch(room.RoomId);
        int n = room.Game.Number;
        await Assert.ThrowsAsync<HubException>(() => hub.SelectTask(n, room.LevelId(1), 2));
        hub.Context = new FakeHubCallerContext("b");
        await hub.SelectTask(n, room.LevelId(1), 3);
        Assert.Equal(1, room.Players["c"].CurrentLevel);
        timer.GetState(room.RoomId)!.EndsAtUtc = DateTimeOffset.UtcNow.AddSeconds(-1);
        await Assert.ThrowsAsync<HubException>(() => hub.SelectTask(n, room.LevelId(3), 1));
    }

    private static (GameHub Hub, MatchTimerService TimerService) CreateHub(
        IRoomManager roomManager,
        ISandboxExecutor sandboxExecutor, ILevelLoader? loader = null)
    {
        var clients = new FakeHubCallerClients();
        var groups = new FakeGroupManager();
        var timerService = new MatchTimerService(
            roomManager,
            new FakeHubContext(clients, groups),
            NullLogger<MatchTimerService>.Instance);

        var hub = new GameHub(
            roomManager,
            sandboxExecutor,
            loader ?? new FakeLevelLoader(),
            timerService,
            new FakeMatchHistoryService(),
            NullLogger<GameHub>.Instance)
        {
            Context = new FakeHubCallerContext("conn-1"),
            Clients = clients,
            Groups = groups
        };

        return (hub, timerService);
    }

    private sealed class FakeHubContext(
        IHubClients<IGameHubClient> clients,
        IGroupManager groups) : IHubContext<GameHub, IGameHubClient>
    {
        public IHubClients<IGameHubClient> Clients => clients;
        public IGroupManager Groups => groups;
    }

    private sealed class FakeSandboxExecutor(bool succeed = true, string status = "Accepted") : ISandboxExecutor
    {
        public SandboxRequest? Request { get; private set; }
        public bool Called { get; private set; }

        public Task<SandboxExecutionResult> ExecuteAsync(SandboxRequest request, CancellationToken ct)
        {
            Request = request;
            Called = true;
            return Task.FromResult(new SandboxExecutionResult(
                Success: succeed,
                Status: status,
                Message: succeed ? "Все тесты пройдены." : "Неверный ответ.",
                Outcomes: [new TestOutcomeDto(0, succeed, false, "[1,2]", succeed ? "3" : "-1", "3")]));
        }
    }

    private sealed class FakeLevelLoader(int count = 1) : ILevelLoader
    {
        private static readonly LevelConfig Level1 = new()
        {
            LevelId = 1,
            Title = "Test Level", Difficulty = "Easy",
            Description = "Desc",
            MethodSignature = "int Solve(int a, int b)",
            StarterCode = "",
            SampleTests = [new LevelTestCase { InputJson = "[1,2]", ExpectedOutputJson = "3" }],
            HiddenTests = [new LevelTestCase { InputJson = "[2,2]", ExpectedOutputJson = "4" }]
        };

        public int TotalLevels => Levels.Count;
        public IReadOnlyList<LevelConfig> Levels { get; } = Enumerable.Range(1, count).Select(i =>
            i == 1 ? Level1 : new LevelConfig { LevelId = i, Difficulty = "Easy", Title = $"Task {i}",
                SampleTests = Level1.SampleTests, HiddenTests = Level1.HiddenTests }).ToArray();
        public Task InitializeAsync(CancellationToken ct = default) => Task.CompletedTask;
        public LevelConfig? GetLevelConfig(int levelId) => Levels.FirstOrDefault(l => l.LevelId == levelId);
        public LevelDto? GetLevelDto(int levelId) => GetLevelConfig(levelId)?.ToDto();
    }

    private sealed class FakeMatchHistoryService : IMatchHistoryService
    {
        public Task<int> GetOrCreatePlayerAsync(string nickname, CancellationToken ct = default)
            => Task.FromResult(1);

        public Task<MatchEntity> StartMatchAsync(
            string roomId,
            string mode,
            string difficulty,
            string settingsJson,
            DateTime startedAt,
            CancellationToken ct = default)
            => Task.FromResult(new MatchEntity());

        public IReadOnlyList<MatchParticipantEntity> Saved { get; private set; } = [];
        public Task FinishMatchAsync(
            int matchId,
            IReadOnlyList<MatchParticipantEntity> participants,
            CancellationToken ct = default)
        {
            Saved = participants;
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
            CancellationToken ct = default)
            => Task.CompletedTask;
    }

    private sealed class FakeHubCallerContext(string connectionId) : HubCallerContext
    {
        public override string ConnectionId => connectionId;
        public override string? UserIdentifier => null;
        public override ClaimsPrincipal? User => null;
        public override IDictionary<object, object?> Items { get; } = new Dictionary<object, object?>();
        public override IFeatureCollection Features { get; } = new FeatureCollection();
        public override CancellationToken ConnectionAborted => CancellationToken.None;
        public override void Abort() { }
    }

    private sealed class FakeHubCallerClients : IHubCallerClients<IGameHubClient>
    {
        private static readonly IGameHubClient NoOp = new NoOpClient();
        public IGameHubClient All => NoOp;
        public IGameHubClient AllExcept(IReadOnlyList<string> excludedConnectionIds) => NoOp;
        public IGameHubClient Caller => NoOp;
        public IGameHubClient Client(string connectionId) => NoOp;
        public IGameHubClient Clients(IReadOnlyList<string> connectionIds) => NoOp;
        public IGameHubClient Group(string groupName) => NoOp;
        public IGameHubClient GroupExcept(string groupName, IReadOnlyList<string> excludedConnectionIds) => NoOp;
        public IGameHubClient Groups(IReadOnlyList<string> groupNames) => NoOp;
        public IGameHubClient Others => NoOp;
        public IGameHubClient OthersInGroup(string groupName) => NoOp;
        public IGameHubClient User(string userId) => NoOp;
        public IGameHubClient Users(IReadOnlyList<string> userIds) => NoOp;
    }

    private sealed class NoOpClient : IGameHubClient
    {
        public Task RoomStateUpdated(RoomStateDto state) => Task.CompletedTask;
        public Task PlayerSolvedLevel(string playerName, int levelId) => Task.CompletedTask;
        public Task RoomStateV4Updated(RoomStateV4Dto state) => Task.CompletedTask;
        public Task TimerTick(MatchTimerDto timer) => Task.CompletedTask;
    }

    private sealed class FakeGroupManager : IGroupManager
    {
        public Task AddToGroupAsync(string connectionId, string groupName, CancellationToken cancellationToken = default)
            => Task.CompletedTask;
        public Task RemoveFromGroupAsync(string connectionId, string groupName, CancellationToken cancellationToken = default)
            => Task.CompletedTask;
    }
}

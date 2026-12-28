using System.Diagnostics;
using System.Text;
using System.Text.Json;
using CodeBreaker.Server.Data;
using CodeBreaker.Server.Models;
using CodeBreaker.Server.Services;
using CodeBreaker.Shared.Contracts;
using CodeBreaker.Shared.Models;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.Logging;

namespace CodeBreaker.Server.Hubs;

public sealed class GameHub(
    IRoomManager roomManager,
    ISandboxExecutor sandboxExecutor,
    ILevelLoader levelLoader,
    MatchTimerService matchTimerService,
    IMatchHistoryService matchHistory,
    ILogger<GameHub> logger) : Hub<IGameHubClient>, IGameHubServer
{
    private const int MaxCodeSizeBytes = 10 * 1024;
    private static readonly TimeSpan SubmitCooldown = TimeSpan.FromSeconds(2);

    private LevelConfig? FindLevel(Room room, int id) =>
        room.TasksById.Count == 0 ? levelLoader.GetLevelConfig(id) : room.TasksById.GetValueOrDefault(id);

    public Task<JoinRoomResponse> CreateRoom(string playerName) => CreateRoomWithSettings(playerName, null);

    public async Task<JoinRoomResponse> CreateRoomWithSettings(string playerName, RoomSettingsDto? settings)
    {
        if (string.IsNullOrWhiteSpace(playerName) || playerName.Trim().Length > 24 ||
            roomManager.GetByConnectionId(Context.ConnectionId).Room != null)
            return Failure("Проверьте имя и выйдите из предыдущей комнаты.");

        var s = settings ?? new();
        if (!Enum.IsDefined(s.Mode) || !Enum.IsDefined(s.BracketMode) ||
            s.Difficulty is not ("Easy" or "Medium" or "Hard" or "Mix"))
            return Failure("Проверьте режим и сложность.");
        if (s.Mode == GameMode.Exam)
        {
            if (s.DurationSec is < 60 or > 2147483640 || s.LevelCount < 1)
                return Failure("Укажите хотя бы одну задачу и одну минуту.");
            s = s with { Unlimited = false, EnableFreeze = false, AllowViewOpponentCode = false };
        }
        int duration = s.Mode switch
        {
            GameMode.Exam => s.DurationSec,
            GameMode.Sprint => 900,
            GameMode.Blitz => Math.Clamp(s.DurationSec, 180, 300),
            _ => s.DurationSec <= 0 ? 1800 : Math.Min(s.DurationSec, 14400)
        };
        var levels = levelLoader.Levels.Where(l => s.Difficulty == "Mix" || l.Difficulty == s.Difficulty)
            .ToArray();
        if (levels.Length == 0) return Failure("Нет задач выбранной сложности.");
        int count = s.Mode switch
        {
            GameMode.BattleRoyale => 4,
            GameMode.Blitz => Math.Clamp(s.LevelCount, 3, 5),
            _ => Math.Max(1, s.LevelCount)
        };
        if (s.Mode == GameMode.Exam)
        {
            if (count > levels.Length)
                return Failure($"Для этой сложности доступно задач: {levels.Length}. Уменьшите количество.");
            Random.Shared.Shuffle(levels);
        }
        var room = roomManager.CreateRoom();
        var selected = levels.Take(count).ToArray();
        room.TasksById = selected.ToDictionary(l => l.LevelId);
        room.LevelIds = selected.Select(l => l.LevelId).ToArray();
        room.DurationSec = duration;
        room.Settings = s with { LevelCount = room.LevelIds.Length, DurationSec = duration };
        matchTimerService.GetOrCreateState(room.RoomId, room.Settings);
        return await JoinRoom(room.RoomId, playerName);
    }

    public Task<IReadOnlyList<OpenRoomDto>> GetOpenRooms() =>
        Task.FromResult<IReadOnlyList<OpenRoomDto>>(roomManager.GetAllRooms()
            .Where(r => !r.IsMatchRunning && !r.Game.Finished && r.Players.Count is > 0 and < 16)
            .OrderBy(r => r.RoomId)
            .Select(r => new OpenRoomDto(r.RoomId, r.Settings.Mode, r.Settings.Difficulty,
                r.Players.Count, 16, "Waiting")).ToArray());

    public Task<IReadOnlyList<OpenRoomDto>> GetReturnRooms(Dictionary<string, string> tickets)
    {
        var result = new List<OpenRoomDto>();
        foreach (var (id, token) in tickets)
        {
            if (roomManager.GetRoom(id) is not { } room) continue;
            lock (room)
            {
                if (!room.IsMatchRunning || room.Game.Finished) continue;
                var player = room.Players.Values.FirstOrDefault(p => p.ResumeToken == token);
                var now = DateTimeOffset.UtcNow;
                if (player?.ReconnectUntil is not { } until || until <= now) continue;
                result.Add(new(room.RoomId, room.Settings.Mode, room.Settings.Difficulty,
                    room.Players.Count, 16, "Resume", (int)Math.Ceiling((until - now).TotalSeconds)));
            }
        }
        return Task.FromResult<IReadOnlyList<OpenRoomDto>>(result);
    }

    public async Task StartMatch(string roomId)
    {
        var (room, host) = roomManager.GetByConnectionId(Context.ConnectionId);
        if (room == null || room.RoomId != roomId || host == null || host.Name != room.Host)
            throw new HubException("Только создатель комнаты может начать матч.");

        lock (room)
        {
            if (room.IsMatchRunning || room.Saving || room.Players.Values.Any(p => p.ReconnectUntil != null))
                throw new HubException("Дождитесь завершения матча или переподключения игроков.");
            if (room.Settings.Mode == GameMode.BattleRoyale)
            {
                if (!MatchEngine.ValidSize(room.Players.Count, room.Settings.BracketMode))
                    throw new HubException("Нужно чётное число участников 2–16. Сетка без пропусков допускает 2, 4, 8 или 16.");
                if (room.LevelIds.Length < Math.Ceiling(Math.Log2(room.Players.Count)))
                    throw new HubException("Недостаточно задач для сетки.");
            }

            room.CurrentMatchId = null;
            room.IsMatchRunning = true;
            matchTimerService.StartMatch(roomId, room.Settings);
            var state = matchTimerService.GetOrCreateState(roomId);
            room.MatchEndsAtUtc = state.EndsAtUtc;
            room.Game.Start(room, state, DateTimeOffset.UtcNow);
        }
        try
        {
            var match = await matchHistory.StartMatchAsync(room.RoomId, room.Settings.Mode.ToString(),
                room.Settings.Difficulty, JsonSerializer.Serialize(room.Settings), DateTime.UtcNow);
            room.CurrentMatchId = match.Id;
        }
        catch (Exception ex) { logger.LogError(ex, "Ошибка создания матча {Room}", roomId); }
        await BroadcastRoomState(room);
    }

    private static JoinRoomResponse Failure(string message) => new(false, message, null, null);

    public async Task<JoinRoomResponse> JoinRoom(string roomId, string playerName)
    {
        if (playerName?.Trim().Length > 24) return Failure("Слишком длинное имя.");
        var result = roomManager.JoinRoom(roomId, Context.ConnectionId, playerName ?? "");
        if (result.Room == null || result.Player == null) return Failure(result.ErrorMessage ?? "Ошибка входа.");
        return await Enter(result.Room, result.Player);
    }

    public async Task<JoinRoomResponse> ResumeRoom(string roomId, string token)
    {
        var room = roomManager.GetRoom(roomId);
        if (room == null || roomManager.Resume(room, token, Context.ConnectionId) is not { } player)
            return Failure("Время переподключения истекло.");
        return await Enter(room, player);
    }

    private async Task<JoinRoomResponse> Enter(Room room, Player player)
    {
        await Groups.AddToGroupAsync(Context.ConnectionId, room.RoomId);
        await BroadcastRoomState(room);
        return new(true, null, room.ToDto(room.Settings.LevelCount), await GetCurrentLevel(), player.ResumeToken);
    }

    public Task<LevelDto?> GetCurrentLevel()
    {
        var (room, player) = roomManager.GetByConnectionId(Context.ConnectionId);
        return Task.FromResult(room == null || player == null ||
            (room.Settings.Mode == GameMode.Exam && (!room.IsMatchRunning || player.Spectating)) ? null :
            FindLevel(room, room.LevelId(player.CurrentLevel))?.ToDto());
    }

    public async Task<LevelDto> SelectTask(int matchNumber, int fromId, int position)
    {
        var (room, player) = roomManager.GetByConnectionId(Context.ConnectionId);
        if (room == null || player == null || !room.Settings.Mode.CanSkip())
            throw new HubException("Выбор задачи доступен только в Гонке и Экзамене.");
        if (!player.SubmitLock.Wait(0)) throw new HubException("Дождитесь окончания проверки.");
        try
        {
            var timer = matchTimerService.GetOrCreateState(room.RoomId, room.Settings);
            LevelDto task;
            lock (room)
            {
                if (!room.IsMatchRunning || !timer.IsRunning || timer.IsExpired ||
                    timer.GetRemainingSeconds(DateTimeOffset.UtcNow) == 0 ||
                    room.Game.Number != matchNumber || player.Spectating || player.IsFinished ||
                    !room.Players.ContainsKey(Context.ConnectionId) || room.LevelId(player.CurrentLevel) != fromId)
                    throw new HubException("Сейчас нельзя сменить задачу.");
                if (position < 1 || position > room.LevelIds.Length)
                    throw new HubException("Нет такой задачи.");
                int id = room.LevelId(position);
                if (player.Solutions.ContainsKey(id)) throw new HubException("Задача уже решена.");
                task = FindLevel(room, id)?.ToDto() ?? throw new HubException("Задача недоступна.");
                player.CurrentLevel = position;
            }
            await BroadcastRoomState(room);
            return task;
        }
        finally { player.SubmitLock.Release(); }
    }

    public async Task LeaveRoom()
    {
        var id = Context.ConnectionId;
        var (room, player) = roomManager.GetByConnectionId(id);
        if (room == null || player == null) return;
        var state = matchTimerService.GetOrCreateState(room.RoomId, room.Settings);
        lock (room)
        {
            if (!roomManager.ReserveSeat(room, id, DateTimeOffset.UtcNow))
                roomManager.RemovePlayer(id);
        }
        await Groups.RemoveFromGroupAsync(id, room.RoomId);
        if (room.Players.IsEmpty) matchTimerService.RemoveRoom(room.RoomId);
        else
        {
            if (room.Game.Finished) await Save(room, state);
            await BroadcastRoomState(room);
        }
    }

    public override async Task OnDisconnectedAsync(Exception? exception)
    {
        await LeaveRoom();
        await base.OnDisconnectedAsync(exception);
    }

    public Task<LeaderDto[]> GetLeaderboard() => matchHistory.GetLeaderboard();
    public Task<HistoryDto[]> GetMatchHistory(string nickname) => matchHistory.GetMatchHistory(nickname);
    public Task<int[]> GetSolvedLevels(string nickname) => matchHistory.GetSolvedLevels(nickname);

    public Task<SolutionDto[]> GetOpponentSolutions(int levelId)
    {
        var (room, player) = roomManager.GetByConnectionId(Context.ConnectionId);
        if (room == null || player == null || !room.Settings.AllowViewOpponentCode)
            throw new HubException("Автор комнаты скрыл решения.");
        lock (room)
        {
            if (!room.Game.Finished && (!player.Solutions.ContainsKey(levelId) ||
                matchTimerService.GetState(room.RoomId)?.IsFrozen(DateTimeOffset.UtcNow) == true))
                throw new HubException("Решения пока недоступны.");
            return Task.FromResult(room.Players.Values.Where(p => p != player && p.Solutions.ContainsKey(levelId))
                .Select(p => new SolutionDto(p.Name, p.Solutions[levelId])).ToArray());
        }
    }

    public Task<SubmissionResultDto> RunSamples(string code) => Check(code, true);
    public Task<SubmissionResultDto> SubmitCode(string code) => Check(code, false);

    public Task<SubmissionResultDto> RunCustom(string code, string input)
    {
        if (string.IsNullOrWhiteSpace(input) || Encoding.UTF8.GetByteCount(input) > 8192)
            return Task.FromResult(Reject("InvalidInput", "Введите аргументы в формате JSON до 8 КБ."));
        try
        {
            using var json = JsonDocument.Parse(input);
            if (json.RootElement.ValueKind != JsonValueKind.Array) throw new JsonException();
        }
        catch (JsonException)
        {
            return Task.FromResult(Reject("InvalidInput", "Нужен JSON-массив аргументов, как в примерах."));
        }
        return Check(code, true, input);
    }

    private async Task<SubmissionResultDto> Check(string code, bool samples, string? customInput = null)
    {
        var (room, player) = roomManager.GetByConnectionId(Context.ConnectionId);
        if (room == null || player == null) return Reject("NotInRoom", "Вы не в комнате.");
        if (string.IsNullOrWhiteSpace(code)) return Reject("EmptyCode", "Введите код.");
        if (Encoding.UTF8.GetByteCount(code) > MaxCodeSizeBytes) return Reject("CodeTooLarge", "Лимит кода 10 КБ.");
        if (!player.SubmitLock.Wait(0)) return Reject("SubmissionInProgress", "Проверка уже идёт.");
        try
        {
            var state = matchTimerService.GetOrCreateState(room.RoomId, room.Settings);
            bool expired() => state.IsExpired || state.IsRunning && state.GetRemainingSeconds(DateTimeOffset.UtcNow) == 0;
            int number, index, id;
            lock (room)
            {
                if (expired()) return Reject("TimeExpired", "Время матча вышло.");
                if (!state.IsRunning && room.LevelIds.Length > 0)
                    return Reject("Waiting", "Дождитесь начала матча.");
                if (player.IsFinished || player.Spectating) return Reject("AlreadyFinished", "Ожидайте следующего раунда.");
                if (!samples && DateTime.UtcNow - player.LastSubmitTime < SubmitCooldown)
                    return Reject("Cooldown", "Между отправками должно пройти 2 секунды.");
                number = room.Game.Number;
                index = player.CurrentLevel;
                id = room.LevelId(index);
                if (!samples) player.LastSubmitTime = DateTime.UtcNow;
            }

            var level = FindLevel(room, id);
            if (level == null) return Reject("LevelNotFound", "Уровень не найден.");
            var request = new SandboxRequest(code, level.MethodSignature,
                customInput == null ? level.ToDto().SampleTests : [new TestCaseDto(customInput, "null")],
                samples ? [] : level.HiddenTests.Select(t => new TestCaseDto(t.InputJson, t.ExpectedOutputJson)).ToArray(),
                level.TimeLimitMs, level.MemoryLimitMb, CustomRun: customInput != null);
            var clock = Stopwatch.StartNew();
            SandboxExecutionResult result;
            try { result = await sandboxExecutor.ExecuteAsync(request, Context.ConnectionAborted); }
            catch (OperationCanceledException) { return Reject("Cancelled", "Проверка прервана."); }
            catch (Exception ex)
            {
                logger.LogError(ex, "Ошибка проверки уровня {Id}", id);
                return Reject("InternalError", "Ошибка сервера проверки.");
            }
            clock.Stop();
            if (result.Success && result.Outcomes.Count == 0) return Reject("LevelNotConfigured", "Нет тестов.");

            LevelDto? next = null;
            if (!samples && result.Status is not ("WorkerNotFound" or "WorkerCrash" or "ProtocolError" or "WorkerError" or "DockerUnavailable"))
            {
                bool finish, announce;
                lock (room)
                {
                    if (expired() || player.Spectating || player.CurrentLevel != index ||
                        room.Game.Number != number || !room.Players.ContainsKey(Context.ConnectionId))
                        return Reject("RoundEnded", "Раунд уже завершён.");
                    room.Game.Record(room, state, player, id, code, result.Success, result.Status, DateTimeOffset.UtcNow);
                    finish = room.Game.Finished;
                    if (finish) room.Saving = true;
                    announce = result.Success && !state.IsFrozen(DateTimeOffset.UtcNow);
                    if (player.CurrentLevel != index) next = FindLevel(room, room.LevelId(player.CurrentLevel))?.ToDto();
                }
                try
                {
                    var playerId = await matchHistory.GetOrCreatePlayerAsync(player.Name);
                    await matchHistory.SaveSubmissionAsync(playerId, room.RoomId, id, code, result.Status,
                        clock.ElapsedMilliseconds, room.CurrentMatchId);
                }
                catch (Exception ex) { logger.LogError(ex, "Ошибка записи отправки"); }
                if (finish) await Save(room, state);
                if (announce) await Clients.Group(room.RoomId).PlayerSolvedLevel(player.Name, id);
                await BroadcastRoomState(room);
            }
            return new(result.Success, result.Status, result.Message, SanitizeOutcomes(result.Outcomes),
                next, !samples && (player.IsFinished || room.Game.Finished));
        }
        finally { player.SubmitLock.Release(); }
    }

    private async Task Save(Room room, RoomMatchState state)
    {
        try { await matchTimerService.SaveFinishedMatchAsync(room, state, room.Settings.LevelCount, matchHistory); }
        catch (Exception ex) { logger.LogError(ex, "Не удалось сохранить матч {Room}", room.RoomId); }
        finally { room.Saving = false; }
    }

    private async Task BroadcastRoomState(Room room)
    {
        var state = matchTimerService.GetOrCreateState(room.RoomId, room.Settings);
        var now = DateTimeOffset.UtcNow;
        RoomStateV4Dto snapshot;
        lock (room) snapshot = room.ToV4Dto(room.Settings.LevelCount, now) with { Timer = state.ToTimerDto(now) };
        var group = Clients.Group(room.RoomId);
        await group.RoomStateUpdated(new(room.RoomId, snapshot.TotalLevels, snapshot.Players));
        await group.RoomStateV4Updated(snapshot);
    }

    private static IReadOnlyList<TestOutcomeDto> SanitizeOutcomes(IReadOnlyList<TestOutcomeDto> outcomes)
    {
        if (outcomes.Count == 0)
            return outcomes;

        return outcomes
            .Select(o => o.IsHidden
                ? o with { Input = null, ActualOutput = null, ExpectedOutput = null }
                : o)
            .ToList();
    }

    private static SubmissionResultDto Reject(string status, string message) => new(
        Success: false,
        Status: status,
        Message: message,
        Outcomes: [],
        NextLevel: null,
        GameCompleted: false);
}

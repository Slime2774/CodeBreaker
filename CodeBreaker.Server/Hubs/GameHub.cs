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
    private const int DefaultTimeLimitMs = 3000;
    private const int DefaultMemoryLimitMb = 128;
    private static readonly TimeSpan SubmitCooldown = TimeSpan.FromSeconds(2);

    public async Task<JoinRoomResponse> CreateRoom(string playerName)
        => await CreateRoomWithSettings(playerName, null);

    public async Task<JoinRoomResponse> CreateRoomWithSettings(string playerName, RoomSettingsDto? settings)
    {
        if (string.IsNullOrWhiteSpace(playerName))
        {
            logger.LogWarning("CreateRoom отклонён: пустое имя игрока (ConnectionId={ConnectionId}).", Context.ConnectionId);
            return new JoinRoomResponse(false, "Имя игрока не может быть пустым.", null, null);
        }

        var room = roomManager.CreateRoom();
        var joinResult = roomManager.JoinRoom(room.RoomId, Context.ConnectionId, playerName);

        if (!joinResult.Success || joinResult.Room is null || joinResult.Player is null)
        {
            logger.LogWarning(
                "CreateRoom не удался для {PlayerName} (ConnectionId={ConnectionId}): {Error}",
                playerName,
                Context.ConnectionId,
                joinResult.ErrorMessage);
            return new JoinRoomResponse(false, joinResult.ErrorMessage ?? "Не удалось создать комнату.", null, null);
        }

        var normalized = NormalizeSettings(settings);
        room.Settings = normalized;
        room.DurationSec = normalized.DurationSec;

        var state = matchTimerService.GetOrCreateState(room.RoomId, normalized);
        state.Settings = normalized;
        state.DurationSec = normalized.DurationSec;

        try
        {
            await Groups.AddToGroupAsync(Context.ConnectionId, room.RoomId);

            logger.LogInformation(
                "Сессия создана: комната {RoomId}, режим {Mode}, создатель {PlayerName} (ConnectionId={ConnectionId}).",
                room.RoomId,
                normalized.Mode,
                joinResult.Player.Name,
                Context.ConnectionId);

            await BroadcastRoomState(room);

            var roomState = room.ToDto(GetEffectiveTotalLevels(room));
            var currentLevel = levelLoader.GetLevelDto(joinResult.Player.CurrentLevel);
            return new JoinRoomResponse(true, null, roomState, currentLevel);
        }
        catch (Exception ex)
        {
            logger.LogWarning(
                ex,
                "Не удалось добавить соединение {ConnectionId} в группу или разослать состояние комнаты {RoomId}.",
                Context.ConnectionId,
                room.RoomId);

            var roomState = room.ToDto(GetEffectiveTotalLevels(room));
            var currentLevel = levelLoader.GetLevelDto(joinResult.Player.CurrentLevel);
            return new JoinRoomResponse(true, null, roomState, currentLevel);
        }
    }

    public async Task StartMatch(string roomId)
    {
        var room = roomManager.GetRoom(roomId);
        if (room is null)
            return;

        var state = matchTimerService.GetOrCreateState(room.RoomId, room.Settings);
        matchTimerService.StartMatch(room.RoomId, state.Settings);

        room.Settings = state.Settings;
        room.DurationSec = state.DurationSec;
        room.MatchEndsAtUtc = state.EndsAtUtc;
        room.IsMatchRunning = true;
        room.IsBoardFrozen = false;
        room.FreezeUntilUtc = null;

        // Создаём запись матча в SQLite при старте
        if (room.CurrentMatchId is null)
        {
            try
            {
                var match = await matchHistory.StartMatchAsync(
                    room.RoomId,
                    room.Settings.Mode.ToString(),
                    room.Settings.Difficulty,
                    JsonSerializer.Serialize(room.Settings),
                    DateTime.UtcNow,
                    CancellationToken.None);
                room.CurrentMatchId = match.Id;
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "Не удалось создать запись матча в SQLite для комнаты {RoomId}.", room.RoomId);
            }
        }

        await Clients.Group(room.RoomId).TimerTick(state.ToTimerDto(DateTimeOffset.UtcNow));
        await BroadcastRoomState(room);
    }

    public async Task<JoinRoomResponse> JoinRoom(string roomId, string playerName)
    {
        if (string.IsNullOrWhiteSpace(playerName))
        {
            logger.LogWarning("JoinRoom отклонён: пустое имя игрока (RoomId={RoomId}, ConnectionId={ConnectionId}).", roomId, Context.ConnectionId);
            return new JoinRoomResponse(false, "Имя игрока не может быть пустым.", null, null);
        }

        var joinResult = roomManager.JoinRoom(roomId, Context.ConnectionId, playerName);

        if (!joinResult.Success || joinResult.Room is null || joinResult.Player is null)
        {
            logger.LogWarning(
                "JoinRoom отклонён: комната {RoomId}, игрок {PlayerName} (ConnectionId={ConnectionId}), причина: {Error}",
                roomId,
                playerName,
                Context.ConnectionId,
                joinResult.ErrorMessage);
            return new JoinRoomResponse(false, joinResult.ErrorMessage, null, null);
        }

        var room = joinResult.Room;
        var totalLevels = GetEffectiveTotalLevels(room);

        try
        {
            await Groups.AddToGroupAsync(Context.ConnectionId, room.RoomId);

            logger.LogInformation(
                "Игрок вошёл в комнату: {PlayerName} -> {RoomId} (ConnectionId={ConnectionId}, игроков={PlayerCount}).",
                joinResult.Player.Name,
                room.RoomId,
                Context.ConnectionId,
                room.Players.Count);

            await BroadcastRoomState(room);

            var roomState = room.ToDto(totalLevels);
            var currentLevel = levelLoader.GetLevelDto(joinResult.Player.CurrentLevel);
            return new JoinRoomResponse(true, null, roomState, currentLevel);
        }
        catch (Exception ex)
        {
            logger.LogWarning(
                ex,
                "Не удалось добавить соединение {ConnectionId} в группу или разослать состояние комнаты {RoomId}.",
                Context.ConnectionId,
                room.RoomId);

            var roomState = room.ToDto(totalLevels);
            var currentLevel = levelLoader.GetLevelDto(joinResult.Player.CurrentLevel);
            return new JoinRoomResponse(true, null, roomState, currentLevel);
        }
    }

    public async Task LeaveRoom()
    {
        var connectionId = Context.ConnectionId;
        var (room, removedPlayer) = roomManager.RemovePlayer(connectionId);

        if (room is null)
            return;

        try
        {
            await Groups.RemoveFromGroupAsync(connectionId, room.RoomId);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Не удалось удалить соединение {ConnectionId} из группы комнаты {RoomId} при выходе.", connectionId, room.RoomId);
        }

        if (!room.Players.IsEmpty)
        {
            try
            {
                await BroadcastRoomState(room);
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "Не удалось разослать RoomStateUpdated в комнату {RoomId} после выхода игрока.", room.RoomId);
            }
        }
        else
        {
            matchTimerService.RemoveRoom(room.RoomId);
            logger.LogInformation("Комната {RoomId} опустела и удалена.", room.RoomId);
        }
    }

    public override async Task OnDisconnectedAsync(Exception? exception)
    {
        var connectionId = Context.ConnectionId;
        var (room, removedPlayer) = roomManager.RemovePlayer(connectionId);

        if (room is not null)
        {
            try
            {
                await Groups.RemoveFromGroupAsync(connectionId, room.RoomId);
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "Не удалось удалить соединение {ConnectionId} из группы комнаты {RoomId} при отключении.", connectionId, room.RoomId);
            }

            if (!room.Players.IsEmpty)
            {
                try
                {
                    await BroadcastRoomState(room);
                }
                catch (Exception ex)
                {
                    logger.LogWarning(ex, "Не удалось разослать RoomStateUpdated в комнату {RoomId} при отключении игрока.", room.RoomId);
                }
            }
            else
            {
                matchTimerService.RemoveRoom(room.RoomId);
                logger.LogInformation("Комната {RoomId} опустела после отключения и удалена.", room.RoomId);
            }
        }

        await base.OnDisconnectedAsync(exception);
    }

    public async Task<SubmissionResultDto> SubmitCode(string code)
    {
        var connectionId = Context.ConnectionId;

        var (room, player) = roomManager.GetByConnectionId(connectionId);
        if (room is null || player is null)
        {
            logger.LogWarning("SubmitCode отклонён: ConnectionId={ConnectionId} не состоит в комнате.", connectionId);
            return Reject("NotInRoom", "Вы не находитесь в комнате.");
        }

        var timerState = matchTimerService.GetOrCreateState(room.RoomId, room.Settings);
        bool IsTimeExpired() =>
            timerState.IsExpired ||
            (timerState.IsRunning && timerState.GetRemainingSeconds(DateTimeOffset.UtcNow) <= 0);

        if (IsTimeExpired())
        {
            return Reject("TimeExpired", "Время матча вышло.");
        }

        if (string.IsNullOrWhiteSpace(code))
            return Reject("EmptyCode", "Код решения не может быть пустым.");

        var codeSizeBytes = Encoding.UTF8.GetByteCount(code);
        if (codeSizeBytes > MaxCodeSizeBytes)
        {
            logger.LogWarning(
                "Лимит размера кода превышен: игрок {PlayerName}, комната {RoomId}, размер={CodeSizeBytes} байт (лимит={MaxBytes}).",
                player.Name, room.RoomId, codeSizeBytes, MaxCodeSizeBytes);

            return Reject(
                "CodeTooLarge",
                $"Размер кода превышает лимит {MaxCodeSizeBytes / 1024} КБ ({codeSizeBytes} байт).");
        }

        if (!player.SubmitLock.Wait(0))
        {
            return Reject("SubmissionInProgress", "Предыдущая отправка ещё проверяется. Дождитесь результата.");
        }

        try
        {
            if (!room.Players.ContainsKey(connectionId))
                return Reject("NotInRoom", "Вы не находитесь в комнате.");

            if (IsTimeExpired())
                return Reject("TimeExpired", "Время матча вышло.");

            if (player.IsFinished)
                return Reject("AlreadyFinished", "Вы уже прошли все уровни.");

            var now = DateTime.UtcNow;
            var elapsed = now - player.LastSubmitTime;
            if (elapsed < SubmitCooldown)
            {
                var remainingSeconds = Math.Max(0.1, (SubmitCooldown - elapsed).TotalSeconds);
                return Reject(
                    "Cooldown",
                    $"Подождите {remainingSeconds:F1} сек. перед следующей отправкой.");
            }

            var levelConfig = levelLoader.GetLevelConfig(player.CurrentLevel);
            if (levelConfig is null)
            {
                logger.LogError(
                    "Уровень не найден: LevelId={LevelId}, игрок {PlayerName}, комната {RoomId}.",
                    player.CurrentLevel, player.Name, room.RoomId);
                return Reject("LevelNotFound", $"Уровень {player.CurrentLevel} не найден.");
            }

            player.LastSubmitTime = now;

            var request = new SandboxRequest(
                PlayerCode: code,
                MethodSignature: levelConfig.MethodSignature,
                SampleTests: levelConfig.SampleTests
                    .Select(t => new TestCaseDto(t.InputJson, t.ExpectedOutputJson))
                    .ToList(),
                HiddenTests: levelConfig.HiddenTests
                    .Select(t => new TestCaseDto(t.InputJson, t.ExpectedOutputJson))
                    .ToList(),
                TimeLimitMs: levelConfig.TimeLimitMs > 0 ? levelConfig.TimeLimitMs : DefaultTimeLimitMs,
                MemoryLimitMb: levelConfig.MemoryLimitMb > 0 ? levelConfig.MemoryLimitMb : DefaultMemoryLimitMb);

            var stopwatch = Stopwatch.StartNew();
            SandboxExecutionResult executionResult;
            try
            {
                executionResult = await sandboxExecutor.ExecuteAsync(request, Context.ConnectionAborted);
            }
            catch (OperationCanceledException) when (Context.ConnectionAborted.IsCancellationRequested)
            {
                stopwatch.Stop();
                logger.LogInformation(
                    "Проверка отменена из-за отключения клиента: игрок {PlayerName}, комната {RoomId}, уровень {Level}, время={ElapsedMs}мс.",
                    player.Name, room.RoomId, player.CurrentLevel, stopwatch.ElapsedMilliseconds);
                return Reject("Cancelled", "Проверка прервана из-за отключения клиента.");
            }
            catch (Exception ex)
            {
                stopwatch.Stop();
                logger.LogError(
                    ex,
                    "Ошибка при вызове ISandboxExecutor для игрока {PlayerName} (комната {RoomId}, уровень {Level}, время={ElapsedMs}мс).",
                    player.Name, room.RoomId, player.CurrentLevel, stopwatch.ElapsedMilliseconds);
                return Reject("InternalError", "Внутренняя ошибка сервера при проверке решения.");
            }
            stopwatch.Stop();

            if (executionResult.Status == "SecurityViolation")
            {
                logger.LogWarning(
                    "Нарушение безопасности (SecurityViolation): игрок {PlayerName}, комната {RoomId}, уровень {Level}, размер={CodeSizeBytes} байт, время={ElapsedMs}мс, причина={Message}",
                    player.Name, room.RoomId, player.CurrentLevel, codeSizeBytes, stopwatch.ElapsedMilliseconds, executionResult.Message);
            }
            else
            {
                logger.LogInformation(
                    "Проверка завершена: игрок {PlayerName}, комната {RoomId}, уровень {Level}, статус={Status}, успех={Success}, размер={CodeSizeBytes} байт, время={ElapsedMs}мс.",
                    player.Name, room.RoomId, player.CurrentLevel, executionResult.Status, executionResult.Success, codeSizeBytes, stopwatch.ElapsedMilliseconds);
            }

            // --- СОХРАНЕНИЕ ОТПРАВКИ В SQLITE (с привязкой к matchId) ---
            try
            {
                var playerId = await matchHistory.GetOrCreatePlayerAsync(player.Name, CancellationToken.None);
                await matchHistory.SaveSubmissionAsync(
                    playerId,
                    room.RoomId,
                    player.CurrentLevel,
                    code,
                    executionResult.Status,
                    stopwatch.ElapsedMilliseconds,
                    room.CurrentMatchId,
                    CancellationToken.None);
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "Не удалось сохранить отправку в SQLite.");
            }
            // ------------------------------------------------------

            if (executionResult.Success && executionResult.Outcomes.Count == 0)
            {
                executionResult = new SandboxExecutionResult(
                    Success: false,
                    Status: "LevelNotConfigured",
                    Message: "Код прошёл проверку и скомпилировался, но для уровня ещё не подключены тесты.",
                    Outcomes: []);
            }

            var isInfrastructureError = executionResult.Status is
                "WorkerNotFound" or "WorkerCrash" or "ProtocolError" or "WorkerError";
            var isLevelNotConfigured = executionResult.Status == "LevelNotConfigured";
            var stillInRoom = room.Players.ContainsKey(connectionId);
            var totalLevels = GetEffectiveTotalLevels(room);
            LevelDto? nextLevel = null;

            if (!isInfrastructureError && !isLevelNotConfigured && stillInRoom)
            {
                player.Attempts++;
                ApplySubmissionOutcome(room, timerState, player, executionResult.Success);

                if (executionResult.Success)
                {
                    var solvedLevel = player.CurrentLevel;

                    if (solvedLevel >= totalLevels)
                    {
                        player.IsFinished = true;

                        // --- СОХРАНЕНИЕ МАТЧА В SQLITE ПРИ ЗАВЕРШЕНИИ ---
                        try
                        {
                            int matchId;
                            if (room.CurrentMatchId is int existingId)
                            {
                                matchId = existingId;
                            }
                            else
                            {
                                var match = await matchHistory.StartMatchAsync(
                                    room.RoomId,
                                    room.Settings.Mode.ToString(),
                                    room.Settings.Difficulty,
                                    JsonSerializer.Serialize(room.Settings),
                                    DateTime.UtcNow,
                                    CancellationToken.None);
                                matchId = match.Id;
                                room.CurrentMatchId = matchId;
                            }

                            var orderedPlayers = room.Players.Values
                                .OrderByDescending(p => p.IsFinished)
                                .ThenByDescending(p => p.CurrentLevel)
                                .ThenBy(p => p.Attempts)
                                .ToList();

                            var participants = new List<MatchParticipantEntity>();
                            var place = 1;
                            foreach (var p in orderedPlayers)
                            {
                                var pId = await matchHistory.GetOrCreatePlayerAsync(p.Name, CancellationToken.None);
                                participants.Add(new MatchParticipantEntity
                                {
                                    PlayerId = pId,
                                    Place = place++,
                                    Score = p.Score,
                                    PenaltySeconds = p.PenaltySeconds,
                                    Attempts = p.Attempts,
                                    SolvedLevels = p.IsFinished ? totalLevels : Math.Max(0, p.CurrentLevel - 1)
                                });
                            }

                            await matchHistory.FinishMatchAsync(matchId, participants, CancellationToken.None);
                        }
                        catch (Exception ex)
                        {
                            logger.LogWarning(ex, "Не удалось сохранить матч в SQLite.");
                        }
                        // --------------------------------------------------

                        logger.LogInformation(
                            "Игрок прошёл все уровни: {PlayerName}, комната {RoomId}, попыток={Attempts}.",
                            player.Name, room.RoomId, player.Attempts);
                    }
                    else
                    {
                        player.CurrentLevel++;
                        nextLevel = levelLoader.GetLevelDto(player.CurrentLevel);
                    }

                    if (!Context.ConnectionAborted.IsCancellationRequested)
                    {
                        try
                        {
                            await Clients.Group(room.RoomId).PlayerSolvedLevel(player.Name, solvedLevel);
                        }
                        catch (Exception ex)
                        {
                            logger.LogWarning(ex, "Не удалось разослать PlayerSolvedLevel для комнаты {RoomId}.", room.RoomId);
                        }
                    }
                }

                if (!Context.ConnectionAborted.IsCancellationRequested)
                {
                    try
                    {
                        await BroadcastRoomState(room);
                    }
                    catch (Exception ex)
                    {
                        logger.LogWarning(ex, "Не удалось разослать RoomStateUpdated для комнаты {RoomId}.", room.RoomId);
                    }
                }
            }

            return new SubmissionResultDto(
                Success: executionResult.Success,
                Status: executionResult.Status,
                Message: executionResult.Message,
                Outcomes: SanitizeOutcomes(executionResult.Outcomes),
                NextLevel: nextLevel,
                GameCompleted: player.IsFinished);
        }
        finally
        {
            player.SubmitLock.Release();
        }
    }

    private int GetEffectiveTotalLevels(Room room)
    {
        if (levelLoader.TotalLevels <= 0)
            return room.Settings.LevelCount > 0 ? room.Settings.LevelCount : 5;

        return room.Settings.LevelCount > 0
            ? Math.Min(levelLoader.TotalLevels, room.Settings.LevelCount)
            : levelLoader.TotalLevels;
    }

    private static RoomSettingsDto NormalizeSettings(RoomSettingsDto? settings)
    {
        var s = settings ?? new RoomSettingsDto();
        var levelCount = Math.Clamp(s.LevelCount, 1, 18);
        var duration = s.DurationSec > 0
            ? s.DurationSec
            : s.Mode switch
            {
                GameMode.Blitz => 180,
                GameMode.Sprint => 900,
                _ => 1800
            };

        return s with { LevelCount = levelCount, DurationSec = duration };
    }

    private static void ApplySubmissionOutcome(Room room, RoomMatchState state, Player player, bool isAccepted)
    {
        var now = DateTimeOffset.UtcNow;

        if (isAccepted)
        {
            player.SolvedCount++;
            player.Score += state.Settings.Mode == GameMode.Blitz ? 200 : 100;

            if (state.Settings.EnableFreeze && state.IsRunning && state.GetRemainingSeconds(now) <= 60)
            {
                state.IsBoardFrozen = true;
                room.IsBoardFrozen = true;
            }
        }
        else
        {
            player.WrongAttempts++;
            player.PenaltySeconds += 30;
            if (state.Settings.Mode == GameMode.Blitz)
                player.Score = Math.Max(0, player.Score - 50);
        }
    }

    private async Task BroadcastRoomState(Room room)
    {
        var now = DateTimeOffset.UtcNow;
        var state = matchTimerService.GetOrCreateState(room.RoomId, room.Settings);
        var totalLevels = GetEffectiveTotalLevels(room);

        await Clients.Group(room.RoomId).RoomStateUpdated(room.ToDto(totalLevels));
        await Clients.Group(room.RoomId).RoomStateV4Updated(room.ToV4Dto(totalLevels, now) with
        {
            Timer = state.ToTimerDto(now)
        });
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
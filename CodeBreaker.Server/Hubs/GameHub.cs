using System.Diagnostics;
using System.Text;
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
    ILogger<GameHub> logger) : Hub<IGameHubClient>, IGameHubServer
{
    // Максимальный размер отправляемого кода в байтах UTF-8 (требование S-06: 10 КБ = 10 240 байт)
    private const int MaxCodeSizeBytes = 10 * 1024;

    // Лимиты песочницы по умолчанию из ТЗ (раздел 3.2, требования S-03 и S-04)
    private const int DefaultTimeLimitMs = 3000;
    private const int DefaultMemoryLimitMb = 128;

    // Минимальный интервал между повторными отправками кода от одного игрока (требование S-06)
    private static readonly TimeSpan SubmitCooldown = TimeSpan.FromSeconds(2);

    public async Task<JoinRoomResponse> CreateRoom(string playerName)
    {
        if (string.IsNullOrWhiteSpace(playerName))
        {
            logger.LogWarning("CreateRoom отклонён: пустое имя игрока (ConnectionId={ConnectionId}).", Context.ConnectionId);
            return new JoinRoomResponse(false, "Имя игрока не может быть пустым.", null, null);
        }

        // Создаём комнату и сразу добавляем в неё создателя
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

        // Подключаем соединение к SignalR-группе комнаты и рассылаем стартовое состояние
        try
        {
            await Groups.AddToGroupAsync(Context.ConnectionId, room.RoomId);

            logger.LogInformation(
                "Сессия создана: комната {RoomId}, создатель {PlayerName} (ConnectionId={ConnectionId}).",
                room.RoomId,
                joinResult.Player.Name,
                Context.ConnectionId);

            var roomState = room.ToDto(levelLoader.TotalLevels);
            await Clients.Group(room.RoomId).RoomStateUpdated(roomState);

            var currentLevel = levelLoader.GetLevelDto(joinResult.Player.CurrentLevel);
            return new JoinRoomResponse(true, null, roomState, currentLevel);
        }
        catch (Exception ex)
        {
            // Граничный сценарий: сбой SignalR не должен ломать создание комнаты
            logger.LogWarning(
                ex,
                "Не удалось добавить соединение {ConnectionId} в группу или разослать состояние комнаты {RoomId}.",
                Context.ConnectionId,
                room.RoomId);

            var roomState = room.ToDto(levelLoader.TotalLevels);
            var currentLevel = levelLoader.GetLevelDto(joinResult.Player.CurrentLevel);
            return new JoinRoomResponse(true, null, roomState, currentLevel);
        }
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

        // Добавляем игрока в группу комнаты и уведомляем всех об обновлении списка
        try
        {
            await Groups.AddToGroupAsync(Context.ConnectionId, room.RoomId);

            logger.LogInformation(
                "Игрок вошёл в комнату: {PlayerName} -> {RoomId} (ConnectionId={ConnectionId}, игроков={PlayerCount}).",
                joinResult.Player.Name,
                room.RoomId,
                Context.ConnectionId,
                room.Players.Count);

            var roomState = room.ToDto(levelLoader.TotalLevels);
            await Clients.Group(room.RoomId).RoomStateUpdated(roomState);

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

            var roomState = room.ToDto(levelLoader.TotalLevels);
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
            logger.LogWarning(
                ex,
                "Не удалось удалить соединение {ConnectionId} из группы комнаты {RoomId} при выходе.",
                connectionId,
                room.RoomId);
        }

        logger.LogInformation(
            "Игрок покинул комнату: {PlayerName} <- {RoomId} (ConnectionId={ConnectionId}, осталось={RemainingCount}).",
            removedPlayer?.Name ?? "unknown",
            room.RoomId,
            connectionId,
            room.Players.Count);

        // Если в комнате ещё остались игроки, рассылаем им обновлённый состав
        if (!room.Players.IsEmpty)
        {
            try
            {
                var roomState = room.ToDto(levelLoader.TotalLevels);
                await Clients.Group(room.RoomId).RoomStateUpdated(roomState);
            }
            catch (Exception ex)
            {
                logger.LogWarning(
                    ex,
                    "Не удалось разослать RoomStateUpdated в комнату {RoomId} после выхода игрока.",
                    room.RoomId);
            }
        }
        else
        {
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
                logger.LogWarning(
                    ex,
                    "Не удалось удалить соединение {ConnectionId} из группы комнаты {RoomId} при отключении.",
                    connectionId,
                    room.RoomId);
            }

            if (exception is null)
            {
                logger.LogInformation(
                    "Отключение игрока: {PlayerName} <- {RoomId} (ConnectionId={ConnectionId}, осталось={RemainingCount}).",
                    removedPlayer?.Name ?? "unknown",
                    room.RoomId,
                    connectionId,
                    room.Players.Count);
            }
            else
            {
                logger.LogWarning(
                    exception,
                    "Аварийное отключение игрока: {PlayerName} <- {RoomId} (ConnectionId={ConnectionId}).",
                    removedPlayer?.Name ?? "unknown",
                    room.RoomId,
                    connectionId);
            }

            // Уведомляем оставшихся участников о выходе игрока при обрыве соединения
            if (!room.Players.IsEmpty)
            {
                try
                {
                    var roomState = room.ToDto(levelLoader.TotalLevels);
                    await Clients.Group(room.RoomId).RoomStateUpdated(roomState);
                }
                catch (Exception ex)
                {
                    logger.LogWarning(
                        ex,
                        "Не удалось разослать RoomStateUpdated в комнату {RoomId} при отключении игрока.",
                        room.RoomId);
                }
            }
            else
            {
                logger.LogInformation("Комната {RoomId} опустела после отключения и удалена.", room.RoomId);
            }
        }

        await base.OnDisconnectedAsync(exception);
    }

    public async Task<SubmissionResultDto> SubmitCode(string code)
    {
        var connectionId = Context.ConnectionId;

        // 1. Проверяем активную сессию игрока в комнате (раздел 3.3 ТЗ)
        var (room, player) = roomManager.GetByConnectionId(connectionId);
        if (room is null || player is null)
        {
            logger.LogWarning("SubmitCode отклонён: ConnectionId={ConnectionId} не состоит в комнате.", connectionId);
            return Reject("NotInRoom", "Вы не находитесь в комнате.");
        }

        // 2. Отсекаем null/пустой код до захвата блокировки, чтобы не сбивать кулдаун
        if (string.IsNullOrWhiteSpace(code))
        {
            return Reject("EmptyCode", "Код решения не может быть пустым.");
        }

        // 3. Проверяем лимит 10 КБ строго в байтах UTF-8 (кириллица занимает 2 байта на символ)
        var codeSizeBytes = Encoding.UTF8.GetByteCount(code);
        if (codeSizeBytes > MaxCodeSizeBytes)
        {
            logger.LogWarning(
                "Лимит размера кода превышен: игрок {PlayerName}, комната {RoomId}, размер={CodeSizeBytes} байт (лимит={MaxBytes}).",
                player.Name,
                room.RoomId,
                codeSizeBytes,
                MaxCodeSizeBytes);

            return Reject(
                "CodeTooLarge",
                $"Размер кода превышает лимит {MaxCodeSizeBytes / 1024} КБ ({codeSizeBytes} байт).");
        }

        // 4. Защита от гонок и двойного клика: не ждём в очереди, а сразу отклоняем повторный вызов.
        if (!player.SubmitLock.Wait(0))
        {
            logger.LogDebug(
                "Параллельная отправка отклонена: игрок {PlayerName}, комната {RoomId}.",
                player.Name,
                room.RoomId);

            return Reject(
                "SubmissionInProgress",
                "Предыдущая отправка ещё проверяется. Дождитесь результата.");
        }

        try
        {
            // 5. Повторно проверяем, что игрок не успел выйти между GetByConnectionId и захватом замка
            if (!room.Players.ContainsKey(connectionId))
            {
                return Reject("NotInRoom", "Вы не находитесь в комнате.");
            }

            // 6. Если игрок уже завершил все уровни, новые отправки не принимаем
            if (player.IsFinished)
            {
                return Reject("AlreadyFinished", "Вы уже прошли все уровни.");
            }

            // 7. Проверяем серверный кулдаун 2 сек
            var now = DateTime.UtcNow;
            var elapsed = now - player.LastSubmitTime;
            if (elapsed < SubmitCooldown)
            {
                var remainingSeconds = Math.Max(0.1, (SubmitCooldown - elapsed).TotalSeconds);
                logger.LogInformation(
                    "Сработал кулдаун: игрок {PlayerName}, комната {RoomId}, осталось={RemainingSeconds:F1}с.",
                    player.Name,
                    room.RoomId,
                    remainingSeconds);

                return Reject(
                    "Cooldown",
                    $"Подождите {remainingSeconds:F1} сек. перед следующей отправкой.");
            }

            // Загружаем реальный уровень и тесты из LevelLoader
            var levelConfig = levelLoader.GetLevelConfig(player.CurrentLevel);
            if (levelConfig is null)
            {
                logger.LogError(
                    "Уровень не найден: LevelId={LevelId}, игрок {PlayerName}, комната {RoomId}.",
                    player.CurrentLevel,
                    player.Name,
                    room.RoomId);
                return Reject("LevelNotFound", $"Уровень {player.CurrentLevel} не найден.");
            }

            // Фиксируем момент отправки до старта песочницы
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

            // 8. Вызываем песочницу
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
                    player.Name,
                    room.RoomId,
                    player.CurrentLevel,
                    stopwatch.ElapsedMilliseconds);
                return Reject("Cancelled", "Проверка прервана из-за отключения клиента.");
            }
            catch (Exception ex)
            {
                stopwatch.Stop();
                logger.LogError(
                    ex,
                    "Ошибка при вызове ISandboxExecutor для игрока {PlayerName} (комната {RoomId}, уровень {Level}, время={ElapsedMs}мс).",
                    player.Name,
                    room.RoomId,
                    player.CurrentLevel,
                    stopwatch.ElapsedMilliseconds);

                return Reject("InternalError", "Внутренняя ошибка сервера при проверке решения.");
            }
            stopwatch.Stop();

            if (executionResult.Status == "SecurityViolation")
            {
                logger.LogWarning(
                    "Нарушение безопасности (SecurityViolation): игрок {PlayerName}, комната {RoomId}, уровень {Level}, размер={CodeSizeBytes} байт, время={ElapsedMs}мс, причина={Message}",
                    player.Name,
                    room.RoomId,
                    player.CurrentLevel,
                    codeSizeBytes,
                    stopwatch.ElapsedMilliseconds,
                    executionResult.Message);
            }
            else
            {
                logger.LogInformation(
                    "Проверка завершена: игрок {PlayerName}, комната {RoomId}, уровень {Level}, статус={Status}, успех={Success}, размер={CodeSizeBytes} байт, время={ElapsedMs}мс.",
                    player.Name,
                    room.RoomId,
                    player.CurrentLevel,
                    executionResult.Status,
                    executionResult.Success,
                    codeSizeBytes,
                    stopwatch.ElapsedMilliseconds);
            }

            // 9. Защита от ложного Accepted на пустом списке тестов
            if (executionResult.Success && executionResult.Outcomes.Count == 0)
            {
                executionResult = new SandboxExecutionResult(
                    Success: false,
                    Status: "LevelNotConfigured",
                    Message: "Код прошёл проверку и скомпилировался, но для уровня ещё не подключены тесты.",
                    Outcomes: []);
            }

            // 10. Сбои инфраструктуры песочницы не списывают попытку игрока
            var isInfrastructureError = executionResult.Status is
                "WorkerNotFound" or
                "WorkerCrash" or
                "ProtocolError" or
                "WorkerError";

            var isLevelNotConfigured = executionResult.Status == "LevelNotConfigured";

            // Проверяем, не покинул ли игрок комнату за время работы воркера
            var stillInRoom = room.Players.ContainsKey(connectionId);
            LevelDto? nextLevel = null;

            if (!isInfrastructureError && !isLevelNotConfigured && stillInRoom)
            {
                player.Attempts++;

                if (executionResult.Success)
                {
                    var solvedLevel = player.CurrentLevel;

                    if (solvedLevel >= levelLoader.TotalLevels)
                    {
                        player.IsFinished = true;
                        logger.LogInformation(
                            "Игрок прошёл все уровни: {PlayerName}, комната {RoomId}, попыток={Attempts}.",
                            player.Name,
                            room.RoomId,
                            player.Attempts);
                    }
                    else
                    {
                        player.CurrentLevel++;
                        nextLevel = levelLoader.GetLevelDto(player.CurrentLevel);
                        logger.LogInformation(
                            "Повышение уровня: {PlayerName}, комната {RoomId}, решён={SolvedLevel} -> следующий={NextLevel}.",
                            player.Name,
                            room.RoomId,
                            solvedLevel,
                            player.CurrentLevel);
                    }

                    if (!Context.ConnectionAborted.IsCancellationRequested)
                    {
                        try
                        {
                            await Clients.Group(room.RoomId).PlayerSolvedLevel(player.Name, solvedLevel);
                        }
                        catch (Exception ex)
                        {
                            logger.LogWarning(
                                ex,
                                "Не удалось разослать PlayerSolvedLevel для комнаты {RoomId}.",
                                room.RoomId);
                        }
                    }
                }

                if (!Context.ConnectionAborted.IsCancellationRequested)
                {
                    try
                    {
                        var roomState = room.ToDto(levelLoader.TotalLevels);
                        await Clients.Group(room.RoomId).RoomStateUpdated(roomState);
                    }
                    catch (Exception ex)
                    {
                        logger.LogWarning(
                            ex,
                            "Не удалось разослать RoomStateUpdated для комнаты {RoomId}.",
                            room.RoomId);
                    }
                }
            }

            // 11. Дополнительная защита S-05 на сервере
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

    // Маскирует вход, фактический вывод и ожидание для закрытых тестов (IsHidden == true)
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

    // Единый хелпер формирования отказа без результатов тестов
    private static SubmissionResultDto Reject(string status, string message) => new(
        Success: false,
        Status: status,
        Message: message,
        Outcomes: [],
        NextLevel: null,
        GameCompleted: false);
}
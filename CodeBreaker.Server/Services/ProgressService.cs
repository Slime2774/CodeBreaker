using System.Collections.Concurrent;
using Microsoft.AspNetCore.SignalR;

namespace Server.Progress;

public sealed class ProgressService : IProgressService
{
    private readonly IHubContext<RoomHub> _hubContext;

    // Хранилище прогресса: ключ вида "{roomId}:{playerId}"
    private readonly ConcurrentDictionary<string, PlayerProgressState> _states = new();
    private readonly ConcurrentDictionary<string, SemaphoreSlim> _locks = new();

    public ProgressService(IHubContext<RoomHub> hubContext)
    {
        _hubContext = hubContext;
    }

    public async Task<ProgressUpdateResult> HandleSubmitCodeAsync(
        string roomId,
        string playerId,
        string playerName,
        int submittedLevel,
        bool isPassed,
        string? senderConnectionId = null,
        CancellationToken cancellationToken = default)
    {
        var key = $"{roomId}:{playerId}";
        var gate = _locks.GetOrAdd(key, static _ => new SemaphoreSlim(1, 1));

        await gate.WaitAsync(cancellationToken);
        try
        {
            var state = _states.GetOrAdd(key, static _ => new PlayerProgressState(currentLevel: 1));

            if (!isPassed)
            {
                return new ProgressUpdateResult(
                    IsSuccess: false,
                    RoomId: roomId,
                    PlayerId: playerId,
                    PlayerName: playerName,
                    SolvedLevel: submittedLevel,
                    CurrentLevel: state.CurrentLevel,
                    NextLevel: state.CurrentLevel,
                    ErrorMessage: "Tests did not pass.");
            }

            // Защита от повторной отправки уже засчитанного уровня
            if (submittedLevel < state.CurrentLevel)
            {
                return new ProgressUpdateResult(
                    IsSuccess: true,
                    RoomId: roomId,
                    PlayerId: playerId,
                    PlayerName: playerName,
                    SolvedLevel: submittedLevel,
                    CurrentLevel: state.CurrentLevel,
                    NextLevel: state.CurrentLevel,
                    IsDuplicateSubmission: true);
            }

            var solvedLevel = state.CurrentLevel;
            state.CurrentLevel += 1;
            var nextLevel = state.CurrentLevel;

            var result = new ProgressUpdateResult(
                IsSuccess: true,
                RoomId: roomId,
                PlayerId: playerId,
                PlayerName: playerName,
                SolvedLevel: solvedLevel,
                CurrentLevel: state.CurrentLevel,
                NextLevel: nextLevel);

            // 1. Выдача NextLevel отправителю
            if (!string.IsNullOrWhiteSpace(senderConnectionId))
            {
                await _hubContext.Clients.Client(senderConnectionId)
                    .SendAsync("NextLevel", nextLevel, cancellationToken);
            }

            // 2. Рассылка PlayerSolvedLevel всем участникам комнаты
            var roomEvent = new PlayerSolvedLevelEvent(
                RoomId: roomId,
                PlayerId: playerId,
                PlayerName: playerName,
                SolvedLevel: solvedLevel,
                CurrentLevel: state.CurrentLevel,
                NextLevel: nextLevel);

            await _hubContext.Clients.Group(roomId)
                .SendAsync("PlayerSolvedLevel", roomEvent, cancellationToken);

            return result;
        }
        finally
        {
            gate.Release();
        }
    }

    private sealed class PlayerProgressState(int currentLevel)
    {
        public int CurrentLevel { get; set; } = currentLevel;
    }
}

// Заглушка хаба, если в проекте ещё нет своего класса RoomHub
public sealed class RoomHub : Hub;
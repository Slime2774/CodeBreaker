using CodeBreaker.Client.Lobby;
using CodeBreaker.Client.Room;
using CodeBreaker.Client.Views;
using CodeBreaker.Shared.Models;
using System.Windows;

namespace CodeBreaker.Client.Services;

public sealed class NavigationService : INavigationService
{
    private readonly GameHubClient _hubClient;

    public NavigationService(GameHubClient hubClient)
    {
        _hubClient = hubClient ?? throw new ArgumentNullException(nameof(hubClient));
    }

    public LobbyWindow ShowLobbyWindow(string playerName, Window? owner = null)
    {
        var effectiveName = PlayerProfileStore.Normalize(playerName);
        var lobby = new LobbyWindow(effectiveName)
        {
            WindowStartupLocation = owner is null
                ? WindowStartupLocation.CenterScreen
                : WindowStartupLocation.CenterOwner,
            Owner = owner
        };

        lobby.NicknameChanged += nick => PlayerProfileStore.SaveNickname(nick);
        lobby.RefreshRoomsRequested += () => _hubClient.GetOpenRoomsAsync();
        lobby.JoinRoomRequested += async roomId =>
        {
            var response = await _hubClient.JoinRoomAsync(roomId, lobby.PlayerName);
            _hubClient.RememberRoomState(response);
            var extractedRoomId = GameHubClient.ExtractRoomId(response);
            return string.IsNullOrWhiteSpace(extractedRoomId)
                ? "Сервер не вернул идентификатор комнаты."
                : null;
        };
        lobby.CreateRoomRequested += form => _hubClient.CreateRoomAsync(form, lobby.PlayerName);

        lobby.RoomEntered += args =>
        {
            ShowRoomWindow(
                initialRoomState: _hubClient.LastRoomState,
                roomId: args.RoomId,
                createdRoomForm: args.CreatedRoomForm,
                initialLevel: null);

            lobby.Close();
        };

        if (Application.Current is not null)
            Application.Current.MainWindow = lobby;

        lobby.Show();
        return lobby;
    }

    public void ShowRoomWindow(
        RoomStateDto? initialRoomState,
        string? roomId = null,
        LobbyCreateRoomForm? createdRoomForm = null,
        LevelDto? initialLevel = null)
    {
        var effectiveRoomId = !string.IsNullOrWhiteSpace(roomId)
            ? roomId
            : initialRoomState?.RoomId ?? string.Empty;

        var roomState = initialRoomState ?? new RoomStateDto(
            effectiveRoomId,
            createdRoomForm?.LevelCount ?? 1,
            Array.Empty<PlayerDto>());

        var roomWindow = new RoomWindow(_hubClient, this, roomState, initialLevel)
        {
            WindowStartupLocation = WindowStartupLocation.CenterScreen
        };

        if (!string.IsNullOrWhiteSpace(effectiveRoomId))
            roomWindow.Title = $"CodeBreaker — Комната {effectiveRoomId}";

        if (createdRoomForm is not null)
        {
            roomWindow.ApplyModeHeader(
                gameMode: createdRoomForm.GameMode,
                badgeText: $"{createdRoomForm.GameMode} · Уровней: {createdRoomForm.LevelCount}",
                isFrozen: createdRoomForm.EnableFreeze);
        }

        if (Application.Current is not null)
            Application.Current.MainWindow = roomWindow;

        roomWindow.Show();
    }
}
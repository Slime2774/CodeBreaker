using System.Windows;
using CodeBreaker.Client.Lobby;
using CodeBreaker.Shared.Models;

namespace CodeBreaker.Client.Services;

public interface INavigationService
{
    LobbyWindow ShowLobbyWindow(string playerName, Window? owner = null);
    void ShowRoomWindow(
        RoomStateDto? initialRoomState,
        string? roomId = null,
        LobbyCreateRoomForm? createdRoomForm = null,
        LevelDto? initialLevel = null);
}
using CodeBreaker.Shared.Models;

namespace CodeBreaker.Client.Services;

public interface INavigationService
{
    void ShowLoginWindow();
    void ShowRoomWindow(RoomStateDto initialRoomState, LevelDto? initialLevel = null);
}
using System.Windows;
using CodeBreaker.Client.Views;
using CodeBreaker.Shared.Models;

namespace CodeBreaker.Client.Services;

public sealed class NavigationService : INavigationService
{
    private readonly GameHubClient _hubClient;
    private Window? _currentWindow;

    public NavigationService(GameHubClient hubClient)
    {
        _hubClient = hubClient;
    }

    public void ShowLoginWindow()
    {
        var nextWindow = new LoginWindow(_hubClient, this);
        SwitchWindow(nextWindow);
    }

    public void ShowRoomWindow(RoomStateDto initialRoomState, LevelDto? initialLevel = null)
    {
        var nextWindow = new RoomWindow(_hubClient, this, initialRoomState, initialLevel);
        SwitchWindow(nextWindow);
    }

    private void SwitchWindow(Window nextWindow)
    {
        var previousWindow = _currentWindow;
        _currentWindow = nextWindow;

        Application.Current.MainWindow = nextWindow;
        nextWindow.Show();
        previousWindow?.Close();
    }
}
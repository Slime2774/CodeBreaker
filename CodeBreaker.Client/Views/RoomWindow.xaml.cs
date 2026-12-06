using System.Windows;
using CodeBreaker.Client.Services;
using CodeBreaker.Shared.Models;

namespace CodeBreaker.Client.Views;

public partial class RoomWindow : Window
{
    private readonly GameHubClient _hubClient;
    private readonly INavigationService _navigationService;

    public RoomWindow(
        GameHubClient hubClient,
        INavigationService navigationService,
        RoomStateDto initialState)
    {
        InitializeComponent();
        _hubClient = hubClient;
        _navigationService = navigationService;

        _hubClient.RoomStateUpdated += OnRoomStateUpdated;
        _hubClient.ConnectionStatusChanged += OnConnectionStatusChanged;

        ApplyRoomState(initialState);
    }

    private void OnRoomStateUpdated(RoomStateDto state)
    {
        ApplyRoomState(state);
    }

    private void OnConnectionStatusChanged(string status)
    {
        ConnectionStatusTextBlock.Text = $"Статус: {status}";
    }

    private void ApplyRoomState(RoomStateDto state)
    {
        RoomIdTextBlock.Text = state.RoomId;
        LevelsInfoTextBlock.Text = $"Всего уровней: {state.TotalLevels}";
        PlayersListBox.ItemsSource = state.Players;
    }

    private async void LeaveRoomButton_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            await _hubClient.LeaveRoomAsync();
        }
        catch
        {
            // Игнорируем ошибку сети при выходе, чтобы всегда можно было вернуться на экран входа
        }

        _navigationService.ShowLoginWindow();
    }

    protected override void OnClosed(EventArgs e)
    {
        _hubClient.RoomStateUpdated -= OnRoomStateUpdated;
        _hubClient.ConnectionStatusChanged -= OnConnectionStatusChanged;
        base.OnClosed(e);
    }
}
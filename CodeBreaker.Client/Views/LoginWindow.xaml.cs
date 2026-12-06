using System.Net.Http;
using System.Windows;
using CodeBreaker.Client.Services;
using Microsoft.AspNetCore.SignalR;

namespace CodeBreaker.Client.Views;

public partial class LoginWindow : Window
{
    private readonly GameHubClient _hubClient;
    private readonly INavigationService _navigationService;

    public LoginWindow(GameHubClient hubClient, INavigationService navigationService)
    {
        InitializeComponent();
        _hubClient = hubClient;
        _navigationService = navigationService;
    }

    private async void CreateRoomButton_Click(object sender, RoutedEventArgs e)
    {
        var playerName = PlayerNameTextBox.Text.Trim();
        if (string.IsNullOrWhiteSpace(playerName))
        {
            StatusTextBlock.Text = "Введите имя игрока.";
            return;
        }

        await ExecuteConnectionActionAsync(async () =>
        {
            var response = await _hubClient.CreateRoomAsync(playerName);
            if (!response.Success || response.RoomState is null)
            {
                StatusTextBlock.Text = response.ErrorMessage ?? "Не удалось создать комнату.";
                return;
            }

            _navigationService.ShowRoomWindow(response.RoomState);
        });
    }

    private async void JoinRoomButton_Click(object sender, RoutedEventArgs e)
    {
        var playerName = PlayerNameTextBox.Text.Trim();
        var roomId = RoomIdTextBox.Text.Trim().ToUpperInvariant();

        if (string.IsNullOrWhiteSpace(playerName))
        {
            StatusTextBlock.Text = "Введите имя игрока.";
            return;
        }

        if (string.IsNullOrWhiteSpace(roomId))
        {
            StatusTextBlock.Text = "Введите код комнаты.";
            return;
        }

        await ExecuteConnectionActionAsync(async () =>
        {
            var response = await _hubClient.JoinRoomAsync(roomId, playerName);
            if (!response.Success || response.RoomState is null)
            {
                StatusTextBlock.Text = response.ErrorMessage ?? "Не удалось войти в комнату.";
                return;
            }

            _navigationService.ShowRoomWindow(response.RoomState);
        });
    }

    private async Task ExecuteConnectionActionAsync(Func<Task> action)
    {
        SetControlsEnabled(false);
        StatusTextBlock.Text = "Подключение к серверу...";

        try
        {
            await action();
        }
        catch (HttpRequestException)
        {
            StatusTextBlock.Text = "Сервер недоступен. Убедитесь, что CodeBreaker.Server запущен.";
        }
        catch (HubException ex)
        {
            StatusTextBlock.Text = $"Ошибка хаба: {ex.Message}";
        }
        catch (Exception ex)
        {
            StatusTextBlock.Text = $"Ошибка: {ex.Message}";
        }
        finally
        {
            SetControlsEnabled(true);
        }
    }

    private void SetControlsEnabled(bool isEnabled)
    {
        CreateRoomButton.IsEnabled = isEnabled;
        JoinRoomButton.IsEnabled = isEnabled;
        PlayerNameTextBox.IsEnabled = isEnabled;
        RoomIdTextBox.IsEnabled = isEnabled;
    }
}
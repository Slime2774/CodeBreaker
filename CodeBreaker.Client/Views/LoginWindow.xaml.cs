using System.Net.Http;
using System.Windows;
using System.Windows.Input;
using CodeBreaker.Client.Services;
using Microsoft.AspNetCore.SignalR;

// === НЕ ТРОГАТЬ: пространство имён, класс и конструктор ===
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

        // Автофокус на поле имени при старте
        PlayerNameTextBox.Focus();
    }
    // =========================================================

    // --- МОЖНО МЕНЯТЬ: Обработчики нажатий клавиш (Enter) ---
    private void PlayerNameTextBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            // Переводим фокус на поле RoomId
            RoomIdTextBox.Focus();
            e.Handled = true;
        }
    }

    private void RoomIdTextBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            // Вход по Enter в поле RoomId
            JoinRoomButton_Click(sender, e);
            e.Handled = true;
        }
    }
    // -----------------------------------------------------------

    private async void CreateRoomButton_Click(object sender, RoutedEventArgs e)
    {
        // --- МОЖНО МЕНЯТЬ: своя валидация имени игрока и очистка старых ошибок ---
        var playerName = PlayerNameTextBox.Text.Trim();

        if (!ValidatePlayerName(playerName))
            return;

        ClearStatus();
        // ------------------------------------------------------------------------

        // === НЕ ТРОГАТЬ: вызов хаба и переход в окно комнаты ===
        await ExecuteConnectionActionAsync(async () =>
        {
            var response = await _hubClient.CreateRoomAsync(playerName);
            if (!response.Success || response.RoomState is null)
            {
                StatusTextBlock.Text = response.ErrorMessage ?? "Не удалось создать комнату.";
                return;
            }

            _navigationService.ShowRoomWindow(response.RoomState, response.CurrentLevel);
        });
        // =======================================================
    }

    private async void JoinRoomButton_Click(object sender, RoutedEventArgs e)
    {
        // --- МОЖНО МЕНЯТЬ: своя валидация ника и 6-значного RoomId ---
        var playerName = PlayerNameTextBox.Text.Trim();
        var roomId = RoomIdTextBox.Text.Trim().ToUpperInvariant();

        if (!ValidatePlayerName(playerName))
            return;

        if (!ValidateRoomId(roomId))
            return;

        ClearStatus();
        // -------------------------------------------------------------

        // === НЕ ТРОГАТЬ: вызов хаба и переход в окно комнаты ===
        await ExecuteConnectionActionAsync(async () =>
        {
            var response = await _hubClient.JoinRoomAsync(roomId, playerName);
            if (!response.Success || response.RoomState is null)
            {
                StatusTextBlock.Text = response.ErrorMessage ?? "Не удалось войти в комнату.";
                return;
            }

            _navigationService.ShowRoomWindow(response.RoomState, response.CurrentLevel);
        });
        // =======================================================
    }

    // === НЕ ТРОГАТЬ СТРУКТУРУ CATCH: защита от падения при выключенном сервере ===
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
    // ============================================================================

    // --- МОЖНО МЕНЯТЬ: вспомогательные методы валидации и сброса ошибок ---

    private bool ValidatePlayerName(string playerName)
    {
        if (string.IsNullOrWhiteSpace(playerName))
        {
            StatusTextBlock.Text = "Имя игрока не может быть пустым.";
            return false;
        }

        if (playerName.Length < 2 || playerName.Length > 20)
        {
            StatusTextBlock.Text = "Имя должно быть от 2 до 20 символов.";
            return false;
        }

        return true;
    }

    private bool ValidateRoomId(string roomId)
    {
        if (string.IsNullOrWhiteSpace(roomId))
        {
            StatusTextBlock.Text = "Код комнаты не может быть пустым.";
            return false;
        }

        if (roomId.Length != 6)
        {
            StatusTextBlock.Text = "Код комнаты должен состоять ровно из 6 символов.";
            return false;
        }

        if (!roomId.All(char.IsLetterOrDigit))
        {
            StatusTextBlock.Text = "Код комнаты должен содержать только буквы и цифры.";
            return false;
        }

        return true;
    }

    private void ClearStatus()
    {
        StatusTextBlock.Text = string.Empty;
    }

    // ВОТ ТОТ САМЫЙ МЕТОД, КОТОРОГО НЕ ХВАТАЛО
    private void SetControlsEnabled(bool isEnabled)
    {
        CreateRoomButton.IsEnabled = isEnabled;
        JoinRoomButton.IsEnabled = isEnabled;
        PlayerNameTextBox.IsEnabled = isEnabled;
        RoomIdTextBox.IsEnabled = isEnabled;
    }
    // ----------------------------------------------------------------------
}
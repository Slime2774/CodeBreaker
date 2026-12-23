using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;

namespace CodeBreaker.Client.Lobby;

public sealed record LobbyRoomEnteredEventArgs(
    string RoomId,
    LobbyCreateRoomForm? CreatedRoomForm);

public partial class LobbyWindow : Window
{
    public ObservableCollection<OpenRoomItem> OpenRooms { get; } = [];
    public string PlayerName { get; }
    public string? SelectedRoomId { get; private set; }
    public LobbyCreateRoomForm? CreatedRoomForm { get; private set; }

    public event Func<Task<IReadOnlyList<OpenRoomItem>>>? RefreshRoomsRequested;
    public event Func<string, Task<string?>>? JoinRoomRequested;
    public event Func<LobbyCreateRoomForm, Task<(bool Ok, string? RoomId, string? Error)>>? CreateRoomRequested;
    public event Action? OpenLeaderboardRequested;
    public event Action<LobbyRoomEnteredEventArgs>? RoomEntered;

    public LobbyWindow(string playerName)
    {
        InitializeComponent();

        PlayerName = string.IsNullOrWhiteSpace(playerName) ? "Игрок" : playerName.Trim();
        PlayerInfoText.Text = $"Игрок: {PlayerName}";

        GameModeCombo.ItemsSource = LobbyCreateRoomForm.GameModes;
        GameModeCombo.SelectedIndex = 0;

        DifficultyCombo.ItemsSource = LobbyCreateRoomForm.Difficulties;
        DifficultyCombo.SelectedIndex = 3; // Mix

        BracketModeCombo.ItemsSource = LobbyCreateRoomForm.BracketModes;
        BracketModeCombo.SelectedIndex = 0;

        OpenRoomsList.ItemsSource = OpenRooms;
        UpdateBattleRoyaleVisibility();

        Loaded += async (_, _) => await RefreshRoomsAsync();
    }

    public void SetRooms(IEnumerable<OpenRoomItem> rooms)
    {
        OpenRooms.Clear();
        foreach (var room in rooms)
            OpenRooms.Add(room);
    }

    private void GameModeCombo_SelectionChanged(object sender, SelectionChangedEventArgs e) =>
        UpdateBattleRoyaleVisibility();

    private void UpdateBattleRoyaleVisibility()
    {
        if (BracketPanel is null)
            return;

        var mode = GameModeCombo.SelectedItem as string ?? "Race";
        var isBr = string.Equals(mode, "BattleRoyale", StringComparison.OrdinalIgnoreCase);
        BracketPanel.Visibility = isBr ? Visibility.Visible : Visibility.Collapsed;

        DurationInput.IsEnabled = mode != "Sprint";
        LevelCountInput.IsEnabled = !isBr;
        DurationInput.Text = mode == "Blitz" ? "5" : "15";
        LevelCountInput.Text = isBr ? "4" : "5";
    }

    private void OpenRoomsList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (OpenRoomsList.SelectedItem is OpenRoomItem item)
            RoomIdInput.Text = item.RoomId;
    }

    private async void RefreshRoomsButton_Click(object sender, RoutedEventArgs e) =>
        await RefreshRoomsAsync();

    private async Task RefreshRoomsAsync()
    {
        StatusText.Text = string.Empty;
        if (RefreshRoomsRequested is null)
            return;

        SetBusy(true);
        try
        {
            var rooms = await RefreshRoomsRequested();
            SetRooms(rooms);
        }
        catch (Exception ex)
        {
            StatusText.Text = $"Не удалось обновить список комнат: {ex.Message}";
        }
        finally
        {
            SetBusy(false);
        }
    }

    private async void JoinSelectedButton_Click(object sender, RoutedEventArgs e)
    {
        if (OpenRoomsList.SelectedItem is not OpenRoomItem item)
        {
            StatusText.Text = "Выберите комнату из списка или введите 6-символьный RoomId.";
            return;
        }

        await JoinByIdAsync(item.RoomId);
    }

    private async void JoinByCodeButton_Click(object sender, RoutedEventArgs e)
    {
        var roomId = LobbyCreateRoomForm.NormalizeRoomId(RoomIdInput.Text);
        if (roomId is null)
        {
            StatusText.Text = "Введите корректный 6-символьный код комнаты (буквы и цифры).";
            return;
        }

        await JoinByIdAsync(roomId);
    }

    private async Task JoinByIdAsync(string roomId)
    {
        StatusText.Text = string.Empty;
        SetBusy(true);
        try
        {
            string? error = null;
            if (JoinRoomRequested is not null)
                error = await JoinRoomRequested(roomId);

            if (!string.IsNullOrWhiteSpace(error))
            {
                StatusText.Text = error;
                return;
            }

            SelectedRoomId = roomId;
            CompleteAndClose(roomId, createdRoomForm: null);
        }
        catch (Exception ex)
        {
            StatusText.Text = $"Ошибка входа в комнату: {ex.Message}";
        }
        finally
        {
            SetBusy(false);
        }
    }

    private async void CreateRoomButton_Click(object sender, RoutedEventArgs e)
    {
        StatusText.Text = string.Empty;

        if (!int.TryParse(LevelCountInput.Text.Trim(), out var levelCount))
        {
            StatusText.Text = "Укажите корректное число уровней.";
            return;
        }

        if (!int.TryParse(DurationInput.Text.Trim(), out var durationMinutes))
        {
            StatusText.Text = "Укажите корректный таймер в минутах.";
            return;
        }

        var form = new LobbyCreateRoomForm
        {
            GameMode = GameModeCombo.SelectedItem as string ?? "Race",
            Difficulty = DifficultyCombo.SelectedItem as string ?? "Mix",
            LevelCount = levelCount,
            DurationMinutes = durationMinutes,
            BracketMode = BracketModeCombo.SelectedItem as string ?? "AnyEven",
            AllowViewOpponentCode = AllowOpponentCodeCheck.IsChecked == true,
            EnableFreeze = EnableFreezeCheck.IsChecked == true
        };

        var validationError = form.Validate();
        if (validationError is not null)
        {
            StatusText.Text = validationError;
            return;
        }

        SetBusy(true);
        try
        {
            string? roomId = SelectedRoomId;

            if (CreateRoomRequested is not null)
            {
                var (ok, createdRoomId, error) = await CreateRoomRequested(form);
                if (!ok || string.IsNullOrWhiteSpace(createdRoomId))
                {
                    StatusText.Text = error ?? "Не удалось создать комнату.";
                    return;
                }

                roomId = createdRoomId;
                SelectedRoomId = createdRoomId;
            }

            CreatedRoomForm = form;
            CompleteAndClose(roomId ?? string.Empty, form);
        }
        catch (Exception ex)
        {
            StatusText.Text = $"Ошибка создания комнаты: {ex.Message}";
        }
        finally
        {
            SetBusy(false);
        }
    }

    private void CompleteAndClose(string roomId, LobbyCreateRoomForm? createdRoomForm)
    {
        RoomEntered?.Invoke(new LobbyRoomEnteredEventArgs(roomId, createdRoomForm));

        if (System.Windows.Interop.ComponentDispatcher.IsThreadModal)
            DialogResult = true;
    }

    private void LeaderboardButton_Click(object sender, RoutedEventArgs e) =>
        OpenLeaderboardRequested?.Invoke();

    private void SetBusy(bool isBusy)
    {
        RefreshRoomsButton.IsEnabled = !isBusy;
        JoinSelectedButton.IsEnabled = !isBusy;
        JoinByCodeButton.IsEnabled = !isBusy;
        CreateRoomButton.IsEnabled = !isBusy;
        LeaderboardButton.IsEnabled = !isBusy;
    }
}

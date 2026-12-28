using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;

namespace CodeBreaker.Client.Lobby;

public sealed record LobbyRoomEnteredEventArgs(
    string RoomId,
    LobbyCreateRoomForm? CreatedRoomForm);

public partial class LobbyWindow : Window
{
    private readonly System.Windows.Threading.DispatcherTimer countdown = new() { Interval = TimeSpan.FromSeconds(1) };
    public ObservableCollection<OpenRoomItem> OpenRooms { get; } = [];
    public string PlayerName { get; private set; }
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
        NicknameInput.Text = PlayerName;

        GameModeCombo.ItemsSource = LobbyCreateRoomForm.GameModes;
        GameModeCombo.SelectedIndex = 0;

        DifficultyCombo.ItemsSource = LobbyCreateRoomForm.Difficulties.Select(LobbyCreateRoomForm.Label);
        DifficultyCombo.SelectedIndex = 3; // Mix

        BracketModeCombo.ItemsSource = LobbyCreateRoomForm.BracketModes;
        BracketModeCombo.SelectedIndex = 0;

        OpenRoomsList.ItemsSource = OpenRooms;
        UpdateBattleRoyaleVisibility();

        countdown.Tick += (_, _) => UpdateReturnButton();
        Closed += (_, _) => countdown.Stop();
        Loaded += LobbyWindow_Loaded;
    }

    private async void LobbyWindow_Loaded(object sender, RoutedEventArgs e)
    {
        Loaded -= LobbyWindow_Loaded;
        await RefreshRoomsAsync();
    }

    public void SetRooms(IEnumerable<OpenRoomItem> rooms)
    {
        OpenRooms.Clear();
        foreach (var room in rooms)
            OpenRooms.Add(room);
        OpenRoomsList.SelectedItem = OpenRooms.FirstOrDefault(r => r.ReturnUntil.HasValue);
        UpdateReturnButton();
    }

    private void UpdateReturnButton()
    {
        var now = DateTimeOffset.UtcNow;
        foreach (var expired in OpenRooms.Where(r => r.ReturnUntil <= now).ToArray())
            OpenRooms.Remove(expired);
        countdown.IsEnabled = IsLoaded && OpenRooms.Any(r => r.ReturnUntil.HasValue);
        var selected = OpenRoomsList.SelectedItem as OpenRoomItem;
        var seat = selected?.ReturnUntil != null ? selected : OpenRooms.FirstOrDefault(r => r.ReturnUntil.HasValue);
        ReturnButton.Tag = seat;
        ReturnCard.Visibility = seat == null ? Visibility.Collapsed : Visibility.Visible;
        if (seat?.ReturnUntil is { } until)
        {
            ReturnTitle.Text = $"Матч {seat.RoomId}  ·  {seat.GameMode}";
            ReturnTime.Text = $"Место сохранено ещё на {Math.Ceiling((until - now).TotalSeconds)} с";
        }
    }

    public void ShowServerWarning(bool visible) =>
        ServerWarning.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;

    private async void ReturnButton_Click(object sender, RoutedEventArgs e)
    {
        if (ReturnButton.Tag is OpenRoomItem seat && seat.ReturnUntil > DateTimeOffset.UtcNow)
            await JoinByIdAsync(seat.RoomId);
    }

    private void GameModeCombo_SelectionChanged(object sender, SelectionChangedEventArgs e) =>
        UpdateBattleRoyaleVisibility();

    private void UpdateBattleRoyaleVisibility()
    {
        if (BracketPanel is null)
            return;

        var mode = GameModeCombo.SelectedItem as string ?? "Гонка";
        var isBr = string.Equals(mode, "Королевская битва", StringComparison.OrdinalIgnoreCase);
        BracketPanel.Visibility = isBr ? Visibility.Visible : Visibility.Collapsed;

        bool exam = mode == "Экзамен";
        AllowOpponentCodeCheck.Visibility = EnableFreezeCheck.Visibility = exam ? Visibility.Collapsed : Visibility.Visible;
        ExamHint.Visibility = exam ? Visibility.Visible : Visibility.Collapsed;
        TimePanel.Visibility = mode == "Спринт" ? Visibility.Collapsed : Visibility.Visible;
        CountPanel.Visibility = isBr ? Visibility.Collapsed : Visibility.Visible;
        TimeLabel.Text = mode switch
        {
            "Гонка" => "Минуты · 0 = без лимита",
            "Блиц" => "Минут на раунд",
            _ => "Минуты"
        };
        DurationInput.Text = mode == "Блиц" ? "5" : "15";
        LevelCountInput.Text = isBr ? "4" : "5";
    }

    private void OpenRoomsList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (OpenRoomsList.SelectedItem is OpenRoomItem item)
            RoomIdInput.Text = item.RoomId;
        UpdateReturnButton();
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
            StatusText.Text = "Выберите комнату или введите код из 6 символов.";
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
        if (!TryApplyNickname())
            return;
        var succeeded = false;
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
            succeeded = true;
            CompleteAndClose(roomId, createdRoomForm: null);
        }
        catch (Exception ex)
        {
            succeeded = false;
            StatusText.Text = $"Ошибка входа в комнату: {ex.Message}";
        }
        finally
        {
            if (!succeeded)
                SetBusy(false);
        }
    }


    private bool TryApplyNickname()
    {
        var raw = NicknameInput.Text.Trim();
        if (raw.Length < 2)
        {
            StatusText.Text = "Никнейм должен содержать минимум 2 символа.";
            return false;
        }

        PlayerName = raw.Length > 24 ? raw[..24] : raw;
        NicknameInput.Text = PlayerName;
        return true;
    }

    private void NicknameInput_LostFocus(object sender, RoutedEventArgs e)
    {
        var raw = NicknameInput.Text.Trim();
        if (raw.Length < 2) return;
        var name = raw.Length > 24 ? raw[..24] : raw;
        if (name == PlayerName) return;
        PlayerName = name;
        foreach (var seat in OpenRooms.Where(r => r.ReturnUntil.HasValue).ToArray())
            OpenRooms.Remove(seat);
        UpdateReturnButton();
    }
    private async void CreateRoomButton_Click(object sender, RoutedEventArgs e)
    {
        StatusText.Text = string.Empty;
        if (!TryApplyNickname())
            return;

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
            GameMode = GameModeCombo.SelectedItem as string ?? "Гонка",
            Difficulty = DifficultyCombo.SelectedIndex < 0 ? "Mix" : LobbyCreateRoomForm.Difficulties[DifficultyCombo.SelectedIndex],
            LevelCount = levelCount,
            DurationMinutes = durationMinutes,
            BracketMode = BracketModeCombo.SelectedItem as string ?? "Любое чётное число",
            AllowViewOpponentCode = AllowOpponentCodeCheck.IsChecked == true,
            EnableFreeze = EnableFreezeCheck.IsChecked == true
        };

        var validationError = form.Validate();
        if (validationError is not null)
        {
            StatusText.Text = validationError;
            return;
        }

        var succeeded = false;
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
            succeeded = true;
            CompleteAndClose(roomId ?? string.Empty, form);
        }
        catch (Exception ex)
        {
            succeeded = false;
            StatusText.Text = $"Ошибка создания комнаты: {ex.Message}";
        }
        finally
        {
            if (!succeeded)
                SetBusy(false);
        }
    }

    private void CompleteAndClose(string roomId, LobbyCreateRoomForm? createdRoomForm)
    {
        if (RoomEntered is not null)
        {
            RoomEntered.Invoke(new LobbyRoomEnteredEventArgs(roomId, createdRoomForm));
            return;
        }

        if (System.Windows.Interop.ComponentDispatcher.IsThreadModal && IsVisible)
            DialogResult = true;
    }

    private void LeaderboardButton_Click(object sender, RoutedEventArgs e) =>
        OpenLeaderboardRequested?.Invoke();

    private void SetBusy(bool isBusy)
    {
        ReturnButton.IsEnabled = !isBusy;
        NicknameInput.IsEnabled = !isBusy;
        RefreshRoomsButton.IsEnabled = !isBusy;
        JoinSelectedButton.IsEnabled = !isBusy;
        JoinByCodeButton.IsEnabled = !isBusy;
        CreateRoomButton.IsEnabled = !isBusy;
        LeaderboardButton.IsEnabled = !isBusy;
    }


}

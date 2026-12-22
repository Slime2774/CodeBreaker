using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;

namespace CodeBreaker.Client.Lobby;

public sealed class LobbyRoomEnteredEventArgs : EventArgs
{
    public string RoomId { get; init; } = string.Empty;
    public LobbyCreateRoomForm? CreatedRoomForm { get; init; }
}

public partial class LobbyWindow : Window
{
    private readonly ObservableCollection<OpenRoomItem> _openRooms = [];
    private readonly DispatcherTimer _refreshTimer;
    private bool _isBusy;
    private bool _isRoomTransitioning;

    public string PlayerName { get; private set; }
    public string? EnteredRoomId { get; private set; }
    public LobbyCreateRoomForm? CreatedRoomForm { get; private set; }

    public event Func<Task<IReadOnlyList<OpenRoomItem>>>? RefreshRoomsRequested;
    public event Func<string, Task<string?>>? JoinRoomRequested;
    public event Func<LobbyCreateRoomForm, Task<(bool Ok, string? RoomId, string? Error)>>? CreateRoomRequested;
    public event Action<LobbyRoomEnteredEventArgs>? RoomEntered;
    public event Action<string>? NicknameChanged;

    public LobbyWindow(string playerName)
    {
        InitializeComponent();

        PlayerName = string.IsNullOrWhiteSpace(playerName) ? "Player" : playerName.Trim();
        NicknameInput.Text = PlayerName;
        UpdatePlayerHeader();

        OpenRoomsList.ItemsSource = _openRooms;

        _refreshTimer = new DispatcherTimer
        {
            Interval = TimeSpan.FromSeconds(5)
        };
        _refreshTimer.Tick += async (_, _) =>
        {
            if (IsActive && !_isBusy && !_isRoomTransitioning)
                await RefreshRoomsAsync(silent: true);
        };

        Loaded += LobbyWindow_Loaded;
        Closed += LobbyWindow_Closed;
    }

    private async void LobbyWindow_Loaded(object sender, RoutedEventArgs e)
    {
        await RefreshRoomsAsync();
        _refreshTimer.Start();
    }

    private void LobbyWindow_Closed(object? sender, EventArgs e)
    {
        _refreshTimer.Stop();
    }

    private void UpdatePlayerHeader()
    {
        PlayerInfoText.Text = $"Игрок: {PlayerName}";
    }

    private bool ApplyNicknameFromInput(bool showMessageIfEmpty = false)
    {
        var raw = NicknameInput.Text.Trim();
        if (string.IsNullOrWhiteSpace(raw))
        {
            if (showMessageIfEmpty)
                StatusText.Text = "Ник не может быть пустым.";
            return false;
        }

        var normalized = raw.Length > 24 ? raw[..24] : raw;
        if (!string.Equals(PlayerName, normalized, StringComparison.Ordinal))
        {
            PlayerName = normalized;
            NicknameInput.Text = normalized;
            UpdatePlayerHeader();
            NicknameChanged?.Invoke(PlayerName);
        }

        return true;
    }

    private void SaveNicknameButton_Click(object sender, RoutedEventArgs e)
    {
        if (ApplyNicknameFromInput(showMessageIfEmpty: true))
            StatusText.Text = $"Ник сохранён: {PlayerName}";
    }

    private void NicknameInput_LostFocus(object sender, RoutedEventArgs e)
    {
        ApplyNicknameFromInput(showMessageIfEmpty: false);
    }

    private void NicknameInput_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
            SaveNicknameButton_Click(sender, e);
    }

    private async void RefreshRoomsButton_Click(object sender, RoutedEventArgs e)
    {
        await RefreshRoomsAsync();
    }

    public async Task RefreshRoomsAsync(bool silent = false)
    {
        if (_isBusy || RefreshRoomsRequested is null)
            return;

        if (!silent)
            SetBusy(true, "Загрузка открытых комнат...");

        try
        {
            var rooms = await RefreshRoomsRequested.Invoke();

            _openRooms.Clear();
            foreach (var room in rooms)
                _openRooms.Add(room);

            if (!silent)
            {
                StatusText.Text = _openRooms.Count == 0
                    ? "Открытых комнат пока нет."
                    : $"Найдено комнат: {_openRooms.Count}";
            }
        }
        catch (Exception ex)
        {
            if (!silent)
                StatusText.Text = $"Не удалось обновить список комнат: {ex.Message}";
        }
        finally
        {
            if (!silent)
                SetBusy(false);
        }
    }

    private void LeaderboardButton_Click(object sender, RoutedEventArgs e)
    {
        StatusText.Text = "Таблица лидеров пока недоступна.";
    }

    private void OpenRoomsList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (OpenRoomsList.SelectedItem is OpenRoomItem selected)
        {
            RoomIdInput.Text = selected.RoomId;
        }
    }

    private async void JoinSelectedButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string roomId } && !string.IsNullOrWhiteSpace(roomId))
        {
            await JoinByIdAsync(roomId);
            return;
        }

        if (OpenRoomsList.SelectedItem is OpenRoomItem selected)
            await JoinByIdAsync(selected.RoomId);
        else
            StatusText.Text = "Выберите комнату из списка.";
    }

    private async void JoinByCodeButton_Click(object sender, RoutedEventArgs e)
    {
        await JoinByIdAsync(RoomIdInput.Text);
    }

    private void GameModeCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        // Обработчик смены режима игры (при необходимости можно обновлять поля формы)
    }

    private async void JoinByIdButton_Click(object sender, RoutedEventArgs e)
    {
        await JoinByIdAsync(RoomIdInput.Text);
    }

    private async void JoinSelectedRoomButton_Click(object sender, RoutedEventArgs e)
    {
        await JoinByIdAsync(
            sender is Button { Tag: string roomId } && !string.IsNullOrWhiteSpace(roomId)
                ? roomId
                : (OpenRoomsList.SelectedItem as OpenRoomItem)?.RoomId);

        if (OpenRoomsList.SelectedItem is null &&
            !(sender is Button { Tag: string }))
        {
            StatusText.Text = "Выберите комнату из списка.";
        }
    }

    private async Task JoinByIdAsync(string? rawRoomId)
    {
        if (_isBusy)
            return;

        if (!ApplyNicknameFromInput(showMessageIfEmpty: true))
            return;

        var normalizedRoomId = LobbyCreateRoomForm.NormalizeRoomId(rawRoomId);
        if (string.IsNullOrWhiteSpace(normalizedRoomId))
        {
            StatusText.Text = "Введите корректный код комнаты.";
            return;
        }

        if (JoinRoomRequested is null)
        {
            StatusText.Text = "Обработчик входа в комнату не подключён.";
            return;
        }

        SetBusy(true, $"Подключение к комнате {normalizedRoomId}...");
        try
        {
            var error = await JoinRoomRequested.Invoke(normalizedRoomId);
            if (!string.IsNullOrWhiteSpace(error))
            {
                StatusText.Text = error;
                return;
            }

            CompleteRoomEntry(normalizedRoomId, createdRoomForm: null);
        }
        catch (Exception ex)
        {
            StatusText.Text = $"Ошибка входа в комнату: {ex.Message}";
        }
        finally
        {
            if (!_isRoomTransitioning)
                SetBusy(false);
        }
    }

    private async void CreateRoomButton_Click(object sender, RoutedEventArgs e)
    {
        if (_isBusy)
            return;

        if (!ApplyNicknameFromInput(showMessageIfEmpty: true))
            return;

        var form = BuildCreateRoomForm();
        var validationError = form.Validate();
        if (validationError is not null)
        {
            StatusText.Text = validationError;
            return;
        }

        if (CreateRoomRequested is null)
        {
            StatusText.Text = "Обработчик создания комнаты не подключён.";
            return;
        }

        SetBusy(true, "Создание комнаты...");
        try
        {
            var (ok, roomId, error) = await CreateRoomRequested.Invoke(form);
            if (!ok || string.IsNullOrWhiteSpace(roomId))
            {
                StatusText.Text = error ?? "Не удалось создать комнату.";
                return;
            }

            CompleteRoomEntry(roomId, createdRoomForm: form);
        }
        catch (Exception ex)
        {
            StatusText.Text = $"Ошибка создания комнаты: {ex.Message}";
        }
        finally
        {
            if (!_isRoomTransitioning)
                SetBusy(false);
        }
    }

    private LobbyCreateRoomForm BuildCreateRoomForm()
    {
        var gameModeCombo = FindName("GameModeComboBox") as ComboBox
                            ?? FindName("GameModeCombo") as ComboBox;
        var levelCountInput = FindName("LevelCountInput") as TextBox;
        var freezeCheckBox = FindName("EnableFreezeCheckBox") as CheckBox
                             ?? FindName("EnableFreezeCheck") as CheckBox;

        var gameMode = (gameModeCombo?.SelectedItem as ComboBoxItem)?.Content?.ToString()
                       ?? gameModeCombo?.Text
                       ?? "Classic";

        var levelCount = 5;
        if (levelCountInput is not null &&
            int.TryParse(levelCountInput.Text, out var parsed) &&
            parsed > 0)
        {
            levelCount = parsed;
        }

        return new LobbyCreateRoomForm
        {
            GameMode = gameMode,
            LevelCount = levelCount,
            EnableFreeze = freezeCheckBox?.IsChecked == true
        };
    }

    private void CompleteRoomEntry(string roomId, LobbyCreateRoomForm? createdRoomForm)
    {
        _isRoomTransitioning = true;
        _refreshTimer.Stop();

        EnteredRoomId = roomId;
        CreatedRoomForm = createdRoomForm;

        RoomEntered?.Invoke(new LobbyRoomEnteredEventArgs
        {
            RoomId = roomId,
            CreatedRoomForm = createdRoomForm
        });
    }

    private void SetBusy(bool busy, string? status = null)
    {
        _isBusy = busy;
        IsEnabled = !busy;

        if (status is not null)
            StatusText.Text = status;
    }
}
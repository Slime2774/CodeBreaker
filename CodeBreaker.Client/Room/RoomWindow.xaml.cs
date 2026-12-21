using System.Windows;
using System.Windows.Input;
using System.Windows.Media;

namespace CodeBreaker.Client.Room;

public partial class RoomWindow : Window
{
    private readonly RoomSamplesController _controller = new();
    private int _currentLevelId = -1;
    private bool _isBoardOpen;
    private bool _canCloseBoard = true;

    public event Func<string, Task<(string Status, string Message, IReadOnlyList<RoomTestCaseView> Items)>>? RunSamplesRequested;
    public event Func<string, Task<(string Status, string Message, IReadOnlyList<RoomTestCaseView> Items)>>? SubmitCodeRequested;
    public event Action? LeaveRoomRequested;

    public RoomWindow()
    {
        InitializeComponent();

        ResultsList.ItemsSource = _controller.Results;
        FeedList.ItemsSource = _controller.Feed;
        UpdateBoardVisibility();
    }

    public void BindLevel(
        int levelId,
        string title,
        string difficulty,
        string description,
        string methodSignature,
        string starterCode,
        int timeLimitMs,
        int memoryLimitMb,
        IReadOnlyList<RoomTestCaseView> sampleTests)
    {
        ProblemTitleText.Text = $"Уровень {levelId}: {title}";
        ProblemMetaText.Text = $"{difficulty} · Лимит: {timeLimitMs} мс / {memoryLimitMb} МБ";
        ProblemDescriptionText.Text = description;
        MethodSignatureText.Text = methodSignature;
        SampleTestsList.ItemsSource = sampleTests;

        // StarterCode подставляется только при переходе на новый уровень, черновик не затирается
        if (_currentLevelId != levelId)
        {
            _currentLevelId = levelId;
            CodeDraftEditor.Text = starterCode;
        }
    }

    public void SetModeHeader(string gameMode, string badgeText, bool isFrozen)
    {
        _controller.SetModeHeader(gameMode, badgeText, isFrozen);
        ModeBadgeText.Text = _controller.ModeBadgeText;
        ModeBadgeBorder.Background = (Brush)new BrushConverter().ConvertFromString(_controller.ModeAccentHex)!;
        FreezeBadge.Visibility = isFrozen ? Visibility.Visible : Visibility.Collapsed;
    }

    public void SetBattleRoyaleSpectatorMode(bool isSpectator)
    {
        _canCloseBoard = !isSpectator;
        if (isSpectator)
        {
            _isBoardOpen = true;
            UpdateBoardVisibility();
        }
    }

    public void SetSignalRStatus(string text, bool isConnected)
    {
        SignalRStatusText.Text = text;
        SignalRStatusText.Foreground = isConnected
            ? Brushes.MediumSeaGreen
            : Brushes.IndianRed;
    }

    private async void RunSamplesButton_Click(object sender, RoutedEventArgs e) =>
        await ExecuteRunSamplesAsync();

    private async void SubmitCodeButton_Click(object sender, RoutedEventArgs e) =>
        await ExecuteSubmitCodeAsync();

    private async Task ExecuteRunSamplesAsync()
    {
        var code = CodeDraftEditor.Text;
        if (string.IsNullOrWhiteSpace(code))
        {
            CheckStatusText.Text = "Код пуст.";
            return;
        }

        _controller.BeginCheck(isSampleRun: true);
        SyncCheckUi();

        try
        {
            if (RunSamplesRequested is not null)
            {
                (string status, string message, IReadOnlyList<RoomTestCaseView> items) =
                    await RunSamplesRequested(code);
                _controller.ApplySampleResults(status, message, items);
            }
            else
            {
                _controller.ApplySampleResults("Local", "Обработчик примеров не подключён.", []);
            }

            BottomTabs.SelectedIndex = 0;
        }
        catch (Exception ex)
        {
            _controller.FailCheck(ex.Message);
        }
        finally
        {
            SyncCheckUi();
        }
    }

    private async Task ExecuteSubmitCodeAsync()
    {
        var code = CodeDraftEditor.Text;
        if (string.IsNullOrWhiteSpace(code))
        {
            CheckStatusText.Text = "Код пуст.";
            return;
        }

        _controller.BeginCheck(isSampleRun: false);
        SyncCheckUi();

        try
        {
            if (SubmitCodeRequested is not null)
            {
                var (status, message, items) = await SubmitCodeRequested(code);
                _controller.ApplySubmitResults(status, message, items);
            }
            else
            {
                _controller.FailCheck("Обработчик отправки не подключён.");
            }

            BottomTabs.SelectedIndex = 0;
        }
        catch (Exception ex)
        {
            _controller.FailCheck(ex.Message);
        }
        finally
        {
            SyncCheckUi();
        }
    }

    private void SyncCheckUi()
    {
        var enabled = !_controller.IsChecking;
        RunSamplesButton.IsEnabled = enabled;
        SubmitCodeButton.IsEnabled = enabled;
        CheckStatusText.Text = _controller.LastStatusText;
    }

    private void BoardToggleButton_Click(object sender, RoutedEventArgs e) =>
        ToggleBoard();

    private void CloseBoardButton_Click(object sender, RoutedEventArgs e)
    {
        if (!_canCloseBoard)
            return;

        _isBoardOpen = false;
        UpdateBoardVisibility();
        CodeDraftEditor.Focus();
    }

    private void LeaveRoomButton_Click(object sender, RoutedEventArgs e) =>
        LeaveRoomRequested?.Invoke();

    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.IsRepeat)
            return;

        if ((Keyboard.Modifiers & ModifierKeys.Control) == ModifierKeys.Control && e.Key == Key.Enter)
        {
            e.Handled = true;
            _ = ExecuteSubmitCodeAsync();
            return;
        }

        if (e.Key == Key.OemTilde && Keyboard.Modifiers == ModifierKeys.None)
        {
            e.Handled = true;
            ToggleBoard();
            return;
        }

        if (e.Key == Key.Escape && _isBoardOpen && _canCloseBoard)
        {
            e.Handled = true;
            _isBoardOpen = false;
            UpdateBoardVisibility();
            CodeDraftEditor.Focus();
        }
    }

    private void ToggleBoard()
    {
        if (_isBoardOpen && !_canCloseBoard)
            return;

        _isBoardOpen = !_isBoardOpen;
        UpdateBoardVisibility();

        if (!_isBoardOpen)
            CodeDraftEditor.Focus();
    }

    private void UpdateBoardVisibility()
    {
        CodingWorkspace.Visibility = _isBoardOpen ? Visibility.Collapsed : Visibility.Visible;
        ModeBoardOverlay.Visibility = _isBoardOpen ? Visibility.Visible : Visibility.Collapsed;
    }
}
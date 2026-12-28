using System.Windows;
using System.Windows.Media;
using CodeBreaker.Client.Services;
using CodeBreaker.Shared.Models;

namespace CodeBreaker.Client.Views;

public partial class RoomWindow : Window
{
    private readonly GameHubClient hub;
    private readonly INavigationService navigation;
    private readonly string room;
    private RoomStateV4Dto? state;
    private PlayerDto? Me => state?.Players.FirstOrDefault(p => p.Name == hub.Name);
    private ResultsPodiumWindow? podium;
    private int levelId;
    private string code = "";
    private string initialCode = "", initialInput = "";
    private bool busy, closed, completed;
    private int revision;

    public RoomWindow(GameHubClient client, INavigationService navigation, RoomStateDto initial, LevelDto? level)
    {
        InitializeComponent();
        hub = client;
        this.navigation = navigation;
        room = initial.RoomId;
        RoomId.Content = room;
        Connection.Text = $"{hub.Name}   ·   Подключено";
        hub.Updated += Update;
        hub.Tick += TimerChanged;
        hub.PlayerSolvedLevel += Solved;
        hub.ConnectionStatusChanged += Status;
        CodeEditor.CodeChanged += value => code = value;
        CodeEditor.SecurityOrBridgeError += Status;
        CodeEditor.ToggleBoard += Toggle;
        CodeEditor.SubmitRequested += async () => await Check(false);
        CodeEditor.EditorReady += Buttons;
        if (level != null) Apply(level);
        Loaded += (_, _) =>
        {
            if (hub.Snapshot is { } snapshot) Update(snapshot);
        };
        Buttons();
    }

    private void Log(string message)
    {
        EventLogListBox.Items.Insert(0, $"{DateTime.Now:HH:mm:ss}   {message}");
        if (EventLogListBox.Items.Count > 250) EventLogListBox.Items.RemoveAt(250);
    }

    private void Status(string text)
    {
        Connection.Text = text;
        Log(text);
        Buttons();
    }

    private void Apply(LevelDto level)
    {
        if (levelId == level.LevelId) return;
        if (levelId != 0 && state?.Settings.Mode.CanSkip() == true)
        {
            if (code.ReplaceLineEndings() == initialCode.ReplaceLineEndings() && CustomInput.Text == initialInput)
                drafts.Remove(levelId);
            else
                drafts[levelId] = (code, CustomInput.Text);
        }
        levelId = level.LevelId;
        CustomInput.Text = level.SampleTests.FirstOrDefault()?.InputJson ?? "[]";
        CustomOutput.Clear();
        TaskTitle.Text = level.Title;
        Description.Text = level.Description;
        Signature.Text = level.MethodSignature;
        Examples.Text = string.Join("\n\n", level.SampleTests.Select(t => $"{t.InputJson}  →  {t.ExpectedOutputJson}"));
        initialInput = CustomInput.Text;
        initialCode = code = level.StarterCode;
        if (drafts.TryGetValue(levelId, out var draft))
        {
            code = draft.Code;
            CustomInput.Text = draft.Input;
        }
        CodeEditor.SetValue(code);
    }

    private async void Update(RoomStateV4Dto next)
    {
        if (next.RoomId != room || closed) return;
        var old = state;
        var version = ++revision;
        state = next;
        foreach (var name in next.Players.Select(p => p.Name).Except(old?.Players.Select(p => p.Name) ?? []))
            Log($"{name} в комнате");
        foreach (var name in (old?.Players.Select(p => p.Name) ?? []).Except(next.Players.Select(p => p.Name)))
            Log($"{name} вышел");
        if (old?.Players.FirstOrDefault()?.Name != next.Players.FirstOrDefault()?.Name && next.Timer.IsRunning)
            Log($"Лидер — {next.Players.FirstOrDefault()?.Name}");
        bool restart = old?.MatchNumber != next.MatchNumber;
        bool round = old?.Timer.RoundNumber != next.Timer.RoundNumber;
        if (restart || round)
        {
            completed = false;
            if (next.Timer.IsRunning) Log($"Матч {next.MatchNumber} · раунд {next.Timer.RoundNumber}");
        }
        if (restart && old != null)
        {
            drafts.Clear();
            levelId = 0;
            podium?.Close();
            ResultMessageText.Text = ResultStatusBadgeText.Text = ResultTestsCounterText.Text = "";
            TestResultsListBox.ItemsSource = null;
        }
        pinned = (next.Settings.Mode is GameMode.BattleRoyale or GameMode.Exam) && Me?.Spectating == true && !next.Finished;
        Board.Render(next);
        if (pinned || !next.Timer.IsRunning) ShowBoard(true);
        else if (restart || round || !BoardButton.IsEnabled) ShowBoard(false);
        TimerChanged(next.Timer);
        Buttons();
        if (next.Settings.Mode == GameMode.Exam && !next.Finished && (pinned || !next.Timer.IsRunning))
        {
            BoardButton.IsEnabled = false;
            return;
        }
        if (next.Finished)
        {
            if (podium == null && old?.Finished != true)
            {
                Log("Матч завершён");
                podium = new ResultsPodiumWindow(hub, next) { Owner = this };
                podium.Closed += (_, _) => podium = null;
                podium.Show();
            }
            return;
        }
        if (old?.Finished == true) Log("Начался реванш");
        if (next.Settings.Mode == GameMode.Blitz && round && !restart)
        {
            Connection.Text = $"Блиц · раунд {next.Timer.RoundNumber}";
            ResultMessageText.Text = ResultStatusBadgeText.Text = ResultTestsCounterText.Text = "";
            TestResultsListBox.ItemsSource = null;
            ShowBoard(true);
            _ = HideAfterRound(boardVersion);
        }
        var expected = next.LevelIds?.ElementAtOrDefault((Me?.CurrentLevel ?? 1) - 1);
        if ((!switching || restart) && ((expected != levelId && !pinned && !next.Timer.IsBoardFrozen) || levelId == 0 || round))
        {
            try
            {
                var current = await hub.CurrentAsync();
                if (version == revision && !closed && current != null) Apply(current);
            }
            catch (Exception ex) { Status(ex.Message); }
            Buttons();
        }
    }

    private async Task HideAfterRound(int version)
    {
        await Task.Delay(3000);
        if (!closed && version == boardVersion) ShowBoard(false);
    }

    private void Buttons()
    {
        if (closed) return;
        StartButton.Visibility = state?.Host == hub.Name && state.Timer.IsRunning == false ?
            Visibility.Visible : Visibility.Collapsed;
        LeaveButton.Content = state?.Timer.IsRunning == true
            ? $"В лобби · возврат {MatchReturn.Seconds} с" : "Выйти";
        StartButton.Content = state?.Settings.Mode == GameMode.Exam ? "Запустить экзамен" : state?.Finished == true ? "Реванш" : "Начать матч";
        var enabled = !busy && !completed && hub.IsConnected && levelId > 0 &&
            state?.Timer.IsRunning == true && Me is { Spectating: false, IsFinished: false };
        CustomInput.IsEnabled = CustomButton.IsEnabled = Submit.IsEnabled = Samples.IsEnabled = enabled;
        RefreshNavigation(enabled);
        CodeEditor.SetReadOnly(!enabled);
    }

    private async void Start(object sender, RoutedEventArgs e)
    {
        try { await hub.StartAsync(room); }
        catch (Exception ex) { Status(ex.Message); }
    }

    private async void RunCustom(object sender, RoutedEventArgs e)
    {
        if (busy || !CustomButton.IsEnabled) return;
        busy = true;
        Buttons();
        var match = state?.MatchNumber;
        int id = levelId;
        CustomOutput.Text = "Выполнение…";
        try
        {
            var result = await hub.CustomAsync(code, CustomInput.Text);
            if (closed || levelId != id || state?.MatchNumber != match) return;
            CustomOutput.Text = result.Success
                ? $"Вывод • {result.Outcomes.FirstOrDefault()?.ActualOutput}"
                : result.Message;
        }
        catch (Exception ex) { CustomOutput.Text = ex.Message; }
        finally { busy = false; Buttons(); }
    }

    private async void RunSamples(object sender, RoutedEventArgs e) => await Check(true);
    private async void Send(object sender, RoutedEventArgs e) => await Check(false);

    private async Task Check(bool samples)
    {
        if (!Submit.IsEnabled || busy) return;
        busy = true;
        Buttons();
        Connection.Text = samples ? "Проверяем примеры…" : "Проверяем решение…";
        var number = state?.MatchNumber;
        var submittedRound = state?.Timer.RoundNumber;
        try
        {
            var result = samples ? await hub.SamplesAsync(code) : await hub.SubmitCodeAsync(code);
            if (closed || state?.MatchNumber != number) return;
            // A teammate can finish the round before our submission response arrives.
            if (state?.Settings.Mode == GameMode.Blitz && state.Timer.RoundNumber != submittedRound) return;
            RenderSubmissionResult(result);
            Connection.Text = samples ? "Примеры · без штрафа" : result.Status;
            if (!samples && result.Success)
            {
                if (result.NextLevel != null) Apply(result.NextLevel);
                else completed = true;
            }
        }
        catch (Exception ex) { Status(ex.Message); }
        finally { busy = false; Buttons(); }
    }

    private void CopyId(object sender, RoutedEventArgs e)
    {
        try { Clipboard.SetText(room); Status("Код комнаты скопирован"); }
        catch (Exception ex) { Status(ex.Message); }
    }

    private void Leave(object sender, RoutedEventArgs e) => ReturnToLobby();

    internal async void ReturnToLobby()
    {
        IsEnabled = false;
        try { await hub.LeaveRoomAsync(); }
        catch (Exception ex) { Status(ex.Message); }
        navigation.ShowLobbyWindow(hub.Name);
        Close();
    }

    protected override void OnClosed(EventArgs e)
    {
        closed = true;
        hub.Updated -= Update;
        hub.Tick -= TimerChanged;
        hub.PlayerSolvedLevel -= Solved;
        hub.ConnectionStatusChanged -= Status;
        CodeEditor.Dispose();
        base.OnClosed(e);
    }

    private void RenderSubmissionResult(SubmissionResultDto result)
    {
        var (label, bgHex, borderHex) = GetStatusStyle(result.Status, result.Success);
        var bgBrush = CreateBrush(bgHex);
        var borderBrush = CreateBrush(borderHex);

        ResultStatusBadge.Background = bgBrush;
        ResultStatusBadgeText.Text = label;
        ResultSummaryBorder.BorderBrush = borderBrush;
        ResultMessageText.Text = string.IsNullOrWhiteSpace(result.Message)
            ? (result.Success ? "Решение принято!" : "Проверка завершилась с ошибкой.")
            : result.Message;

        if (result.Outcomes.Count > 0)
        {
            var passedCount = result.Outcomes.Count(o => o.Passed);
            ResultTestsCounterText.Text = $"{passedCount}/{result.Outcomes.Count} тестов";
        }
        else
        {
            ResultTestsCounterText.Text = string.Empty;
        }

        var items = result.Outcomes.Select(o =>
        {
            var accent = CreateBrush(o.Passed ? "#2EA043" : "#F85149");
            var statusIcon = o.Passed ? "✅ Пройден" : "❌ Провален";
            var header = $"Тест #{o.TestIndex + 1} — {statusIcon}";
            var badge = o.IsHidden ? "(скрытый тест)" : "(открытый тест)";
            var details = o.IsHidden
                ? "Входные и ожидаемые данные скрыты сервером."
                : $"Вход: {o.Input ?? "—"}   |   Ожидалось: {o.ExpectedOutput ?? "—"}   |   Получено: {o.ActualOutput ?? "—"}";

            return new TestResultItemView(header, badge, details, accent);
        }).ToList();

        TestResultsListBox.ItemsSource = items;

        // Автоматически переключаемся на вкладку с результатами
        BottomTabControl.SelectedItem = ResultsTabItem;
    }

    private static (string Label, string BadgeHex, string BorderHex) GetStatusStyle(string status, bool success)
    {
        if (success || status.Equals("Accepted", StringComparison.OrdinalIgnoreCase))
            return ("✔ Accepted", "#2EA043", "#2EA043");

        return status switch
        {
            "WrongAnswer" => ("✖ WrongAnswer", "#C93C37", "#F85149"),
            "CompilationError" => ("⚠ CompilationError", "#B56A00", "#D29922"),
            "TimeLimitExceeded" or "TimeLimit" => ("⏱ TimeLimit", "#9A6700", "#E3B341"),
            "MemoryLimitExceeded" => ("🧠 MemoryLimit", "#8957E5", "#A371F7"),
            "SecurityViolation" => ("🛡 SecurityViolation", "#B62324", "#FF7B72"),
            "RuntimeError" => ("💥 RuntimeError", "#C93C37", "#F85149"),
            "Cooldown" => ("⏳ Cooldown", "#3B6E8C", "#58A6FF"),
            _ => (string.IsNullOrWhiteSpace(status) ? "Error" : status, "#555555", "#6E7681")
        };
    }

    private static SolidColorBrush CreateBrush(string hex)
    {
        var brush = (SolidColorBrush)new BrushConverter().ConvertFromString(hex)!;
        brush.Freeze();
        return brush;
    }

    private sealed record TestResultItemView(
        string HeaderText,
        string BadgeText,
        string DetailsText,
        Brush AccentBrush);

}

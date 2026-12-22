using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;
using CodeBreaker.Client.Services;
using CodeBreaker.Shared.Models;

namespace CodeBreaker.Client.Views
{
    public partial class RoomWindow : Window
    {
        private readonly GameHubClient _hubClient;
        private readonly INavigationService _navigationService;

        private IReadOnlyList<PlayerDto> _currentPlayers = new List<PlayerDto>();
        private LevelDto? _currentLevel;
        private bool _isSubmitting;
        private string _roomId = string.Empty;
        private bool _isMatchRunning;
        private bool _gameCompleted;
        private bool _resultsShown;

        private string _currentCode = """
            public class Solution
            {
                public int Solve(int a, int b)
                {
                    // Напиши свой код здесь
                    return a + b;
                }
            }
            """;

        public RoomWindow(
            GameHubClient hubClient,
            INavigationService navigationService,
            RoomStateDto initialState,
            LevelDto? initialLevel = null)
        {
            InitializeComponent();

            _hubClient = hubClient;
            _navigationService = navigationService;

            _hubClient.RoomStateUpdated += OnRoomStateUpdated;
            _hubClient.RoomStateUpdated += OnRoomStateUpdated;
            _hubClient.RoomStateV4Updated += OnRoomStateV4Updated;
            _hubClient.TimerTick += OnTimerTick;
            _hubClient.PlayerSolvedLevel += OnPlayerSolvedLevel;
            _hubClient.ConnectionStatusChanged += OnConnectionStatusChanged;
            _hubClient.PlayerSolvedLevel += OnPlayerSolvedLevel;
            _hubClient.ConnectionStatusChanged += OnConnectionStatusChanged;

            CodeEditor.CodeChanged += OnCodeChanged;
            CodeEditor.SecurityOrBridgeError += OnEditorError;
            CodeEditor.SubmitRequested += OnEditorSubmitRequested;

            ApplyConnectionStatus(_hubClient.IsConnected ? "Подключено к серверу." : "Подключение...");

            LogEvent("System", "Окно комнаты инициализировано.");

            ApplyRoomState(initialState);

            var initialIsRunning =
                _hubClient.LastRoomStateV4 is { } stateV4 &&
                string.Equals(stateV4.RoomId, _roomId, StringComparison.OrdinalIgnoreCase) &&
                stateV4.Timer.IsRunning;

            SetMatchRunning(initialIsRunning, logEvent: false);

            if (initialLevel is not null)
            {
                ApplyLevel(initialLevel);
            }
            else
            {
                CodeEditor.SetValue(_currentCode, "csharp");
            }
        }

        // --- ОБРАБОТЧИКИ СОБЫТИЙ ---

        private void OnCodeChanged(string code)
        {
            _currentCode = code;
        }

        private void OnEditorError(string error)
        {
            Dispatcher.Invoke(() => LogEvent("Monaco", error));
        }

        private void OnEditorSubmitRequested()
        {
            Dispatcher.Invoke(async () => await SubmitCurrentCodeAsync());
        }

        private void OnRoomStateUpdated(RoomStateDto state)
        {
            Dispatcher.Invoke(() => ApplyRoomState(state));
        }

        private void OnRoomStateV4Updated(RoomStateV4Dto state)
        {
            Dispatcher.Invoke(() =>
            {
                if (!string.Equals(state.RoomId, _roomId, StringComparison.OrdinalIgnoreCase))
                    return;

                if (state.Timer.IsRunning && !_isMatchRunning)
                    SetMatchRunning(true);
            });
        }

        private void OnTimerTick(MatchTimerDto timer)
        {
            Dispatcher.Invoke(() =>
            {
                if (timer.IsRunning && !_isMatchRunning)
                    SetMatchRunning(true);
            });
        }

        private async void StartMatchButton_Click(object sender, RoutedEventArgs e)
        {
            if (_isMatchRunning || string.IsNullOrWhiteSpace(_roomId))
                return;

            StartMatchButton.IsEnabled = false;
            try
            {
                LogEvent("Game", "Запуск матча...");
                await _hubClient.StartMatchAsync(_roomId);
            }
            catch (Exception ex)
            {
                if (!_isMatchRunning)
                    StartMatchButton.IsEnabled = true;

                LogEvent("Error", $"Не удалось начать матч: {ex.Message}");
            }
        }

        private void SetMatchRunning(bool isRunning, bool logEvent = true)
        {
            var changed = _isMatchRunning != isRunning;
            _isMatchRunning = isRunning;

            StartMatchButton.Visibility = isRunning ? Visibility.Collapsed : Visibility.Visible;
            StartMatchButton.IsEnabled = !isRunning;

            UpdateSubmitAvailability();

            if (logEvent && changed && isRunning)
                LogEvent("Game", "Матч начался! Можно отправлять решения.");
        }


        private void OnPlayerSolvedLevel(string playerName, int levelId)
        {
            Dispatcher.Invoke(() =>
            {
                var totalLevels = _currentPlayers.Count == 0 && _currentLevel is not null
                    ? _currentLevel.LevelId
                    : FindTotalLevels();

                LogEvent("Game", $"🎉 Игрок '{playerName}' прошёл уровень {levelId}!");

                if (totalLevels > 0 && levelId >= totalLevels)
                {
                    LogEvent("Game", $"🏆 Игрок '{playerName}' победил в матче!");
                    ShowResultsOverlay(_currentPlayers, winnerName: playerName);
                }
            });
        }

        private void OnConnectionStatusChanged(string status)
        {
            Dispatcher.Invoke(() =>
            {
                ApplyConnectionStatus(status);
                LogEvent("Network", status);
            });
        }

        // --- ЛОГИКА ИНТЕРФЕЙСА ---

        private int FindTotalLevels()
        {
            if (LevelsInfoTextBlock.Text.StartsWith("Всего уровней:", StringComparison.Ordinal)
                && int.TryParse(LevelsInfoTextBlock.Text.Replace("Всего уровней:", "").Trim(), out var total))
            {
                return total;
            }

            return 0;
        }

        private void ApplyConnectionStatus(string status)
        {
            ConnectionStatusTextBlock.Text = $"Статус: {status}";

            if (status.Contains("Connected") || status.Contains("Подключено") || status.Contains("восстановлено"))
                ConnectionStatusTextBlock.Foreground = Brushes.LightGreen;
            else if (status.Contains("Disconnected") || status.Contains("Отключено") || status.Contains("закрыто"))
                ConnectionStatusTextBlock.Foreground = Brushes.Red;
            else
                ConnectionStatusTextBlock.Foreground = Brushes.Yellow;
        }

        private void ApplyRoomState(RoomStateDto state)
        {
            if (state == null) return;

            if (!string.IsNullOrWhiteSpace(state.RoomId))
                _roomId = state.RoomId;

            RoomIdTextBlock.Text = state.RoomId;
            LevelsInfoTextBlock.Text = $"Всего уровней: {state.TotalLevels}";

            PlayersListBox.ItemsSource = state.Players;

            DetectPlayerChanges(state.Players);

            _currentPlayers = state.Players;

            // Если все игроки в комнате завершили игру — показываем итоговый экран
            if (state.Players.Count > 0 && state.Players.All(p => p.IsFinished))
            {
                ShowResultsOverlay(state.Players);
            }
        }

        private void ApplyLevel(LevelDto level)
        {
            _currentLevel = level;

            TaskTitleText.Text = $"Уровень {level.LevelId}: {level.Title}";
            TaskDescriptionText.Text = level.Description;
            TaskSignatureText.Text = level.MethodSignature;

            if (level.SampleTests is { Count: > 0 })
            {
                var lines = level.SampleTests.Select((test, index) =>
                {
                    var (input, expected) = test;
                    return $"#{index + 1} Вход: {input}\n   Выход: {expected}";
                });
                TaskExamplesText.Text = string.Join("\n\n", lines);
            }
            else
            {
                TaskExamplesText.Text = "Примеры отсутствуют.";
            }

            if (!string.IsNullOrWhiteSpace(level.StarterCode))
            {
                _currentCode = level.StarterCode;
            }
            else if (!string.IsNullOrWhiteSpace(level.MethodSignature))
            {
                var signature = level.MethodSignature.Trim();
                if (!signature.StartsWith("public", StringComparison.OrdinalIgnoreCase))
                    signature = "public " + signature;

                _currentCode = $$"""
                    public class Solution
                    {
                        {{signature}}
                        {
                            // Напиши свой код здесь
                            throw new NotImplementedException();
                        }
                    }
                    """;
            }

            CodeEditor.SetValue(_currentCode, "csharp");
        }

        private void DetectPlayerChanges(IReadOnlyList<PlayerDto> newPlayers)
        {
            var joined = newPlayers.Select(p => p.Name)
                                   .Except(_currentPlayers.Select(p => p.Name));

            var left = _currentPlayers.Select(p => p.Name)
                                      .Except(newPlayers.Select(p => p.Name));

            foreach (var name in joined)
                LogEvent("Room", $"👋 Игрок '{name}' присоединился к комнате.");

            foreach (var name in left)
                LogEvent("Room", $"🚪 Игрок '{name}' покинул комнату.");
        }

        private void LogEvent(string category, string message)
        {
            string timestamp = DateTime.Now.ToString("HH:mm:ss");
            string logEntry = $"[{timestamp}] [{category}] {message}";

            EventLogListBox.Items.Add(logEntry);

            if (EventLogListBox.Items.Count > 0)
                EventLogListBox.ScrollIntoView(EventLogListBox.Items[EventLogListBox.Items.Count - 1]);
        }

        // --- ИТОГОВЫЙ ЭКРАН РЕЗУЛЬТАТОВ ---

        private void ShowResultsOverlay(IReadOnlyList<PlayerDto> players, string? winnerName = null)
        {
            if (_resultsShown || ResultsOverlay.Visibility == Visibility.Visible)
                return;

            if (players is null || players.Count == 0)
            {
                players = _currentPlayers;
            }

            if (players is null || players.Count == 0)
            {
                LogEvent("Game", "⚠️ Нет данных игроков для итогового экрана.");
                return;
            }

            _resultsShown = true;

            CodeEditor.Visibility = Visibility.Collapsed;

            var ordered = players
                .OrderByDescending(p => p.IsFinished)
                .ThenByDescending(p => p.CurrentLevel)
                .ThenBy(p => p.Attempts)
                .ToList();

            var resultItems = ordered
                .Select((p, index) => new
                {
                    Rank = index + 1,
                    p.Name,
                    p.CurrentLevel,
                    p.Attempts
                })
                .ToList();

            ResultsListBox.ItemsSource = resultItems;

            if (!string.IsNullOrWhiteSpace(winnerName))
            {
                ResultsSummaryText.Text = $"Победитель: {winnerName} 🏆";
            }
            else
            {
                var first = ordered.FirstOrDefault();
                ResultsSummaryText.Text = first is not null
                    ? $"Лучший результат: {first.Name} (уровень {first.CurrentLevel})"
                    : "Матч завершён.";
            }


            ResultsOverlay.Visibility = Visibility.Visible;

            LogEvent("Game", "📊 Показан итоговый экран результатов комнаты.");
        }

        // --- КНОПКИ ---

        private void CopyRoomId_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                Clipboard.SetText(RoomIdTextBlock.Text);
                LogEvent("UI", "ID комнаты скопирован в буфер обмена.");
            }
            catch (Exception ex)
            {
                LogEvent("Error", $"Не удалось скопировать: {ex.Message}");
            }
        }

        private async void SubmitCodeButton_Click(object sender, RoutedEventArgs e)
        {
            await SubmitCurrentCodeAsync();
        }

        private async Task SubmitCurrentCodeAsync()
        {
            if (!_isMatchRunning)
            {
                LogEvent("Submit", "⚠️ Матч ещё не начался. Нажмите «Начать матч».");
                return;
            }

            if (_isSubmitting || _gameCompleted || _resultsShown)
                return;

            var code = _currentCode;
            if (string.IsNullOrWhiteSpace(code))
            {
                LogEvent("Submit", "⚠️ Поле кода пустое. Напишите решение перед отправкой.");
                return;
            }

            _isSubmitting = true;
            SetSubmittingState(true);

            try
            {
                LogEvent("Submit", "⏳ Отправка решения на проверку...");
                var result = await _hubClient.SubmitCodeAsync(code);
                LogSubmissionResult(result);
            }
            catch (Exception ex)
            {
                LogEvent("Error", $"Ошибка отправки: {ex.Message}");
            }
            finally
            {
                _isSubmitting = false;
                SetSubmittingState(false);
            }
        }

        private void SetSubmittingState(bool isSubmitting)
        {
            _isSubmitting = isSubmitting;
            CodeEditor.SetReadOnly(isSubmitting);
            UpdateSubmitAvailability();
        }

        private void UpdateSubmitAvailability()
        {
            if (_gameCompleted || _resultsShown)
            {
                SubmitCodeButton.IsEnabled = false;
                SubmitStatusTextBlock.Text = "Матч завершён.";
                SubmitStatusTextBlock.Foreground = Brushes.LightGreen;
                return;
            }

            if (!_isMatchRunning)
            {
                SubmitCodeButton.IsEnabled = false;
                SubmitStatusTextBlock.Text = "Матч ещё не начался — нажмите «Начать матч».";
                SubmitStatusTextBlock.Foreground = Brushes.Orange;
                return;
            }

            SubmitCodeButton.IsEnabled = !_isSubmitting;
            SubmitStatusTextBlock.Text = _isSubmitting
                ? "Проверка решения... Пожалуйста, подождите."
                : "Готов к отправке (Ctrl+Enter)";
            SubmitStatusTextBlock.Foreground = _isSubmitting
                ? Brushes.Yellow
                : Brushes.Gray;
        }

        private void LogSubmissionResult(SubmissionResultDto result)
        {
            RenderSubmissionResult(result);

            if (result.Success)
            {
                LogEvent("Submit", $"✅ {result.Status}: {result.Message}");
                if (result.GameCompleted)
                {
                    LogEvent("Game", "🏆 Вы прошли все уровни!");
                    TaskTitleText.Text = "Все уровни пройдены!";
                    TaskDescriptionText.Text = "Поздравляем! Вы успешно решили все задачи.";
                    _gameCompleted = true;
                    UpdateSubmitAvailability();

                    if (_currentPlayers.Count > 0)
                    {
                        ShowResultsOverlay(_currentPlayers, winnerName: null);
                    }
                }
                else if (result.NextLevel is not null)
                {
                    ApplyLevel(result.NextLevel);
                    LogEvent("Game", $"➡️ Переход на уровень {result.NextLevel.LevelId}: {result.NextLevel.Title}");
                }
            }
            else
            {
                LogEvent("Submit", $"❌ {result.Status}: {result.Message}");
            }

            foreach (var outcome in result.Outcomes)
            {
                if (outcome.IsHidden)
                {
                    LogEvent("Test", $"Тест #{outcome.TestIndex + 1} (скрытый): {(outcome.Passed ? "✅ Пройден" : "❌ Провален")}");
                }
                else
                {
                    var status = outcome.Passed ? "✅" : "❌";
                    LogEvent("Test", $"{status} Тест #{outcome.TestIndex + 1}: вход={outcome.Input}, ожидалось={outcome.ExpectedOutput}, получено={outcome.ActualOutput}");
                }
            }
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

        private async void LeaveRoomButton_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                LogEvent("Room", "Выход из комнаты...");
                await _hubClient.LeaveRoomAsync();
            }
            catch (Exception ex)
            {
                LogEvent("Error", $"Ошибка при выходе: {ex.Message}");
            }

            var navigation = (Application.Current as App)?.Navigation;
            if (navigation is not null)
                navigation.ShowLobbyWindow(navigation.CurrentPlayerName);
            Close();
        }

        protected override void OnClosed(EventArgs e)
        {
            _hubClient.RoomStateUpdated -= OnRoomStateUpdated;
            _hubClient.PlayerSolvedLevel -= OnPlayerSolvedLevel;
            _hubClient.ConnectionStatusChanged -= OnConnectionStatusChanged;
            CodeEditor.CodeChanged -= OnCodeChanged;
            CodeEditor.SecurityOrBridgeError -= OnEditorError;
            CodeEditor.SubmitRequested -= OnEditorSubmitRequested;
            _hubClient.RoomStateUpdated -= OnRoomStateUpdated;
            _hubClient.RoomStateV4Updated -= OnRoomStateV4Updated;
            _hubClient.TimerTick -= OnTimerTick;
            _hubClient.PlayerSolvedLevel -= OnPlayerSolvedLevel;
            _hubClient.ConnectionStatusChanged -= OnConnectionStatusChanged;
            CodeEditor.Dispose();

            base.OnClosed(e);
        }
    }
}
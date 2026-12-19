using System;
using System.Collections.Generic; // Для List<string>
using System.Linq; // Для LINQ (Except)
using System.Threading.Tasks;
using System.Windows;
using CodeBreaker.Client.Services;
using CodeBreaker.Shared.Models;

namespace CodeBreaker.Client.Views
{
    public partial class RoomWindow : Window
    {
        private readonly GameHubClient _hubClient;
        private readonly INavigationService _navigationService;

        // Храним текущий список игроков, чтобы отслеживать кто вошел/вышел
        private IReadOnlyList<PlayerDto> _currentPlayers = new List<PlayerDto>();
        private readonly LevelDto? _initialLevel;
        private bool _isSubmitting;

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
            _initialLevel = initialLevel;

            // Подписка на события хаба
            _hubClient.RoomStateUpdated += OnRoomStateUpdated;
            _hubClient.ConnectionStatusChanged += OnConnectionStatusChanged;

            // Подписка на события Monaco Editor
            CodeEditor.CodeChanged += OnCodeChanged;
            CodeEditor.SecurityOrBridgeError += OnEditorError;
            CodeEditor.SubmitRequested += OnEditorSubmitRequested;
            CodeEditor.SetValue(_currentCode, "csharp");

            LogEvent("System", "Окно комнаты инициализировано.");

            // Применяем начальное состояние
            ApplyRoomState(initialState);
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

        private void OnConnectionStatusChanged(string status)
        {
            Dispatcher.Invoke(() =>
            {
                ConnectionStatusTextBlock.Text = $"Статус: {status}";
                LogEvent("Network", status);

                if (status.Contains("Connected") || status.Contains("Подключено"))
                    ConnectionStatusTextBlock.Foreground = System.Windows.Media.Brushes.LightGreen;
                else if (status.Contains("Disconnected") || status.Contains("Отключено"))
                    ConnectionStatusTextBlock.Foreground = System.Windows.Media.Brushes.Red;
                else
                    ConnectionStatusTextBlock.Foreground = System.Windows.Media.Brushes.Yellow;
            });
        }

        // --- ЛОГИКА ИНТЕРФЕЙСА ---

        private void ApplyRoomState(RoomStateDto state)
        {
            if (state == null) return;

            RoomIdTextBlock.Text = state.RoomId;
            LevelsInfoTextBlock.Text = $"Всего уровней: {state.TotalLevels}";

            PlayersListBox.ItemsSource = state.Players;

            DetectPlayerChanges(state.Players);

            _currentPlayers = state.Players;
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
            if (_isSubmitting)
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
            SubmitCodeButton.IsEnabled = !isSubmitting;
            CodeEditor.SetReadOnly(isSubmitting);
            SubmitStatusTextBlock.Text = isSubmitting
                ? "Проверка решения... Пожалуйста, подождите."
                : "Готов к отправке (Ctrl+Enter)";
            SubmitStatusTextBlock.Foreground = isSubmitting
                ? System.Windows.Media.Brushes.Yellow
                : System.Windows.Media.Brushes.Gray;
        }

        private void LogSubmissionResult(SubmissionResultDto result)
        {
            if (result.Success)
            {
                LogEvent("Submit", $"✅ {result.Status}: {result.Message}");
                if (result.GameCompleted)
                    LogEvent("Game", "🏆 Вы прошли все уровни!");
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

            _navigationService.ShowLoginWindow();
            this.Close();
        }

        protected override void OnClosed(EventArgs e)
        {
            _hubClient.RoomStateUpdated -= OnRoomStateUpdated;
            _hubClient.ConnectionStatusChanged -= OnConnectionStatusChanged;
            CodeEditor.CodeChanged -= OnCodeChanged;
            CodeEditor.SecurityOrBridgeError -= OnEditorError;
            CodeEditor.SubmitRequested -= OnEditorSubmitRequested;
            CodeEditor.Dispose();

            base.OnClosed(e);
        }
    }
}
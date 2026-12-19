using System;
using System.Collections.Generic; // Для List<string>
using System.Linq; // Для LINQ (Except)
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
            // Если в GameHubClient есть событие PlayerSolvedLevel, подпишись и на него:
            // _hubClient.PlayerSolvedLevel += OnPlayerSolvedLevel;

            // Подписка на события Monaco Editor
            CodeEditor.CodeChanged += OnCodeChanged;
            CodeEditor.SecurityOrBridgeError += OnEditorError;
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

        private void OnRoomStateUpdated(RoomStateDto state)
        {
            // Переключаемся в UI поток, так как событие может прийти из фона
            Dispatcher.Invoke(() => ApplyRoomState(state));
        }

        private void OnConnectionStatusChanged(string status)
        {
            Dispatcher.Invoke(() =>
            {
                ConnectionStatusTextBlock.Text = $"Статус: {status}";
                LogEvent("Network", status);

                // Меняем цвет статуса
                if (status.Contains("Connected") || status.Contains("Подключено"))
                    ConnectionStatusTextBlock.Foreground = System.Windows.Media.Brushes.LightGreen;
                else if (status.Contains("Disconnected") || status.Contains("Отключено"))
                    ConnectionStatusTextBlock.Foreground = System.Windows.Media.Brushes.Red;
                else
                    ConnectionStatusTextBlock.Foreground = System.Windows.Media.Brushes.Yellow;
            });
        }

        // Пример обработчика решения уровня (если он есть в твоем GameHubClient)
        /*
        private void OnPlayerSolvedLevel(string playerName, int levelId)
        {
            Dispatcher.Invoke(() => LogEvent("Game", $"🎉 Игрок {playerName} решил уровень {levelId}!"));
        }
        */

        // --- ЛОГИКА ИНТЕРФЕЙСА ---

        private void ApplyRoomState(RoomStateDto state)
        {
            if (state == null) return;

            // 1. Обновляем шапку
            RoomIdTextBlock.Text = state.RoomId;
            LevelsInfoTextBlock.Text = $"Всего уровней: {state.TotalLevels}";

            // 2. Обновляем список игроков
            PlayersListBox.ItemsSource = state.Players;

            // 3. Логика ленты событий (кто вошел / кто вышел)
            DetectPlayerChanges(state.Players);

            // Сохраняем текущее состояние для следующего сравнения
            _currentPlayers = state.Players;
        }

        private void DetectPlayerChanges(IReadOnlyList<PlayerDto> newPlayers)
        {
            // Находим тех, кто есть в новом списке, но не было в старом (Вошли)
            var joined = newPlayers.Select(p => p.Name)
                                   .Except(_currentPlayers.Select(p => p.Name));

            // Находим тех, кто был в старом, но нет в новом (Вышли)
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

            // Автопрокрутка вниз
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

        private void SubmitCodeButton_Click(object sender, RoutedEventArgs e)
        {
            // ЗАГЛУШКА НА НЕДЕЛЮ 1
            // Реальная отправка кода будет на Неделе 2 через _hubClient.SubmitCodeAsync(...)

            string code = _currentCode;
            if (string.IsNullOrWhiteSpace(code))
            {
                MessageBox.Show("Поле кода пустое!", "Ошибка", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            LogEvent("Submit", "⏳ Отправка решения на сервер... (Заглушка)");

            // Эмуляция задержки проверки
            System.Threading.Tasks.Task.Delay(1000).ContinueWith(_ =>
            {
                Dispatcher.Invoke(() =>
                {
                    LogEvent("Submit", "✅ Сервер принял код. Результат: Accepted (Фейк для демо).");
                    MessageBox.Show("Код отправлен! (Это заглушка, песочница подключится на 2-й неделе)",
                                    "Успех", MessageBoxButton.OK, MessageBoxImage.Information);
                });
            });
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

            // Возврат на экран входа
            _navigationService.ShowLoginWindow();
            this.Close(); // Закрываем текущее окно
        }

        protected override void OnClosed(EventArgs e)
        {
            // Отписка от событий и освобождение WebView2, чтобы избежать утечек памяти
            _hubClient.RoomStateUpdated -= OnRoomStateUpdated;
            _hubClient.ConnectionStatusChanged -= OnConnectionStatusChanged;
            CodeEditor.CodeChanged -= OnCodeChanged;
            CodeEditor.SecurityOrBridgeError -= OnEditorError;
            CodeEditor.Dispose();

            base.OnClosed(e);
        }
    }
}
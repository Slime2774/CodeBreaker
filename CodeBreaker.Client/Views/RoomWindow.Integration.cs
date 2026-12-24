using System.Windows;
using System.Windows.Input;
using System.Windows.Media.Animation;
using CodeBreaker.Shared.Models;

namespace CodeBreaker.Client.Views;

public partial class RoomWindow
{
    private bool pinned;
    private bool open;
    private int boardVersion;

    private void KeyPressed(object sender, KeyEventArgs e)
    {
        if (CustomInput.IsKeyboardFocusWithin || Keyboard.Modifiers != ModifierKeys.None) return;
        if (e.Key == Key.Escape && open)
        {
            e.Handled = true;
            if (!e.IsRepeat) ShowBoard(false);
        }
        else if (e.Key == Key.OemTilde || e.Key == Key.Tab && !CodeEditor.IsKeyboardFocusWithin)
        {
            e.Handled = true;
            if (!e.IsRepeat) Toggle();
        }
    }

    private void BoardClick(object sender, RoutedEventArgs e) => Toggle();
    private void Toggle() => ShowBoard(!open);

    private void ShowBoard(bool visible)
    {
        if (!visible && pinned) return;
        boardVersion++;
        open = visible;
        CodingWorkspace.Visibility = visible ? Visibility.Collapsed : Visibility.Visible;
        Board.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
        BoardButton.Content = visible ? "К задаче  ·  Esc" : "Ход матча  ·  Ё";
        BoardButton.IsEnabled = !pinned;
        if (visible) Board.Focus();
        else Dispatcher.InvokeAsync(CodeEditor.FocusEditor);
    }

    private void Solved(string name, int level)
    {
        Log($"{name} решил задачу {level}");
        if (name != hub.Name)
            BoardButton.BeginAnimation(OpacityProperty, new DoubleAnimation(1, .45, TimeSpan.FromSeconds(.4))
                { AutoReverse = true, RepeatBehavior = new RepeatBehavior(3), FillBehavior = FillBehavior.Stop });
    }

    private void TimerChanged(MatchTimerDto timer)
    {
        if (state == null) return;
        state = state with { Timer = timer };
        if (open && state.Players.Any(p => p.ReconnectUntil != null)) Board.Render(state);
        var me = Me;
        int rank = state.Players.ToList().FindIndex(p => p.Name == hub.Name) + 1;
        string time = $"{timer.RemainingSeconds / 60:00}:{timer.RemainingSeconds % 60:00}";
        if (state.Settings.Unlimited && state.Settings.Mode == GameMode.Race) time = "∞";
        var duel = state.Bracket?.LastOrDefault(d => d.Left == hub.Name || d.Right == hub.Name);
        var stage = duel?.Bronze == true ? "За 3-е место" :
            state.Bracket?.Count(d => !d.Bronze && d.Round == timer.RoundNumber) == 1
                ? "ФИНАЛ" : $"Раунд {timer.RoundNumber}";
        var mode = state.Settings.Mode;
        Badge.Text = !timer.IsRunning ? $"{(mode == GameMode.Exam ? "Экзамен" : mode.ToString())}   ·   {state.Players.Count} игроков   ·   {(state.Finished ? "Матч завершён" : "Ожидание старта")}" :
            mode switch
            {
                GameMode.Exam => $"Экзамен   ·   {time}   ·   " + (me?.Spectating == true ? "Преподаватель" : $"Решено {me?.Solved}/{state.TotalLevels}"),
                GameMode.Blitz => $"Блиц   ·   Раунд {timer.RoundNumber}/{state.TotalLevels}   ·   {time}   ·   {me?.Score} очков   #{rank} {(me?.Spectating == true ? "✓ Сдал" : "")}",
                GameMode.Sprint => $"Спринт   ·   {time}   ·   Решено {me?.Solved}   +{me?.PenaltySeconds / 60} мин   #{rank}",
                GameMode.BattleRoyale => $"{stage}   ·   {duel?.Left} / {duel?.Right ?? "проход"}   ·   {time} {(pinned ? "· Наблюдение" : "")}",
                _ => $"Гонка   ·   Ур. {me?.CurrentLevel}/{state.TotalLevels}   ·   #{rank} из {state.Players.Count}   ·   {time}   ·   Лидер {state.Players.FirstOrDefault()?.Solved}/{state.TotalLevels}"
            };
        ClockBar.Maximum = Math.Max(1, timer.TotalSeconds);
        ClockBar.Value = timer.RemainingSeconds;
        Badge.Foreground = ClockBar.Foreground = CreateBrush(mode switch
        {
            GameMode.Blitz => timer.RemainingSeconds <= 30 ? "#F87171" : "#A78BFA",
            GameMode.Sprint => "#FB923C",
            GameMode.BattleRoyale => "#F59E0B",
            _ => "#60A5FA"
        });
        Freeze.Visibility = timer.IsBoardFrozen ? Visibility.Visible : Visibility.Collapsed;
    }
}

using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using CodeBreaker.Shared.Models;

namespace CodeBreaker.Client.Views;

public partial class RoomWindow
{
    private readonly Dictionary<int, (string Code, string Input)> drafts = [];
    private bool switching;
    private int nextPosition;

    private void RefreshNavigation(bool enabled)
    {
        if (state?.LevelIds is not { Count: > 1 } ids || !state.Settings.Mode.CanSkip() ||
            !state.Timer.IsRunning || Me is not { Spectating: false, IsFinished: false } me || completed)
        {
            TaskNavigation.Visibility = Visibility.Collapsed;
            return;
        }

        TaskNavigation.Visibility = Visibility.Visible;
        TaskNavigation.IsEnabled = enabled;
        var solved = me.Results?.Where(t => t.Accepted).Select(t => t.LevelId).ToHashSet() ?? [];
        TaskNumbers.Children.Clear();
        int current = 0;
        for (int i = 0; i < ids.Count; i++)
        {
            int position = i + 1;
            bool selected = ids[i] == levelId, done = solved.Contains(ids[i]);
            if (selected) current = position;
            bool draft = !selected && !done && drafts.ContainsKey(ids[i]);
            var button = new Button
            {
                Content = done ? $"✓ {position}" : draft ? $"✎ {position}" : position.ToString(),
                Focusable = !selected && !done,
                IsHitTestVisible = !selected && !done,
                Foreground = done || draft ? Brushes.MidnightBlue : Brushes.White,
                Padding = new Thickness(9, 5, 9, 5),
                Margin = new Thickness(0, 0, 5, 4),
                Background = selected ? Brushes.RoyalBlue : done ? Brushes.Turquoise : draft ? Brushes.Gold : Brushes.DarkSlateGray,
                ToolTip = done ? "Уже решена" : selected ? "Текущая задача" :
                    drafts.ContainsKey(ids[i]) ? "Вернуться к черновику" : "Открыть задачу"
            };
            if (!selected && !done) button.Click += async (_, _) => await SwitchTask(position);
            TaskNumbers.Children.Add(button);
        }
        TaskNumber.Text = $"Задача {current} из {ids.Count}  ·  Решено {solved.Count}";
        nextPosition = Enumerable.Range(0, ids.Count - 1).Select(i => (current + i) % ids.Count + 1)
            .FirstOrDefault(n => !solved.Contains(ids[n - 1]));
        SkipButton.IsEnabled = current > 0 && nextPosition > 0;
    }

    private async void SkipTask(object sender, RoutedEventArgs e) => await SwitchTask(nextPosition);

    private async Task SwitchTask(int position)
    {
        if (busy || state == null || !Submit.IsEnabled || position <= 0) return;
        int match = state.MatchNumber;
        switching = busy = true;
        Buttons();
        try
        {
            var task = await hub.SelectTaskAsync(match, levelId, position);
            if (closed || state.MatchNumber != match || state.Finished) return;
            Apply(task);
            ResultMessageText.Text = ResultStatusBadgeText.Text = ResultTestsCounterText.Text = "";
            TestResultsListBox.ItemsSource = null;
            Connection.Text = $"Задача {position} · переход без штрафа";
        }
        catch (Exception ex) { Status(ex.Message); }
        finally { switching = busy = false; Buttons(); }
    }
}

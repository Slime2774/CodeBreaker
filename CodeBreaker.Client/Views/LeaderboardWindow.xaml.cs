using System.Windows;
using CodeBreaker.Shared.Models;
using CodeBreaker.Client.Services;

namespace CodeBreaker.Client.Views;

public partial class LeaderboardWindow : Window
{
    public LeaderboardWindow(GameHubClient hub, string name)
    {
        InitializeComponent();
        Heading.Text = $"История матчей · {name}";
        Loaded += async (_, _) =>
        {
            try
            {
                foreach (var p in await hub.LeadersAsync())
                    Leaders.Items.Add($"#{Leaders.Items.Count+1}   {p.Player}   ·   {p.Points} очков   ·   побед {p.Wins} из {p.Matches}   ·   задач {p.Solved}");
                foreach (var h in await hub.HistoryAsync(name))
                    History.Items.Add($"{DateTime.SpecifyKind(h.Date, DateTimeKind.Utc).ToLocalTime():g}   ·   {h.Room}   ·   {(Enum.TryParse<GameMode>(h.Mode, out var mode) ? mode.Russian() : h.Mode)}   ·   #{h.Place}   ·   {h.Score} очков   ·   задач {h.Solved}");
                var ids = await hub.SolvedAsync(name);
                Solved.Text = ids.Length == 0 ? "Пока нет решённых задач." : $"Решённые задачи   ·   {string.Join(", ", ids)}";
                if (Leaders.Items.Count == 0) Leaders.Items.Add("Завершите первый матч, чтобы попасть в рейтинг.");
                if (History.Items.Count == 0) History.Items.Add("Пока нет завершённых матчей.");
            }
            catch (Exception ex) { Solved.Text = ex.Message; }
        };
    }
}

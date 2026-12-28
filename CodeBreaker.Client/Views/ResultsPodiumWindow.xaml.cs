using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using CodeBreaker.Client.Services;
using CodeBreaker.Shared.Models;

namespace CodeBreaker.Client.Views;

public partial class ResultsPodiumWindow : Window
{
    private readonly GameHubClient hub;
    private readonly RoomStateV4Dto state;

    public ResultsPodiumWindow(GameHubClient client, RoomStateV4Dto snapshot)
    {
        InitializeComponent();
        hub = client;
        if (snapshot.Settings.Mode == GameMode.Exam)
        {
            snapshot = snapshot with { Players = snapshot.Players.Where(p => !p.Spectating).ToArray() };
            Title = "Результаты экзамена";
        }
        state = snapshot;
        Results.ItemsSource = state.Players.Select((p, index) =>
        {
            var t = p.ElapsedSeconds + p.PenaltySeconds;
            var penalty = p.PenaltySeconds > 0 ? $" (штраф {p.PenaltySeconds} с)" : "";
            return new
            {
                Player = $"{index + 1}.   {p.Name}",
                p.Score, p.Solved, p.Attempts,
                Time = $"{t/60:00}:{t%60:00}{penalty}"
            };
        }).ToArray();
        Level.ItemsSource = state.LevelIds?.Select((id, i) => new { Id = id, Label = $"Задача {i + 1}" }).ToArray();
        Level.DisplayMemberPath = "Label";
        Level.SelectedValuePath = "Id";
        Level.SelectedIndex = 0;
        Level.IsEnabled = ViewCode.IsEnabled = state.Settings.AllowViewOpponentCode;
        if (!ViewCode.IsEnabled) Message.Text = "Автор комнаты скрыл решения";
        Rematch.IsEnabled = state.Host == hub.Name;
        if (!Rematch.IsEnabled) Rematch.Content = "Ждём ведущего";
    }

    private async void Restart(object sender, RoutedEventArgs e)
    {
        try { await hub.StartAsync(state.RoomId); }
        catch (Exception ex) { Message.Text = ex.Message; }
    }

    private async void Solutions(object sender, RoutedEventArgs e)
    {
        if (Level.SelectedValue is not int id) return;
        int number = Level.SelectedIndex + 1;
        try
        {
            var solutions = await hub.SolutionsAsync(id);
            if (!IsVisible) return;
            if (solutions.Length == 0) { Message.Text = "Нет принятых решений других участников."; return; }
            new Window
            {
                Owner = this, Title = $"Решения · задача {number}", Width = 740, Height = 520,
                WindowStartupLocation = WindowStartupLocation.CenterOwner,
                Content = new TextBox
                {
                    IsReadOnly = true, FontFamily = new FontFamily("Consolas"),
                    VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                    HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
                    Text = string.Join("\n\n", solutions.Select(s => $"// {s.Player}\n{s.Code}"))
                }
            }.ShowDialog();
        }
        catch (Exception ex) { Message.Text = ex.Message; }
    }

    private void Back(object sender, RoutedEventArgs e)
    {
        var room = Owner as RoomWindow;
        Close();
        room?.ReturnToLobby();
    }
}

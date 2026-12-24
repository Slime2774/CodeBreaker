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
        foreach (int i in new[] { 1, 0, 2 }.Where(i => i < state.Players.Count))
        {
            var p = state.Players[i];
            Podium.Children.Add(new Border
            {
                Background = new SolidColorBrush(Color.FromRgb(30, 48, 77)),
                CornerRadius = new(8), Margin = new(5), Height = 130 - 20 * i,
                VerticalAlignment = VerticalAlignment.Bottom,
                Child = new TextBlock
                {
                    Text = $"#{i + 1}   {p.Name}\n{p.Score} очков", FontSize = 19,
                    HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
                    TextAlignment = TextAlignment.Center, TextWrapping = TextWrapping.Wrap,
                    Foreground = i switch { 0 => Brushes.Gold, 1 => Brushes.Silver, _ => Brushes.SandyBrown }
                }
            });
        }
        foreach (var p in state.Players)
        {
            var t = p.ElapsedSeconds + p.PenaltySeconds;
            Results.Items.Add($"#{Results.Items.Count + 1}   {p.Name}     ·     {t/60:00}:{t%60:00} (штраф {p.PenaltySeconds/60} мин)     ·     попыток {p.Attempts}     ·     решено {p.Solved}     ·     {p.Score} очков");
        }
        Level.ItemsSource = state.LevelIds;
        Level.SelectedIndex = 0;
        Level.IsEnabled = ViewCode.IsEnabled = state.Settings.AllowViewOpponentCode;
        if (!ViewCode.IsEnabled) Message.Text = "Автор комнаты скрыл решения";
        Rematch.IsEnabled = state.Host == hub.Name;
        if (!Rematch.IsEnabled) Rematch.Content = "Реванш запускает создатель";
    }

    private async void Restart(object sender, RoutedEventArgs e)
    {
        try { await hub.StartAsync(state.RoomId); }
        catch (Exception ex) { Message.Text = ex.Message; }
    }

    private async void Solutions(object sender, RoutedEventArgs e)
    {
        if (Level.SelectedItem is not int id) return;
        try
        {
            var solutions = await hub.SolutionsAsync(id);
            if (!IsVisible) return;
            if (solutions.Length == 0) { Message.Text = "Нет принятых решений других участников."; return; }
            new Window
            {
                Owner = this, Title = $"Решения · задача {id}", Width = 740, Height = 520,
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

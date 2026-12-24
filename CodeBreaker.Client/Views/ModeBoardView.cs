using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using CodeBreaker.Shared.Models;

namespace CodeBreaker.Client.Views;

public sealed class ModeBoardView : ScrollViewer
{
    private readonly StackPanel rows = new();

    public ModeBoardView()
    {
        HorizontalScrollBarVisibility = ScrollBarVisibility.Auto;
        VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
        Content = rows;
        Padding = new Thickness(12);
    }

    private static TextBlock Cell(string text, double width, Brush? accent = null, string? hint = null) =>
        new() { Text = text, Width = width, Foreground = accent ?? Brushes.White,
            Margin = new Thickness(6), FontSize = 15, ToolTip = hint ?? text, TextTrimming = TextTrimming.CharacterEllipsis };

    public void Render(RoomStateV4Dto state)
    {
        rows.Children.Clear();
        var mode = state.Settings.Mode;
        var ids = state.LevelIds ?? [];
        rows.Children.Add(Cell(mode switch
        {
            GameMode.Exam => "Экзамен   /   Решения и попытки",
            GameMode.Race => "Гонка   /   Путь до финиша",
            GameMode.Blitz => "Блиц   /   Очки за раунд",
            GameMode.Sprint => "Спринт   /   Решения и попытки",
            _ => "Королевская битва   /   Сетка"
        }, 480, Brushes.LightSkyBlue));
        if (state.Bracket is { Count: > 0 } duels)
        {
            var grid = new StackPanel { Orientation = Orientation.Horizontal };
            rows.Children.Add(grid);
            foreach (var round in duels.GroupBy(d => d.Round))
            {
                var column = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
                grid.Children.Add(column);
                column.Children.Add(Cell(round.Count(d => !d.Bronze) == 1 ? "ФИНАЛ" : $"Раунд {round.Key}", 215, Brushes.Gold));
                foreach (var d in round)
                {
                    if (d.Bronze) column.Children.Add(Cell("За третье место", 215, Brushes.Orange));
                    var pair = new StackPanel();
                    foreach (var name in new[] { d.Left, d.Right })
                        pair.Children.Add(Cell(name ?? "Свободный проход", 205,
                            name != null && name == d.Winner ? Brushes.LightGreen : Brushes.White));
                    column.Children.Add(new Border { Background = Brushes.DarkSlateGray, CornerRadius = new(6),
                        Child = pair, Margin = new Thickness(4) });
                }
            }
        }
        var header = new StackPanel { Orientation = Orientation.Horizontal };
        rows.Children.Add(header);
        header.Children.Add(Cell("Участники", 205));
        header.Children.Add(Cell("Очки   /   Штраф", 158));
        if (mode != GameMode.BattleRoyale)
            for (int i = 0; i < ids.Count; i++)
                header.Children.Add(Cell(mode == GameMode.Sprint ? ((char)('A' + i)).ToString() : $"{i+1}", 42, Brushes.LightSteelBlue));
        int rank = 0;
        foreach (var player in state.Players)
        {
            if (mode == GameMode.Exam && player.Spectating) continue;
            var row = new StackPanel { Orientation = Orientation.Horizontal };
            rows.Children.Add(row);
            row.Children.Add(Cell($"#{++rank}   {player.Name}", 205));
            row.Children.Add(Cell($"{player.Score}   /   +{player.PenaltySeconds / 60} мин", 158));
            if (player.ReconnectUntil is { } deadline)
                row.Children.Add(Cell($"Возврат · {Math.Max(0, Math.Ceiling((deadline - DateTimeOffset.UtcNow).TotalSeconds))} с", 180, Brushes.Orange));
            if (mode == GameMode.BattleRoyale) continue;
            foreach (var id in ids)
            {
                var result = player.Results?.FirstOrDefault(t => t.LevelId == id);
                string mark = mode switch
                {
                    GameMode.Race => result?.Accepted == true ? "●" : id == ids[player.CurrentLevel - 1] ? "◉" : "○",
                    GameMode.Blitz => result?.Points.ToString() ?? "·",
                    _ => result == null ? "·" : result.Accepted ? $"+{result.Attempts - 1}" : $"-{result.Attempts}"
                };
                row.Children.Add(Cell(mark, 42, result?.Accepted == true ? Brushes.LightGreen :
                    result != null ? Brushes.Salmon : Brushes.LightSteelBlue, $"Задача {id} · попыток {result?.Attempts ?? 0}"));
            }
        }
    }
}

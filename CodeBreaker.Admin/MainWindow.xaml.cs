using System.Collections.ObjectModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using CodeBreaker.Server.Models;
using Microsoft.Win32;

namespace CodeBreaker.Admin;

public sealed class TestRow
{
    public string Input { get; set; } = "";
    public string Output { get; set; } = "";
    public bool Hidden { get; set; }
}

public partial class MainWindow : Window
{
    private readonly LevelBank bank;
    private LevelConfig? current;
    private ObservableCollection<TestRow> rows = [];

    [STAThread]
    public static void Main(string[] args)
    {
        var path = args.FirstOrDefault() ?? Path.GetFullPath("CodeBreaker.Server/levels.json");
        if (!File.Exists(path))
        {
            var picker = new OpenFileDialog { Filter = "Банк задач|levels.json|Файл JSON|*.json" };
            if (picker.ShowDialog() != true) return;
            path = picker.FileName;
        }
        try { new Application().Run(new MainWindow(path)); }
        catch (Exception ex) { MessageBox.Show(ex.Message, "Банк задач"); }
    }

    public MainWindow(string path)
    {
        bank = new LevelBank(path);
        InitializeComponent();
        Location.Text = path;
        Difficulty.ItemsSource = new[] { "Easy", "Medium", "Hard" };
        List.ItemsSource = bank.Levels;
        List.SelectedIndex = 0;
        Notice.Text = "После изменения банка проверьте эталоны и перезапустите сервер.";
    }

    private void Selected(object sender, SelectionChangedEventArgs e)
    {
        if (List.SelectedItem is LevelConfig level) LoadTask(level);
    }

    private void NewTask(object sender, RoutedEventArgs e)
    {
        List.SelectedIndex = -1;
        LoadTask(null);
        TaskTitle.Focus();
    }

    private void LoadTask(LevelConfig? level)
    {
        current = level;
        DeleteButton.IsEnabled = level != null;
        TaskTitle.Text = level?.Title ?? "";
        Description.Text = level?.Description ?? "";
        Difficulty.SelectedItem = level?.Difficulty ?? "Easy";
        Category.Text = level?.Category ?? "Общие";
        Signature.Text = level?.MethodSignature ?? "public int Solve(int a, int b)";
        Starter.Text = level?.StarterCode ?? "";
        Answer.Text = level?.TargetAlgorithm ?? "";
        TimeLimit.Text = (level?.TimeLimitMs ?? 3000).ToString();
        Memory.Text = (level?.MemoryLimitMb ?? 128).ToString();
        rows = [];
        if (level == null)
        {
            for (int i = 0; i < 5; i++) rows.Add(new TestRow { Hidden = i >= 2 });
        }
        else
        {
            foreach (var test in level.SampleTests.Concat(level.HiddenTests))
                rows.Add(new TestRow { Input = test.InputJson, Output = test.ExpectedOutputJson,
                    Hidden = level.HiddenTests.Contains(test) });
        }
        Tests.ItemsSource = rows;
        Notice.Text = "Пример ввода для суммы двух чисел — [2,3], ответ — 5.";
    }

    private void SaveTask(object sender, RoutedEventArgs e)
    {
        Tests.CommitEdit(DataGridEditingUnit.Cell, true);
        Tests.CommitEdit(DataGridEditingUnit.Row, true);
        List<LevelTestCase> Cases(bool hidden) => rows.Where(x => x.Hidden == hidden)
            .Select(x => new LevelTestCase { InputJson = x.Input.Trim(), ExpectedOutputJson = x.Output.Trim() }).ToList();
        int.TryParse(TimeLimit.Text, out int ms);
        int.TryParse(Memory.Text, out int mb);
        var signature = Signature.Text.Trim();
        try
        {
            var level = new LevelConfig
            {
                LevelId = current?.LevelId ?? checked(bank.Levels.Max(x => x.LevelId) + 1),
                Title = TaskTitle.Text.Trim(), Description = Description.Text.Trim(),
                Difficulty = Difficulty.SelectedItem as string ?? "", Category = Category.Text.Trim(),
                Tags = current?.Tags ?? [Category.Text.Trim()],
                TimeLimitMs = ms, MemoryLimitMb = mb, MethodSignature = signature,
                TargetAlgorithm = Answer.Text.Trim(), SampleTests = Cases(false), HiddenTests = Cases(true),
                StarterCode = string.IsNullOrWhiteSpace(Starter.Text)
                    ? $"public class Solution\n{{\n    {signature}\n    {{\n        return default;\n    }}\n}}"
                    : Starter.Text.Trim()
            };
            bank.Save(level);
            List.ItemsSource = bank.Levels;
            List.SelectedItem = level;
            List.ScrollIntoView(level);
            Notice.Text = "Задача сохранена. Проверьте эталон через LevelValidator и перезапустите сервер.";
        }
        catch (Exception ex) { Notice.Text = ex.Message; }
    }

    private void DeleteTask(object sender, RoutedEventArgs e)
    {
        if (current == null || MessageBox.Show(this, $"Удалить задачу «{current.Title}»?", "Банк задач",
            MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes) return;
        try
        {
            bank.Delete(current.LevelId);
            List.ItemsSource = bank.Levels;
            List.SelectedIndex = 0;
            Notice.Text = "Задача удалена. Предыдущая версия сохранена в файле .bak.";
        }
        catch (Exception ex) { Notice.Text = ex.Message; }
    }
}

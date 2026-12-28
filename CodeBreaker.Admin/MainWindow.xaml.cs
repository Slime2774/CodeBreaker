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
    private readonly LevelBank? bank;
    private readonly Func<Guid, int, LevelConfig?, Task<BankSnapshot>>? change;
    private BankSnapshot snapshot;
    private bool saving;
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

    public MainWindow(string path) : this(new LevelBank(path), path) { }

    private MainWindow(LevelBank local, string path)
        : this(new BankSnapshot(Guid.Empty, local.Levels), path, null) => bank = local;

    public MainWindow(BankSnapshot initial, string location,
        Func<Guid, int, LevelConfig?, Task<BankSnapshot>>? save)
    {
        snapshot = initial;
        change = save;
        InitializeComponent();
        Location.Text = location;
        Closing += ConfirmClose;
        Difficulty.ItemsSource = new Dictionary<string, string>
        {
            ["Easy"] = "Лёгкая", ["Medium"] = "Средняя", ["Hard"] = "Высокая"
        };
        Difficulty.DisplayMemberPath = "Value";
        Difficulty.SelectedValuePath = "Key";
        List.ItemsSource = snapshot.Levels;
        List.SelectedIndex = 0;
        Notice.Text = change == null ? "Сервер автоматически проверит изменения для новых комнат." : "После сохранения создайте новую комнату.";
    }

    private string original = "";
    private bool selecting;
    private bool allowClose;

    private string EditorState() => System.Text.Json.JsonSerializer.Serialize(new
    {
        Title = TaskTitle.Text, Description = Description.Text, Difficulty.SelectedValue,
        Category = Category.Text, Signature = Signature.Text, Starter = Starter.Text,
        Answer = Answer.Text, TimeLimit = TimeLimit.Text, Memory = Memory.Text, rows
    });

    private MessageBoxResult AskToSave()
    {
        if (!Tests.CommitEdit(DataGridEditingUnit.Cell, true) ||
            !Tests.CommitEdit(DataGridEditingUnit.Row, true)) return MessageBoxResult.Cancel;
        if (original == "" || original == EditorState()) return MessageBoxResult.No;
        return MessageBox.Show(this, "Сохранить изменения в задаче? Нажмите «Нет», чтобы их отбросить.",
            "Банк задач", MessageBoxButton.YesNoCancel, MessageBoxImage.Question, MessageBoxResult.Cancel);
    }

    private async void ConfirmClose(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        if (allowClose) return;
        e.Cancel = true;
        if (saving) return;
        var answer = AskToSave();
        if (answer == MessageBoxResult.No) e.Cancel = false;
        if (answer != MessageBoxResult.Yes || !await SaveAsync()) return;
        allowClose = true;
        await Dispatcher.InvokeAsync(Close);
    }

    private void FilterTasks(object sender, TextChangedEventArgs e)
    {
        if (List == null || selecting) return;
        var query = Search.Text.Trim();
        selecting = true;
        try
        {
            List.ItemsSource = snapshot.Levels.Where(l =>
                l.Title.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                l.LevelId.ToString().Contains(query) ||
                l.StarterCode.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                l.MethodSignature.Contains(query, StringComparison.OrdinalIgnoreCase)).ToArray();
            List.SelectedItem = current;
        }
        finally { selecting = false; }
    }

    private void ShowTask(LevelConfig? level, bool reset = false)
    {
        selecting = true;
        try
        {
            if (reset)
            {
                Search.Clear();
                List.ItemsSource = snapshot.Levels;
            }
            List.SelectedItem = level;
            if (level != null) List.ScrollIntoView(level);
            LoadTask(level);
            original = EditorState();
        }
        finally { selecting = false; }
    }

    private async void Selected(object sender, SelectionChangedEventArgs e)
    {
        if (selecting || saving || List.SelectedItem is not LevelConfig target) return;
        var answer = AskToSave();
        if (answer == MessageBoxResult.Cancel || (answer == MessageBoxResult.Yes && !await SaveAsync()))
        {
            selecting = true;
            List.SelectedItem = current != null && List.Items.Contains(current) ? current : null;
            selecting = false;
            return;
        }
        ShowTask(snapshot.Levels.Single(l => l.LevelId == target.LevelId));
    }

    private async void NewTask(object sender, RoutedEventArgs e)
    {
        var answer = AskToSave();
        if (answer == MessageBoxResult.Cancel || (answer == MessageBoxResult.Yes && !await SaveAsync())) return;
        ShowTask(null, true);
        TaskTitle.Focus();
    }

    private void LoadTask(LevelConfig? level)
    {
        current = level;
        DeleteButton.IsEnabled = level != null;
        TaskTitle.Text = level?.Title ?? "";
        Description.Text = level?.Description ?? "";
        Difficulty.SelectedValue = level?.Difficulty ?? "Easy";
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

    private async Task CommitAsync(int id, LevelConfig? level)
    {
        saving = true;
        IsEnabled = false;
        Notice.Text = level == null ? "Удаление…" : "Проверка и сохранение…";
        try
        {
            if (change != null) snapshot = await change(snapshot.Revision, id, level);
            else
            {
                if (level != null) bank!.Save(level);
                else bank!.Delete(id);
                snapshot = new(Guid.Empty, bank.Levels);
            }
            ShowTask(level == null ? snapshot.Levels.FirstOrDefault() : snapshot.Levels.Single(l => l.LevelId == id), true);
        }
        finally { saving = false; IsEnabled = true; }
    }

    private async void SaveTask(object sender, RoutedEventArgs e) => await SaveAsync();

    private async Task<bool> SaveAsync()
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
                LevelId = current?.LevelId ?? checked(snapshot.Levels.Max(x => x.LevelId) + 1),
                Title = TaskTitle.Text.Trim(), Description = Description.Text.Trim(),
                Difficulty = Difficulty.SelectedValue as string ?? "", Category = Category.Text.Trim(),
                Tags = current?.Tags ?? [Category.Text.Trim()],
                TimeLimitMs = ms, MemoryLimitMb = mb, MethodSignature = signature,
                TargetAlgorithm = Answer.Text.Trim(), SampleTests = Cases(false), HiddenTests = Cases(true),
                StarterCode = string.IsNullOrWhiteSpace(Starter.Text)
                    ? $"public class Solution\n{{\n    {signature}\n    {{\n        return default;\n    }}\n}}"
                    : Starter.Text.Trim()
            };
            await CommitAsync(level.LevelId, level);
            Notice.Text = change == null ? "Задача сохранена. Дождитесь проверки сервером."
                : "Проверка пройдена. Задача доступна в новых комнатах.";
            return true;
        }
        catch (Exception ex) { Notice.Text = ex.Message; return false; }
    }

    private async void DeleteTask(object sender, RoutedEventArgs e)
    {
        if (current == null || MessageBox.Show(this, $"Удалить задачу «{current.Title}»?", "Банк задач",
            MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes) return;
        try
        {
            await CommitAsync(current.LevelId, null);
            Notice.Text = "Задача удалена. Предыдущая версия сохранена в файле .bak.";
        }
        catch (Exception ex) { Notice.Text = ex.Message; }
    }
}

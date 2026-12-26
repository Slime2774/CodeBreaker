using System.IO;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.RegularExpressions;
using CodeBreaker.Server.Models;

namespace CodeBreaker.Admin;

public sealed class LevelBank
{
    private readonly string path;
    public string Original { get; private set; }
    public List<LevelConfig> Levels { get; private set; }
    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        PropertyNameCaseInsensitive = true
    };

    public LevelBank(string path)
    {
        this.path = path;
        Original = File.ReadAllText(path);
        Levels = JsonSerializer.Deserialize<List<LevelConfig>>(Original, Options)
            ?? throw new InvalidDataException("Список задач отсутствует.");
        if (Levels.Count == 0 || Levels.Any(x => x == null) || Levels.Select(x => x.LevelId).Distinct().Count() != Levels.Count)
            throw new InvalidDataException("Проверьте список задач и уникальность номеров.");
    }

    public void Save(LevelConfig level)
    {
        Validate(level);
        var updated = Levels.ToList();
        int index = updated.FindIndex(x => x.LevelId == level.LevelId);
        if (index < 0) updated.Add(level);
        else updated[index] = level;
        Write(updated);
    }

    public static void Validate(LevelConfig level)
    {
        if (level.LevelId <= 0 || level.SampleTests == null || level.HiddenTests == null ||
            string.IsNullOrWhiteSpace(level.MethodSignature))
            throw new InvalidDataException("Проверьте номер, сигнатуру и тесты.");
        if (string.IsNullOrWhiteSpace(level.Title) || string.IsNullOrWhiteSpace(level.Description) ||
            string.IsNullOrWhiteSpace(level.Category) || string.IsNullOrWhiteSpace(level.TargetAlgorithm) ||
            string.IsNullOrWhiteSpace(level.StarterCode) || level.Difficulty is not ("Easy" or "Medium" or "Hard"))
            throw new InvalidDataException("Заполните название, условие, категорию, сложность и эталон.");
        if (!Regex.IsMatch(level.MethodSignature, @"^public\s+\S+\s+Solve\([^()]*\)$"))
            throw new InvalidDataException("Укажите сигнатуру вида public int Solve(int a, int b).");
        if (level.TimeLimitMs is < 1 or > 5000 || level.MemoryLimitMb is < 1 or > 128)
            throw new InvalidDataException("Допустимое время 1–5000 мс, память 1–128 МБ.");
        if (level.SampleTests.Count < 2 || level.HiddenTests.Count < 3)
            throw new InvalidDataException("Нужны минимум два открытых и три скрытых теста.");
        int number = 0;
        foreach (var test in level.SampleTests.Concat(level.HiddenTests))
        {
            number++;
            if (test?.InputJson == null || test.ExpectedOutputJson == null)
                throw new InvalidDataException($"Тест №{number} пуст.");
            try
            {
                using var input = JsonDocument.Parse(test.InputJson);
                using var output = JsonDocument.Parse(test.ExpectedOutputJson);
                if (input.RootElement.ValueKind != JsonValueKind.Array) throw new JsonException();
            }
            catch (JsonException)
            {
                throw new InvalidDataException($"Тест №{number}. Проверьте массив аргументов и JSON ответа (сначала открытые тесты).");
            }
        }
    }

    public void Delete(int id)
    {
        var updated = Levels.Where(x => x.LevelId != id).ToList();
        if (updated.Count == 0) throw new InvalidDataException("Оставьте хотя бы одну задачу.");
        Write(updated);
    }

    private void Write(List<LevelConfig> updated)
    {
        var json = JsonSerializer.Serialize(updated, Options) + Environment.NewLine;
        var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(temp, json);
            if (File.ReadAllText(path) != Original)
                throw new IOException("Файл изменён в другом окне. Откройте редактор заново.");
            File.Replace(temp, path, path + ".bak");
            Original = json;
            Levels = updated;
        }
        finally { File.Delete(temp); }
    }
}

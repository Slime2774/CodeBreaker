using System.Text.Json;
using CodeBreaker.Shared.Models;

var path = ParsePathArg(args);

if (!File.Exists(path))
{
    Console.WriteLine($"[LevelValidator] Файл '{path}' не найден. Пропуск проверки (День 0 / до появления каталога уровней).");
    return 0;
}

string json;
try
{
    json = await File.ReadAllTextAsync(path);
}
catch (Exception ex)
{
    Console.Error.WriteLine($"[LevelValidator] Ошибка чтения '{path}': {ex.Message}");
    return 1;
}

if (string.IsNullOrWhiteSpace(json))
{
    Console.WriteLine($"[LevelValidator] Файл '{path}' пуст. Пропуск проверки.");
    return 0;
}

List<LevelDto>? levels;
try
{
    var options = new JsonSerializerOptions
    {
        PropertyNameCaseInsensitive = true
    };
    levels = JsonSerializer.Deserialize<List<LevelDto>>(json, options);
}
catch (JsonException ex)
{
    Console.Error.WriteLine($"[LevelValidator] Некорректный JSON в '{path}': {ex.Message}");
    return 1;
}

if (levels is null || levels.Count == 0)
{
    Console.Error.WriteLine($"[LevelValidator] '{path}' не содержит ни одного уровня.");
    return 1;
}

var errors = new List<string>();
var seenIds = new HashSet<int>();

foreach (var level in levels)
{
    if (level.LevelId <= 0)
        errors.Add($"Некорректный LevelId={level.LevelId} (Title='{level.Title}').");
    else if (!seenIds.Add(level.LevelId))
        errors.Add($"Дублирующийся LevelId={level.LevelId}.");

    if (string.IsNullOrWhiteSpace(level.Title))
        errors.Add($"Уровень {level.LevelId}: пустой Title.");

    if (string.IsNullOrWhiteSpace(level.MethodSignature))
        errors.Add($"Уровень {level.LevelId}: пустой MethodSignature.");

    if (level.SampleTests is null || level.SampleTests.Count == 0)
        errors.Add($"Уровень {level.LevelId}: нет SampleTests.");
}

if (errors.Count > 0)
{
    Console.Error.WriteLine($"[LevelValidator] Найдены ошибки в '{path}':");
    foreach (var err in errors)
        Console.Error.WriteLine($"  - {err}");
    return 1;
}

Console.WriteLine($"[LevelValidator] OK: проверено уровней: {levels.Count} ('{path}').");
return 0;

static string ParsePathArg(string[] args)
{
    for (var i = 0; i < args.Length; i++)
    {
        if (args[i] is "--path" or "-p" && i + 1 < args.Length)
            return args[i + 1];

        if (args[i].StartsWith("--path=", StringComparison.OrdinalIgnoreCase))
            return args[i]["--path=".Length..];
    }

    return "./levels.json";
}
using System.Text.Json;
using CodeBreaker.LevelValidator;
using CodeBreaker.Sandbox;
using CodeBreaker.Shared.Contracts;
using CodeBreaker.Shared.Models;

var path = ParsePathArg(args);

if (!File.Exists(path))
{
    Console.WriteLine($"[LevelValidator] Файл '{path}' не найден. Пропуск проверки.");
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

List<LevelValidatorConfig>? levels;
try
{
    var options = new JsonSerializerOptions { PropertyNameCaseInsensitive = true };
    levels = JsonSerializer.Deserialize<List<LevelValidatorConfig>>(json, options);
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
        errors.Add($"Некорректный LevelId={level.LevelId}.");
    else if (!seenIds.Add(level.LevelId))
        errors.Add($"Дублирующийся LevelId={level.LevelId}.");

    if (string.IsNullOrWhiteSpace(level.Title)) errors.Add($"Уровень {level.LevelId}: пустой Title.");
    if (string.IsNullOrWhiteSpace(level.Description)) errors.Add($"Уровень {level.LevelId}: пустой Description.");
    if (string.IsNullOrWhiteSpace(level.MethodSignature)) errors.Add($"Уровень {level.LevelId}: пустой MethodSignature.");
    if (string.IsNullOrWhiteSpace(level.StarterCode)) errors.Add($"Уровень {level.LevelId}: пустой StarterCode.");
    if (string.IsNullOrWhiteSpace(level.TargetAlgorithm)) errors.Add($"Уровень {level.LevelId}: пустой TargetAlgorithm.");
    if (level.TimeLimitMs <= 0) errors.Add($"Уровень {level.LevelId}: TimeLimitMs <= 0.");
    if (level.MemoryLimitMb <= 0) errors.Add($"Уровень {level.LevelId}: MemoryLimitMb <= 0.");
    if (level.SampleTests is null || level.SampleTests.Count < 2)
        errors.Add($"Уровень {level.LevelId}: должно быть минимум 2 открытых теста.");
    if (level.HiddenTests is null || level.HiddenTests.Count < 1)
        errors.Add($"Уровень {level.LevelId}: должно быть минимум 1 скрытый тест.");
}

if (errors.Count > 0)
{
    Console.Error.WriteLine($"[LevelValidator] Найдены ошибки структуры в '{path}':");
    foreach (var err in errors)
        Console.Error.WriteLine($"  - {err}");
    return 1;
}

// Автопрогон TargetAlgorithm через песочницу
var executor = new SandboxExecutor();

foreach (var level in levels)
{
    var request = new SandboxRequest(
        PlayerCode: level.TargetAlgorithm,
        MethodSignature: level.MethodSignature,
        SampleTests: level.SampleTests.Select(t => new TestCaseDto(t.InputJson, t.ExpectedOutputJson)).ToList(),
        HiddenTests: level.HiddenTests.Select(t => new TestCaseDto(t.InputJson, t.ExpectedOutputJson)).ToList(),
        TimeLimitMs: level.TimeLimitMs,
        MemoryLimitMb: level.MemoryLimitMb);

    var result = await executor.ExecuteAsync(request, CancellationToken.None);
    if (!result.Success)
    {
        Console.Error.WriteLine($"[LevelValidator] Эталон уровня {level.LevelId} ({level.Title}) провалил тесты: {result.Status} — {result.Message}");
        return 1;
    }

    Console.WriteLine($"[LevelValidator] Уровень {level.LevelId} ({level.Title}): эталон прошёл все тесты.");
}

Console.WriteLine($"[LevelValidator] OK: проверено уровней: {levels.Count}.");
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

    return "./CodeBreaker.Server/levels.json";
}
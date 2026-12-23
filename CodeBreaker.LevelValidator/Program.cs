using System.Text.Json;
using CodeBreaker.LevelValidator;
using CodeBreaker.Sandbox;
using CodeBreaker.Shared.Contracts;
using CodeBreaker.Shared.Models;

var path = ParsePathArg(args);

if (!File.Exists(path))
{
    Console.WriteLine($"[LevelValidator] Файл '{path}' не найден.");
    return 1;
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
    Console.WriteLine($"[LevelValidator] Файл '{path}' пуст.");
    return 1;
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
    if (level is null) { errors.Add("Пустая запись уровня."); continue; }
    if (level.Difficulty is not ("Easy" or "Medium" or "Hard") ||
        string.IsNullOrWhiteSpace(level.Category) || level.Tags is not { Length: > 0 } ||
        level.Tags.Any(string.IsNullOrWhiteSpace))
        errors.Add($"Уровень {level.LevelId}: проверьте Difficulty, Category и Tags.");

    foreach (var test in (level.SampleTests ?? []).Concat(level.HiddenTests ?? []))
    {
        try
        {
            using var input = JsonDocument.Parse(test?.InputJson ?? "");
            using var expected = JsonDocument.Parse(test?.ExpectedOutputJson ?? "");
            if (input.RootElement.ValueKind != JsonValueKind.Array)
                errors.Add($"Уровень {level.LevelId}: аргументы должны быть массивом.");
        }
        catch (JsonException)
        {
            errors.Add($"Уровень {level.LevelId}: некорректный JSON теста.");
        }
    }

    if (level.LevelId <= 0)
        errors.Add($"Некорректный LevelId={level.LevelId}.");
    else if (!seenIds.Add(level.LevelId))
        errors.Add($"Дублирующийся LevelId={level.LevelId}.");

    if (string.IsNullOrWhiteSpace(level.Title)) errors.Add($"Уровень {level.LevelId}: пустой Title.");
    if (string.IsNullOrWhiteSpace(level.Description)) errors.Add($"Уровень {level.LevelId}: пустой Description.");
    if (string.IsNullOrWhiteSpace(level.MethodSignature)) errors.Add($"Уровень {level.LevelId}: пустой MethodSignature.");
    if (string.IsNullOrWhiteSpace(level.StarterCode)) errors.Add($"Уровень {level.LevelId}: пустой StarterCode.");
    if (string.IsNullOrWhiteSpace(level.TargetAlgorithm)) errors.Add($"Уровень {level.LevelId}: пустой TargetAlgorithm.");
    if (level.TimeLimitMs is <= 0 or > 5000) errors.Add($"Уровень {level.LevelId}: TimeLimitMs вне 1–5000.");
    if (level.MemoryLimitMb is <= 0 or > 128) errors.Add($"Уровень {level.LevelId}: MemoryLimitMb вне 1–128.");
    if (level.SampleTests is null || level.SampleTests.Count < 2)
        errors.Add($"Уровень {level.LevelId}: должно быть минимум 2 открытых теста.");
    if (level.HiddenTests is null || level.HiddenTests.Count < 3)
        errors.Add($"Уровень {level.LevelId}: должно быть минимум 3 скрытых теста.");
}

if (errors.Count > 0)
{
    Console.Error.WriteLine($"[LevelValidator] Найдены ошибки структуры в '{path}':");
    foreach (var err in errors)
        Console.Error.WriteLine($"  - {err}");
    return 1;
}

// Автопрогон TargetAlgorithm через песочницу
var executor = new SandboxExecutor(new SandboxOptions
{
    Mode = args.Contains("--docker") ? SandboxMode.Docker : SandboxMode.Process,
    StartupGraceMs = args.Contains("--docker") ? 12000 : 3000
});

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
    if (!result.Success || result.Outcomes.Count != level.SampleTests.Count + level.HiddenTests.Count)
    {
        Console.Error.WriteLine($"[LevelValidator] Эталон уровня {level.LevelId} ({level.Title}) провалил тесты: {result.Status} — {result.Message}");
        return 1;
    }

    Console.WriteLine($"[LevelValidator] Уровень {level.LevelId} ({level.Title}): эталон прошёл все тесты.");
}

if (args.Contains("--load"))
{
    var checks = Enumerable.Range(0, 36).Select(i =>
    {
        var level = levels[i % levels.Count];
        var request = new SandboxRequest(level.TargetAlgorithm, level.MethodSignature,
            level.SampleTests.Select(t => new TestCaseDto(t.InputJson, t.ExpectedOutputJson)).ToArray(), []);
        return executor.ExecuteAsync(request, CancellationToken.None);
    });
    var reports = await Task.WhenAll(checks);
    Console.WriteLine($"Нагрузка: успешно {reports.Count(r => r.Success)} из {reports.Length}.");
    if (reports.Any(r => !r.Success)) return 1;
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

using System.Text.Json;
using CodeBreaker.Sandbox.Security;
using CodeBreaker.Server.Models;
using CodeBreaker.Shared.Contracts;
using CodeBreaker.Shared.Models;

namespace CodeBreaker.Server.Services;

public sealed class LevelLoader : ILevelLoader
{
    private readonly ISandboxExecutor _sandboxExecutor;
    private readonly ILogger<LevelLoader> _logger;
    private readonly string _levelsFilePath;

    private List<LevelConfig> _levels = new();

    public LevelLoader(
        ISandboxExecutor sandboxExecutor,
        ILogger<LevelLoader> logger,
        IHostEnvironment env)
    {
        _sandboxExecutor = sandboxExecutor;
        _logger = logger;
        _levelsFilePath = Path.Combine(env.ContentRootPath, "levels.json");
    }

    public int TotalLevels => _levels.Count;
    public IReadOnlyList<LevelConfig> Levels => _levels;

    public async Task InitializeAsync(CancellationToken ct = default)
    {
        if (!File.Exists(_levelsFilePath))
            throw new FileNotFoundException($"Файл уровней не найден: {_levelsFilePath}");

        var json = await File.ReadAllTextAsync(_levelsFilePath, ct);
        var options = new JsonSerializerOptions { PropertyNameCaseInsensitive = true };
        var loaded = JsonSerializer.Deserialize<List<LevelConfig>>(json, options)
                     ?? throw new InvalidOperationException("Не удалось десериализовать levels.json.");

        if (loaded.Count == 0)
            throw new InvalidOperationException("levels.json не содержит ни одного уровня.");

        // Проверка уникальности LevelId и сортировка
        if (loaded.GroupBy(l => l.LevelId).Any(g => g.Count() > 1))
            throw new InvalidOperationException("Обнаружены дублирующиеся LevelId в levels.json.");

        _levels = loaded.OrderBy(l => l.LevelId).ToList();

        // Самопроверка каждого уровня на TargetAlgorithm
        foreach (var level in _levels)
        {
            await ValidateLevelAsync(level, ct);
        }

        _logger.LogInformation("Загружено и проверено уровней: {Count}", _levels.Count);
    }

    private async Task ValidateLevelAsync(LevelConfig level, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(level.TargetAlgorithm))
            throw new InvalidOperationException($"Уровень {level.LevelId}: пустой TargetAlgorithm.");

        var request = new SandboxRequest(
            PlayerCode: level.TargetAlgorithm,
            MethodSignature: level.MethodSignature,
            SampleTests: level.SampleTests.Select(t => new TestCaseDto(t.InputJson, t.ExpectedOutputJson)).ToList(),
            HiddenTests: level.HiddenTests.Select(t => new TestCaseDto(t.InputJson, t.ExpectedOutputJson)).ToList(),
            TimeLimitMs: level.TimeLimitMs,
            MemoryLimitMb: level.MemoryLimitMb
        );

        var result = await _sandboxExecutor.ExecuteAsync(request, ct);
        if (!result.Success)
        {
            throw new InvalidOperationException(
                $"Самопроверка уровня {level.LevelId} ({level.Title}) провалена. " +
                $"Status={result.Status}, Message={result.Message}");
        }

        _logger.LogInformation("Уровень {LevelId} ({Title}) прошёл самопроверку.", level.LevelId, level.Title);
    }

    public LevelConfig? GetLevelConfig(int levelId)
        => _levels.FirstOrDefault(l => l.LevelId == levelId);

    public LevelDto? GetLevelDto(int levelId)
        => GetLevelConfig(levelId)?.ToDto();
}
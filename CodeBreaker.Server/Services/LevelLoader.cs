using System.Text.Json;
using CodeBreaker.Admin;
using CodeBreaker.Server.Models;
using CodeBreaker.Shared.Contracts;
using CodeBreaker.Shared.Models;

namespace CodeBreaker.Server.Services;

public sealed class LevelLoader : BackgroundService, ILevelLoader
{
    private readonly ISandboxExecutor _sandboxExecutor;
    private readonly ILogger<LevelLoader> _logger;
    private readonly string _levelsFilePath;

    private volatile IReadOnlyList<LevelConfig> _levels = [];
    private volatile string? _acceptedJson;
    private readonly SemaphoreSlim _writers = new(1, 1);
    private Guid _revision;

    public async Task<BankSnapshot> SnapshotAsync(CancellationToken ct)
    {
        await _writers.WaitAsync(ct);
        try { return new(_revision, _levels); }
        finally { _writers.Release(); }
    }

    public async Task<BankSnapshot> ChangeAsync(Guid revision, int id, LevelConfig? level, CancellationToken ct)
    {
        await _writers.WaitAsync(ct);
        try
        {
            var bank = new LevelBank(_levelsFilePath);
            if (revision != _revision || bank.Original != _acceptedJson)
                throw new IOException("Банк изменился.");
            if (level != null)
            {
                if (level.LevelId != id) throw new InvalidDataException("Проверьте номер задачи.");
                await ValidateLevelAsync(level, ct);
                ct.ThrowIfCancellationRequested();
                bank.Save(level);
            }
            else
            {
                if (!bank.Levels.Any(l => l.LevelId == id)) throw new InvalidDataException("Задача не найдена.");
                bank.Delete(id);
            }
            Publish(bank.Levels, bank.Original);
            return new(_revision, _levels);
        }
        finally { _writers.Release(); }
    }
    private static readonly JsonSerializerOptions Options = new() { PropertyNameCaseInsensitive = true };

    public LevelLoader(
        ISandboxExecutor sandboxExecutor,
        ILogger<LevelLoader> logger,
        IHostEnvironment env, IConfiguration configuration)
    {
        _sandboxExecutor = sandboxExecutor;
        _logger = logger;
        _levelsFilePath = Path.Combine(env.ContentRootPath, configuration["LevelsPath"] ?? "levels.json");
    }

    public int TotalLevels => _levels.Count;
    public IReadOnlyList<LevelConfig> Levels => _levels;

    public async Task InitializeAsync(CancellationToken ct = default)
    {
        var json = await File.ReadAllTextAsync(_levelsFilePath, ct);
        await LoadAsync(json, ct);
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        // Читаем по имени файла, чтобы заметить и File.Replace, и изменения на сетевом томе.
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(2));
        string? failed = null;
        DateTime retryAt = default;
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            string? json = null;
            try
            {
                json = await File.ReadAllTextAsync(_levelsFilePath, stoppingToken);
                if (json == _acceptedJson) { failed = null; continue; }
                if (json == failed && DateTime.UtcNow < retryAt) continue;
                await _writers.WaitAsync(stoppingToken);
                try
                {
                    if (json != _acceptedJson && json == await File.ReadAllTextAsync(_levelsFilePath, stoppingToken))
                        await LoadAsync(json, stoppingToken);
                }
                finally { _writers.Release(); }
                failed = null;
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
            catch (Exception ex)
            {
                if (json != failed || DateTime.UtcNow >= retryAt)
                {
                    _logger.LogError(ex, "Банк задач не обновлён. Используется предыдущая версия.");
                    failed = json;
                    retryAt = DateTime.UtcNow.AddMinutes(1);
                }
            }
        }
    }

    private async Task LoadAsync(string json, CancellationToken ct)
    {
        var loaded = JsonSerializer.Deserialize<List<LevelConfig>>(json, Options);
        if (loaded is not { Count: > 0 } || loaded.Any(l => l == null || l.LevelId <= 0) ||
            loaded.DistinctBy(l => l.LevelId).Count() != loaded.Count)
            throw new InvalidDataException("Нужен непустой банк с уникальными положительными LevelId.");

        var previous = _levels.ToDictionary(l => l.LevelId);
        foreach (var level in loaded)
        {
            if (previous.TryGetValue(level.LevelId, out var old) &&
                JsonSerializer.Serialize(old) == JsonSerializer.Serialize(level)) continue;
            await ValidateLevelAsync(level, ct);
        }

        // Пока выполнялись эталоны, преподаватель мог сохранить следующую версию.
        if (_acceptedJson != null && json != await File.ReadAllTextAsync(_levelsFilePath, ct)) return;
        Publish(loaded, json);
    }

    private void Publish(List<LevelConfig> loaded, string json)
    {
        _revision = Guid.NewGuid();
        _levels = loaded.OrderBy(l => l.LevelId).ToArray();
        _acceptedJson = json;
        _logger.LogInformation("Загружено и проверено уровней: {Count}", _levels.Count);
    }

    private async Task ValidateLevelAsync(LevelConfig level, CancellationToken ct)
    {
        LevelBank.Validate(level);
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
            throw new InvalidDataException(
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
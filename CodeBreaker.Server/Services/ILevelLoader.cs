using CodeBreaker.Server.Models;
using CodeBreaker.Shared.Models;

namespace CodeBreaker.Server.Services;

public interface ILevelLoader
{
    int TotalLevels { get; }
    IReadOnlyList<LevelConfig> Levels { get; }

    /// <summary>Загружает levels.json и прогоняет самопроверку TargetAlgorithm.</summary>
    Task InitializeAsync(CancellationToken ct = default);

    /// <summary>Возвращает конфиг уровня (для сервера — с HiddenTests и TargetAlgorithm).</summary>
    LevelConfig? GetLevelConfig(int levelId);

    /// <summary>Возвращает DTO уровня для клиента (без HiddenTests и TargetAlgorithm).</summary>
    LevelDto? GetLevelDto(int levelId);
}
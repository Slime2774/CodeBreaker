namespace CodeBreaker.Client.Lobby;

public sealed record OpenRoomItem(
    string RoomId,
    string GameMode,
    string Difficulty,
    int PlayersCount,
    int MaxPlayers,
    string Status,
    DateTimeOffset? ReturnUntil = null)
{
    public string DifficultyLabel => LobbyCreateRoomForm.Label(Difficulty);
}

public sealed class LobbyCreateRoomForm
{
    public static IReadOnlyList<string> GameModes { get; } =
        ["Гонка", "Спринт", "Блиц", "Королевская битва", "Экзамен"];

    public static IReadOnlyList<string> Difficulties { get; } =
        ["Easy", "Medium", "Hard", "Mix"];

    public static string Label(string difficulty) => difficulty switch
    {
        "Easy" => "Лёгкая",
        "Medium" => "Средняя",
        "Hard" => "Высокая",
        "Mix" => "Смешанная",
        _ => difficulty
    };

    public static IReadOnlyList<string> BracketModes { get; } =
        ["Любое чётное число", "Только 2, 4, 8 или 16"];

    public string GameMode { get; set; } = "Гонка";
    public string Difficulty { get; set; } = "Mix";
    public int LevelCount { get; set; } = 5;
    public int DurationMinutes { get; set; } = 15;
    public string BracketMode { get; set; } = "Любое чётное число";
    public bool AllowViewOpponentCode { get; set; }
    public bool EnableFreeze { get; set; }

    public bool IsBattleRoyale =>
        string.Equals(GameMode, "Королевская битва", StringComparison.OrdinalIgnoreCase);

    public string? Validate()
    {
        if (GameMode == "Экзамен")
        {
            if (LevelCount < 1) return "Укажите хотя бы одну задачу.";
            if (DurationMinutes < 1 || DurationMinutes > int.MaxValue / 60)
                return "Укажите положительное число минут в допустимом диапазоне.";
            return null;
        }
        if (GameMode == "Блиц" && (LevelCount is < 3 or > 5 || DurationMinutes is < 3 or > 5))
            return "Для Блица выберите 3–5 раундов по 3–5 минут.";
        if (LevelCount < 1)
            return "Укажите хотя бы одну задачу.";

        if (string.Equals(GameMode, "Спринт", StringComparison.OrdinalIgnoreCase))
            DurationMinutes = 15;

        if (DurationMinutes is < 0 or > 240)
            return "Таймер матча должен быть от 0 до 240 минут.";

        return null;
    }

    public static string? NormalizeRoomId(string? rawRoomId)
    {
        var code = (rawRoomId ?? string.Empty).Trim().ToUpperInvariant();
        if (code.Length != 6)
            return null;

        foreach (var ch in code)
        {
            if (!char.IsAsciiLetterOrDigit(ch))
                return null;
        }

        return code;
    }
}

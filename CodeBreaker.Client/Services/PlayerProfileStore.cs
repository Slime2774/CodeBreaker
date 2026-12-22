using System.IO;

namespace CodeBreaker.Client.Services;

public static class PlayerProfileStore
{
    private static readonly string FilePath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "CodeBreaker",
        "nickname.txt");

    public static string LoadNickname(string fallback = "Player")
    {
        try
        {
            if (!File.Exists(FilePath))
                return fallback;

            var value = File.ReadAllText(FilePath).Trim();
            return string.IsNullOrWhiteSpace(value) ? fallback : Normalize(value);
        }
        catch
        {
            return fallback;
        }
    }

    public static void SaveNickname(string nickname)
    {
        try
        {
            var normalized = Normalize(nickname);
            var dir = Path.GetDirectoryName(FilePath)!;
            Directory.CreateDirectory(dir);
            File.WriteAllText(FilePath, normalized);
        }
        catch
        {
            // Игнорируем ошибки доступа к диску, чтобы не ронять UI
        }
    }

    public static string Normalize(string? raw)
    {
        var cleaned = (raw ?? string.Empty).Trim();
        if (cleaned.Length == 0)
            return "Player";

        return cleaned.Length > 24 ? cleaned[..24] : cleaned;
    }
}
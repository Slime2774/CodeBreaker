using System.Collections.ObjectModel;

namespace CodeBreaker.Client.Room;

public sealed record RoomTestCaseView(
    string InputJson,
    string ExpectedOutputJson,
    string? ActualOutputJson = null,
    bool? Passed = null);

public sealed record RoomFeedEntry(
    string Timestamp,
    string Kind,
    string Text);

public sealed class RoomSamplesController
{
    public ObservableCollection<RoomTestCaseView> Results { get; } = [];
    public ObservableCollection<RoomFeedEntry> Feed { get; } = [];

    public bool IsChecking { get; private set; }
    public bool IsFrozen { get; private set; }
    public string ModeBadgeText { get; private set; } = "ГОНКА · УР. 1/5";
    public string ModeAccentHex { get; private set; } = "#3B82F6";
    public string LastStatusText { get; private set; } = "Готово к проверке";

    public void SetModeHeader(string gameMode, string badgeText, bool isFrozen)
    {
        ModeBadgeText = string.IsNullOrWhiteSpace(badgeText) ? gameMode : badgeText;
        IsFrozen = isFrozen;

        ModeAccentHex = gameMode.ToUpperInvariant() switch
        {
            "BATTLEROYALE" or "BR" => "#F59E0B",
            "BLITZ" => "#8B5CF6",
            "SPRINT" => "#F97316",
            _ => "#3B82F6"
        };
    }

    public void BeginCheck(bool isSampleRun)
    {
        IsChecking = true;
        LastStatusText = isSampleRun ? "Проверяем примеры..." : "Отправляем решение...";
    }

    public void ApplySampleResults(string status, string message, IEnumerable<RoomTestCaseView> items)
    {
        IsChecking = false;
        LastStatusText = $"Примеры: {status} — {message}";

        Results.Clear();
        foreach (var item in items)
            Results.Add(item);
    }

    public void ApplySubmitResults(string status, string message, IEnumerable<RoomTestCaseView> items)
    {
        IsChecking = false;
        LastStatusText = $"{status}: {message}";

        Results.Clear();
        foreach (var item in items)
            Results.Add(item);

        AppendFeed("Submit", $"{status} — {message}");
    }

    public void FailCheck(string message)
    {
        IsChecking = false;
        LastStatusText = $"Ошибка: {message}";
        AppendFeed("Error", message);
    }

    public void AppendFeed(string kind, string text)
    {
        var stamp = DateTime.Now.ToString("HH:mm:ss");
        Feed.Insert(0, new RoomFeedEntry(stamp, kind, text));
    }
}
using System.Text.Json;
using CodeBreaker.Shared.Models;

namespace CodeBreaker.Client.Editor;

public sealed class MonacoUxController
{
    private int? _activeLevelId;
    private string _lastAppliedStarterCode = string.Empty;
    private bool _hasUserEditedCode;

    public string CurrentTheme { get; private set; } = "vs-dark";
    public string CurrentLanguage { get; private set; } = "csharp";
    public string CurrentCode { get; private set; } = string.Empty;

    /// <summary>
    /// Возвращает JSON-конфиг для инициализации Monaco Editor в WebView2.
    /// </summary>
    public string BuildInitOptionsJson()
    {
        var options = new
        {
            theme = "vs-dark",
            language = "csharp",
            automaticLayout = true,
            minimap = new { enabled = false },
            fontSize = 14,
            tabSize = 4,
            insertSpaces = true,
            scrollBeyondLastLine = false
        };

        return JsonSerializer.Serialize(options);
    }

    /// <summary>
    /// Подставляет StarterCode при смене уровня.
    /// Если пользователь уже редактировал текущий уровень и forceReplace == false, возвращает false.
    /// </summary>
    public bool TryApplyLevelStarterCode(out string codeToApply, LevelDto level, bool forceReplace = false)
    {
        ArgumentNullException.ThrowIfNull(level);

        var isNewLevel = _activeLevelId != level.LevelId;
        if (!isNewLevel && !forceReplace && _hasUserEditedCode)
        {
            codeToApply = CurrentCode;
            return false;
        }

        _activeLevelId = level.LevelId;
        _lastAppliedStarterCode = level.StarterCode ?? string.Empty;
        CurrentCode = _lastAppliedStarterCode;
        _hasUserEditedCode = false;
        codeToApply = CurrentCode;
        return true;
    }

    /// <summary>
    /// Вызывается при изменении текста кода в Monaco (из JS -> C#).
    /// </summary>
    public void OnUserCodeChanged(string newCode)
    {
        CurrentCode = newCode ?? string.Empty;
        _hasUserEditedCode = !string.Equals(CurrentCode, _lastAppliedStarterCode, StringComparison.Ordinal);
    }

    /// <summary>
    /// Формирует состояние индикатора соединения SignalR для шапки окна.
    /// </summary>
    public static SignalRHeaderStatus MapConnectionStatus(ConnectionStateKind state) => state switch
    {
        ConnectionStateKind.Connected => new SignalRHeaderStatus(
            State: state,
            Label: "SignalR: подключено",
            HexColor: "#2EA043",
            IsBusy: false),
        ConnectionStateKind.Connecting => new SignalRHeaderStatus(
            State: state,
            Label: "SignalR: подключение...",
            HexColor: "#D29922",
            IsBusy: true),
        ConnectionStateKind.Reconnecting => new SignalRHeaderStatus(
            State: state,
            Label: "SignalR: переподключение...",
            HexColor: "#D29922",
            IsBusy: true),
        _ => new SignalRHeaderStatus(
            State: ConnectionStateKind.Disconnected,
            Label: "SignalR: отключено",
            HexColor: "#F85149",
            IsBusy: false)
    };
}
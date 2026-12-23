using System;
using System.ComponentModel;
using System.IO;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Web.WebView2.Core;

namespace CodeBreaker.Client.Controls;

public partial class MonacoEditorControl : UserControl, IDisposable
{
    private const string VirtualHost = "monaco.local";
    private const string EditorUrl = $"https://{VirtualHost}/index.html";

    private bool _isInitialized;
    private bool _isEditorReady;
    private bool _disposed;
    private string? _pendingCode;
    private string _pendingLanguage = "csharp";

    public event Action<string>? CodeChanged;
    public event Action? EditorReady;
    public event Action<string>? SecurityOrBridgeError;
    public event Action? SubmitRequested;

    public MonacoEditorControl()
    {
        InitializeComponent();
        Loaded += OnLoaded;
    }

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        Loaded -= OnLoaded;

        if (DesignerProperties.GetIsInDesignMode(this))
            return;

        try { await InitializeAsync(); }
        catch (Exception ex) { SecurityOrBridgeError?.Invoke($"Ошибка запуска WebView2: {ex.Message}"); }
    }

    public async Task InitializeAsync()
    {
        if (_isInitialized || _disposed || DesignerProperties.GetIsInDesignMode(this))
            return;

        var monacoFolder = Path.Combine(AppContext.BaseDirectory, "Assets", "monaco");
        if (!Directory.Exists(monacoFolder))
        {
            SecurityOrBridgeError?.Invoke($"Monaco bundle folder not found: {monacoFolder}");
            return;
        }

        var userDataFolder = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "CodeBreaker.Client",
            "WebView2");

        var env = await CoreWebView2Environment.CreateAsync(userDataFolder: userDataFolder);
        if (_disposed) return;
        await Browser.EnsureCoreWebView2Async(env);
        if (_disposed) return;

        var core = Browser.CoreWebView2;
        if (core is null)
        {
            SecurityOrBridgeError?.Invoke("CoreWebView2 failed to initialize.");
            return;
        }

        const bool debugMode = false;
        core.Settings.AreDevToolsEnabled = debugMode;
        core.Settings.AreDefaultContextMenusEnabled = debugMode;
        core.Settings.AreBrowserAcceleratorKeysEnabled = debugMode;
        core.Settings.IsStatusBarEnabled = false;
        core.Settings.IsWebMessageEnabled = true;

        // S-07: виртуальный HTTPS-хост вместо file://
        core.SetVirtualHostNameToFolderMapping(
            VirtualHost,
            monacoFolder,
            CoreWebView2HostResourceAccessKind.Allow);

        // S-07: запрет навигации за пределы виртуального хоста
        core.NavigationStarting += OnNavigationStarting;

        // S-07: фильтрация всех запросов (отсекаем file:// и внешние домены)
        core.AddWebResourceRequestedFilter("*", CoreWebView2WebResourceContext.All);
        core.WebResourceRequested += OnWebResourceRequested;

        // Обмен сообщениями с JS
        core.WebMessageReceived += OnWebMessageReceived;

        core.Navigate(EditorUrl);
        _isInitialized = true;
    }

    private void OnNavigationStarting(object? sender, CoreWebView2NavigationStartingEventArgs e)
    {
        if (!IsAllowedUri(e.Uri))
        {
            e.Cancel = true;
            SecurityOrBridgeError?.Invoke($"Blocked navigation: {e.Uri}");
        }
    }

    private void OnWebResourceRequested(object? sender, CoreWebView2WebResourceRequestedEventArgs e)
    {
        if (IsAllowedUri(e.Request.Uri))
            return;

        if (Browser.CoreWebView2?.Environment is { } env)
        {
            e.Response = env.CreateWebResourceResponse(
                Content: null,
                StatusCode: 403,
                ReasonPhrase: "Forbidden",
                Headers: "Content-Type: text/plain; charset=utf-8");
        }

        SecurityOrBridgeError?.Invoke($"Blocked resource request: {e.Request.Uri}");
    }

    private void OnWebMessageReceived(object? sender, CoreWebView2WebMessageReceivedEventArgs e)
    {
        if (!IsAllowedUri(e.Source))
        {
            SecurityOrBridgeError?.Invoke($"Rejected message from untrusted source: {e.Source}");
            return;
        }

        try
        {
            using var doc = JsonDocument.Parse(e.WebMessageAsJson);
            var root = doc.RootElement;
            if (!root.TryGetProperty("type", out var typeProp))
                return;

            switch (typeProp.GetString())
            {
                case "ready":
                    _isEditorReady = true;
                    if (_pendingCode is not null)
                    {
                        PostSetValue(_pendingCode, _pendingLanguage);
                        _pendingCode = null;
                    }
                    EditorReady?.Invoke();
                    break;

                case "contentChanged":
                    if (root.TryGetProperty("value", out var valueProp))
                        CodeChanged?.Invoke(valueProp.GetString() ?? string.Empty);
                    break;

                case "toggleBoard":
                    ToggleBoard?.Invoke();
                    break;
                case "submitRequested":
                    SubmitRequested?.Invoke();
                    break;
            }
        }
        catch (Exception ex)
        {
            SecurityOrBridgeError?.Invoke($"Invalid bridge payload: {ex.Message}");
        }
    }

    public event Action? ToggleBoard;

    public void FocusEditor()
    {
        Browser.Focus();
        Browser.CoreWebView2?.PostWebMessageAsJson("""{"type":"focus"}""");
    }

    public void SetValue(string code, string language = "csharp")
    {
        if (!_isEditorReady)
        {
            _pendingCode = code;
            _pendingLanguage = language;
            return;
        }

        PostSetValue(code, language);
    }

    public void SetReadOnly(bool isReadOnly)
    {
        var json = JsonSerializer.Serialize(new
        {
            type = "setReadOnly",
            value = isReadOnly
        });

        Browser.CoreWebView2?.PostWebMessageAsJson(json);
    }

    private void PostSetValue(string code, string language)
    {
        var json = JsonSerializer.Serialize(new
        {
            type = "setValue",
            value = code,
            language
        });

        Browser.CoreWebView2?.PostWebMessageAsJson(json);
    }

    private static bool IsAllowedUri(string? uriString)
    {
        if (!Uri.TryCreate(uriString, UriKind.Absolute, out var uri))
            return false;

        if (uri.Scheme.Equals("file", StringComparison.OrdinalIgnoreCase))
            return false;

        return uri.Scheme.Equals("https", StringComparison.OrdinalIgnoreCase)
               && uri.Host.Equals(VirtualHost, StringComparison.OrdinalIgnoreCase);
    }

    public void Dispose()
    {
        if (_disposed)
            return;

        _disposed = true;
        Loaded -= OnLoaded;

        if (Browser.CoreWebView2 is { } core)
        {
            core.NavigationStarting -= OnNavigationStarting;
            core.WebResourceRequested -= OnWebResourceRequested;
            core.WebMessageReceived -= OnWebMessageReceived;
        }

        Browser.Dispose();
    }
}

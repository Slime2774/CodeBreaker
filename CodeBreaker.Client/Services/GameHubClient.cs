using System.Reflection;
using System.Windows;
using CodeBreaker.Client.Lobby;
using CodeBreaker.Shared.Contracts;
using CodeBreaker.Shared.Models;
using Microsoft.AspNetCore.SignalR.Client;

namespace CodeBreaker.Client.Services;

public sealed class GameHubClient : IGameHubLobbyClient, IAsyncDisposable
{
    private readonly SemaphoreSlim _lifecycleLock = new(1, 1);
    private readonly Lock _connectionLock = new();

    private HubConnection _connection;
    private Uri _hubUri;

    public HubConnectionState State => _connection.State;
    public bool IsConnected => _connection.State == HubConnectionState.Connected;
    public RoomStateDto? LastRoomState { get; private set; }
    public event Action<RoomStateDto>? RoomStateUpdated;
    public event Action<string, int>? PlayerSolvedLevel;
    public event Action<string>? ConnectionStatusChanged;


    public GameHubClient()
        : this("http://localhost:5000/gamehub")
    {
    }

    public GameHubClient(string hubUrl)
    {
        _hubUri = new Uri(hubUrl);
        _connection = BuildConnection(_hubUri);
    }

    private HubConnection BuildConnection(Uri uri)
    {
        var connection = new HubConnectionBuilder()
            .WithUrl(uri)
            .WithAutomaticReconnect()
            .Build();

        RegisterServerEvents(connection);
        RegisterLifecycleEvents(connection);
        return connection;
    }

    public async Task ConfigureEndpointAsync(Uri hubUri, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(hubUri);

        HubConnection? oldConnection = null;

        await _lifecycleLock.WaitAsync(ct);
        try
        {
            lock (_connectionLock)
            {
                if (_hubUri == hubUri)
                    return;

                oldConnection = _connection;
                _hubUri = hubUri;
                _connection = BuildConnection(hubUri);
            }
        }
        finally
        {
            _lifecycleLock.Release();
        }

        if (oldConnection is not null)
            await oldConnection.DisposeAsync();
    }

    public Task<IReadOnlyList<OpenRoomItem>> GetOpenRoomsAsync(CancellationToken ct = default) =>
        Task.FromResult<IReadOnlyList<OpenRoomItem>>([]);

    public async Task<(bool Ok, string? RoomId, string? Error)> CreateRoomWithSettingsAsync(
        string playerName,
        LobbyCreateRoomForm settings,
        CancellationToken ct = default)
    {
        var validationError = settings.Validate();
        if (validationError is not null)
            return (false, null, validationError);

        try
        {
            var response = await CreateRoomAsync(playerName);
            return (true, ExtractRoomId(response), null);
        }
        catch (Exception ex)
        {
            return (false, null, ex.Message);
        }
    }

    async Task<string?> IGameHubLobbyClient.JoinRoomAsync(
    string roomId,
    string playerName,
    CancellationToken ct)
    {
        var normalizedRoomId = LobbyCreateRoomForm.NormalizeRoomId(roomId) ?? roomId.Trim().ToUpperInvariant();
        var response = await JoinRoomAsync(normalizedRoomId, playerName);

        var roomState = ReadObjectProperty(response.GetType(), response, "RoomState", "State", "Room") as RoomStateDto;
        if (roomState is not null)
            LastRoomState = roomState;

        var joinedRoomId = ExtractRoomId(response);
        return string.IsNullOrWhiteSpace(joinedRoomId)
            ? "Сервер не вернул идентификатор комнаты."
            : null;
    }

    private static string? ExtractRoomId(JoinRoomResponse? response)
    {
        if (response is null)
            return null;

        var type = response.GetType();
        var direct = ReadStringProperty(type, response, "RoomId", "RoomCode", "Code");
        if (!string.IsNullOrWhiteSpace(direct))
            return direct;

        var nested = ReadObjectProperty(type, response, "RoomState", "State", "Room");
        if (nested is not null)
        {
            var nestedId = ReadStringProperty(nested.GetType(), nested, "RoomId", "RoomCode", "Code", "Id");
            if (!string.IsNullOrWhiteSpace(nestedId))
                return nestedId;
        }

        return null;
    }

    private static object? ReadObjectProperty(Type type, object instance, params string[] names)
    {
        foreach (var name in names)
        {
            var prop = type.GetProperty(name, BindingFlags.Instance | BindingFlags.Public | BindingFlags.IgnoreCase);
            if (prop is not null)
                return prop.GetValue(instance);
        }

        return null;
    }

    private static string? ReadStringProperty(Type type, object instance, params string[] names) =>
        ReadObjectProperty(type, instance, names) as string;

    private void RegisterServerEvents(HubConnection connection)
    {
        connection.On<RoomStateDto>(nameof(IGameHubClient.RoomStateUpdated), state =>
        {
            LastRoomState = state;
            RunOnUiThread(() => RoomStateUpdated?.Invoke(state));
        });

        connection.On<string, int>(nameof(IGameHubClient.PlayerSolvedLevel), (playerName, levelId) =>
        {
            RunOnUiThread(() => PlayerSolvedLevel?.Invoke(playerName, levelId));
        });
    }

    private void RegisterLifecycleEvents(HubConnection connection)
    {
        connection.Reconnecting += _ =>
        {
            RunOnUiThread(() => ConnectionStatusChanged?.Invoke("Соединение потеряно. Переподключение..."));
            return Task.CompletedTask;
        };

        connection.Reconnected += _ =>
        {
            RunOnUiThread(() => ConnectionStatusChanged?.Invoke("Соединение восстановлено."));
            return Task.CompletedTask;
        };

        connection.Closed += error =>
        {
            var message = error is null ? "Отключено от сервера." : $"Соединение закрыто: {error.Message}";
            RunOnUiThread(() => ConnectionStatusChanged?.Invoke(message));
            return Task.CompletedTask;
        };
    }

    public async Task ConnectAsync(CancellationToken cancellationToken = default)
    {
        await _lifecycleLock.WaitAsync(cancellationToken);
        try
        {
            var connection = GetConnection();
            if (connection.State != HubConnectionState.Disconnected)
                return;

            await connection.StartAsync(cancellationToken);
            RunOnUiThread(() => ConnectionStatusChanged?.Invoke("Подключено к серверу."));
        }
        finally
        {
            _lifecycleLock.Release();
        }
    }

    public async Task DisconnectAsync()
    {
        await _lifecycleLock.WaitAsync();
        try
        {
            var connection = GetConnection();
            if (connection.State != HubConnectionState.Disconnected)
                await connection.StopAsync();
        }
        finally
        {
            _lifecycleLock.Release();
        }
    }

    public async Task<JoinRoomResponse> CreateRoomAsync(string playerName)
    {
        await ConnectAsync();
        return await GetConnection().InvokeAsync<JoinRoomResponse>(
            nameof(IGameHubServer.CreateRoom),
            playerName);
    }

    public async Task<JoinRoomResponse> JoinRoomAsync(string roomId, string playerName)
    {
        await ConnectAsync();
        return await GetConnection().InvokeAsync<JoinRoomResponse>(
            nameof(IGameHubServer.JoinRoom),
            roomId,
            playerName);
    }

    public async Task LeaveRoomAsync()
    {
        if (!IsConnected)
            return;

        await GetConnection().InvokeAsync(nameof(IGameHubServer.LeaveRoom));
    }

    public async Task<SubmissionResultDto> SubmitCodeAsync(string code)
    {
        await ConnectAsync();
        return await GetConnection().InvokeAsync<SubmissionResultDto>(
            nameof(IGameHubServer.SubmitCode),
            code);
    }

    private HubConnection GetConnection()
    {
        lock (_connectionLock)
            return _connection;
    }

    private static void RunOnUiThread(Action action)
    {
        var dispatcher = Application.Current?.Dispatcher;
        if (dispatcher is null || dispatcher.CheckAccess())
        {
            action();
            return;
        }

        if (!dispatcher.HasShutdownStarted && !dispatcher.HasShutdownFinished)
            dispatcher.Invoke(action);
    }

    public async ValueTask DisposeAsync()
    {
        await _lifecycleLock.WaitAsync();
        try
        {
            var connection = GetConnection();
            if (connection.State == HubConnectionState.Connected)
                await connection.StopAsync();

            await connection.DisposeAsync();
        }
        finally
        {
            _lifecycleLock.Release();
            _lifecycleLock.Dispose();
        }
    }
}
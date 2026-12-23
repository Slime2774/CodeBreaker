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
    private readonly Lock _stateLock = new();

    private HubConnection _connection;
    private Uri _hubUri;
    private RoomStateDto? _lastRoomState;
    private RoomStateV4Dto? _lastRoomStateV4;
    private LevelDto? _lastLevel;
    private string? _lastLevelRoomId;
    private int _disposed;

    public HubConnectionState State => GetConnection().State;
    public bool IsConnected => GetConnection().State == HubConnectionState.Connected;

    public RoomStateDto? LastRoomState
    {
        get
        {
            lock (_stateLock)
                return _lastRoomState;
        }
    }

    public RoomStateV4Dto? LastRoomStateV4
    {
        get
        {
            lock (_stateLock)
                return _lastRoomStateV4;
        }
    }

    public event Action<RoomStateDto>? RoomStateUpdated;
    public event Action<RoomStateV4Dto>? RoomStateV4Updated;
    public event Action<MatchTimerDto>? TimerTick;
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

    public RoomStateDto? GetRoomStateFor(string? roomId)
    {
        lock (_stateLock)
        {
            if (_lastRoomState is null)
                return null;

            if (string.IsNullOrWhiteSpace(roomId) ||
                string.Equals(_lastRoomState.RoomId, roomId, StringComparison.OrdinalIgnoreCase))
            {
                return _lastRoomState;
            }

            return null;
        }
    }

    public LevelDto? GetInitialLevelFor(string? roomId)
    {
        lock (_stateLock)
        {
            if (_lastLevel is null)
                return null;

            if (string.IsNullOrWhiteSpace(roomId) ||
                string.Equals(_lastLevelRoomId, roomId, StringComparison.OrdinalIgnoreCase))
            {
                return _lastLevel;
            }

            return null;
        }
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

            ClearRoomCache();
        }
        finally
        {
            _lifecycleLock.Release();
        }

        if (oldConnection is not null)
            await oldConnection.DisposeAsync();
    }

    public async Task<IReadOnlyList<OpenRoomItem>> GetOpenRoomsAsync(CancellationToken ct = default)
    {
        await ConnectAsync(ct);
        var rooms = await GetConnection().InvokeAsync<List<OpenRoomDto>>(
            nameof(IGameHubServer.GetOpenRooms),
            ct);

        if (rooms is null || rooms.Count == 0)
            return [];

        return rooms
            .Select(r => new OpenRoomItem(
                RoomId: r.RoomId,
                GameMode: r.Mode.ToString(),
                Difficulty: r.Difficulty,
                PlayersCount: r.PlayersCount,
                MaxPlayers: r.MaxPlayers,
                Status: r.Status))
            .ToList();
    }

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
            await ConnectAsync(ct);
            var roomSettings = ToRoomSettingsDto(settings);
            var response = await GetConnection().InvokeAsync<JoinRoomResponse>(
                nameof(IGameHubServer.CreateRoomWithSettings),
                playerName,
                roomSettings,
                ct);

            if (!response.Success)
                return (false, null, response.ErrorMessage ?? "Не удалось создать комнату.");

            if (response.RoomState is null || string.IsNullOrWhiteSpace(response.RoomState.RoomId))
                return (false, null, "Сервер не вернул состояние созданной комнаты.");

            RememberJoinResponse(response);
            return (true, response.RoomState.RoomId, null);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            return (false, null, ex.Message);
        }
    }

    async Task<string?> IGameHubLobbyClient.JoinRoomAsync(
        string roomId,
        string playerName,
        CancellationToken ct)
    {
        var normalizedRoomId = LobbyCreateRoomForm.NormalizeRoomId(roomId)
                               ?? roomId.Trim().ToUpperInvariant();

        await ConnectAsync(ct);
        var response = await GetConnection().InvokeAsync<JoinRoomResponse>(
            nameof(IGameHubServer.JoinRoom),
            normalizedRoomId,
            playerName,
            ct);

        if (!response.Success)
            return response.ErrorMessage ?? "Не удалось войти в комнату.";

        if (response.RoomState is null || string.IsNullOrWhiteSpace(response.RoomState.RoomId))
            return "Сервер не вернул состояние комнаты.";

        RememberJoinResponse(response);
        return null;
    }

    private static RoomSettingsDto ToRoomSettingsDto(LobbyCreateRoomForm form)
    {
        var mode = Enum.TryParse<GameMode>(form.GameMode, ignoreCase: true, out var parsedMode)
            ? parsedMode
            : GameMode.Race;

        var bracketMode = Enum.TryParse<BracketMode>(form.BracketMode, ignoreCase: true, out var parsedBracket)
            ? parsedBracket
            : BracketMode.PowerOfTwoOnly;

        return new RoomSettingsDto(
            Mode: mode,
            Difficulty: string.IsNullOrWhiteSpace(form.Difficulty) ? "Mix" : form.Difficulty.Trim(),
            LevelCount: form.LevelCount,
            DurationSec: form.DurationMinutes * 60,
            AllowViewOpponentCode: form.AllowViewOpponentCode,
            EnableFreeze: form.EnableFreeze,
            BracketMode: bracketMode);
    }

    private void RememberRoomState(RoomStateDto state)
    {
        lock (_stateLock)
        {
            _lastRoomState = state;
            if (!string.Equals(_lastLevelRoomId, state.RoomId, StringComparison.OrdinalIgnoreCase))
            {
                _lastLevel = null;
                _lastLevelRoomId = null;
            }
        }
    }

    private void RememberRoomStateV4(RoomStateV4Dto state)
    {
        lock (_stateLock)
            _lastRoomStateV4 = state;
    }

    private void RememberJoinResponse(JoinRoomResponse response)
    {
        if (!response.Success || response.RoomState is null)
            return;

        lock (_stateLock)
        {
            _lastRoomState = response.RoomState;
            _lastLevel = response.CurrentLevel;
            _lastLevelRoomId = response.RoomState.RoomId;
        }
    }

    private void ClearRoomCache()
    {
        lock (_stateLock)
        {
            _lastRoomState = null;
            _lastRoomStateV4 = null;
            _lastLevel = null;
            _lastLevelRoomId = null;
        }
    }

    private void RegisterServerEvents(HubConnection connection)
    {
        connection.On<RoomStateDto>(nameof(IGameHubClient.RoomStateUpdated), state =>
        {
            if (!ReferenceEquals(GetConnection(), connection))
                return;

            RememberRoomState(state);
            RunOnUiThread(() => RoomStateUpdated?.Invoke(state));
        });

        connection.On<RoomStateV4Dto>(nameof(IGameHubClient.RoomStateV4Updated), state =>
        {
            if (!ReferenceEquals(GetConnection(), connection))
                return;

            RememberRoomStateV4(state);
            RunOnUiThread(() => RoomStateV4Updated?.Invoke(state));
        });

        connection.On<MatchTimerDto>(nameof(IGameHubClient.TimerTick), timer =>
        {
            if (!ReferenceEquals(GetConnection(), connection))
                return;

            RunOnUiThread(() => TimerTick?.Invoke(timer));
        });

        connection.On<string, int>(nameof(IGameHubClient.PlayerSolvedLevel), (playerName, levelId) =>
        {
            if (!ReferenceEquals(GetConnection(), connection))
                return;

            RunOnUiThread(() => PlayerSolvedLevel?.Invoke(playerName, levelId));
        });
    }

    private void RegisterLifecycleEvents(HubConnection connection)
    {
        connection.Reconnecting += _ =>
        {
            if (!ReferenceEquals(GetConnection(), connection))
                return Task.CompletedTask;

            RunOnUiThread(() => ConnectionStatusChanged?.Invoke("Соединение потеряно. Переподключение..."));
            return Task.CompletedTask;
        };

        connection.Reconnected += _ =>
        {
            if (!ReferenceEquals(GetConnection(), connection))
                return Task.CompletedTask;

            RunOnUiThread(() => ConnectionStatusChanged?.Invoke("Соединение восстановлено."));
            return Task.CompletedTask;
        };

        connection.Closed += error =>
        {
            if (!ReferenceEquals(GetConnection(), connection))
                return Task.CompletedTask;

            ClearRoomCache();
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

            ClearRoomCache();
        }
        finally
        {
            _lifecycleLock.Release();
        }
    }

    public async Task<JoinRoomResponse> CreateRoomAsync(string playerName)
    {
        await ConnectAsync();
        var response = await GetConnection().InvokeAsync<JoinRoomResponse>(
            nameof(IGameHubServer.CreateRoom),
            playerName);

        RememberJoinResponse(response);
        return response;
    }

    public async Task<JoinRoomResponse> JoinRoomAsync(string roomId, string playerName)
    {
        await ConnectAsync();
        var response = await GetConnection().InvokeAsync<JoinRoomResponse>(
            nameof(IGameHubServer.JoinRoom),
            roomId,
            playerName);

        RememberJoinResponse(response);
        return response;
    }

    public async Task StartMatchAsync(string roomId, CancellationToken cancellationToken = default)
    {
        await ConnectAsync(cancellationToken);
        await GetConnection().InvokeAsync(nameof(IGameHubServer.StartMatch), roomId, cancellationToken);
    }

    public async Task LeaveRoomAsync()
    {
        if (!IsConnected)
            return;

        await GetConnection().InvokeAsync(nameof(IGameHubServer.LeaveRoom));
        ClearRoomCache();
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
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
            return;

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
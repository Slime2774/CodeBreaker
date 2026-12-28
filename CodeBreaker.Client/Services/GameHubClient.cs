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

    private int _disposed;
    public HubConnectionState State => GetConnection().State;
    public bool IsConnected => State == HubConnectionState.Connected;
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
            .WithAutomaticReconnect([TimeSpan.Zero, TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(5),
                TimeSpan.FromSeconds(7), TimeSpan.FromSeconds(8)])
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
                ClearRoomCache();
            }
        }
        finally
        {
            _lifecycleLock.Release();
        }

        if (oldConnection is not null)
            await oldConnection.DisposeAsync();
    }

    public string Name { get; private set; } = "";
    public LevelDto? Level { get; private set; }
    public RoomStateV4Dto? Snapshot { get; private set; }
    private readonly ReturnTickets tickets = new();
    private string? resumeToken;
    private string? levelRoomId;

    public RoomStateDto? GetRoomStateFor(string roomId) =>
        LastRoomState is { } state && state.RoomId == roomId ? state : null;

    public LevelDto? GetInitialLevelFor(string roomId) =>
        levelRoomId == roomId ? Level : null;
    public event Action<RoomStateV4Dto>? Updated;
    public event Action<MatchTimerDto>? Tick;

    public bool ReturnUnavailable { get; private set; }

    public async Task<IReadOnlyList<OpenRoomItem>> GetOpenRoomsAsync(string playerName, CancellationToken ct = default)
    {
        await ConnectAsync(ct);
        var rooms = await GetConnection().InvokeAsync<OpenRoomDto[]>("GetOpenRooms", ct);
        var saved = tickets.Read(_hubUri, playerName);
        OpenRoomDto[] returning = [];
        try
        {
            // Probe even on first login so an outdated host is visible before a match starts.
            returning = await GetConnection().InvokeAsync<OpenRoomDto[]>(
                nameof(IGameHubServer.GetReturnRooms), saved, ct);
            ReturnUnavailable = false;
        }
        catch (Microsoft.AspNetCore.SignalR.HubException)
        {
            ReturnUnavailable = true;
        }
        return returning.Concat(rooms).Select(r => new OpenRoomItem(r.RoomId, r.Mode.Russian(), r.Difficulty,
            r.PlayersCount, r.MaxPlayers, r.ReturnSeconds.HasValue ? "Можно вернуться" : "Ожидание",
            r.ReturnSeconds is int seconds ? DateTimeOffset.UtcNow.AddSeconds(seconds) : null)).ToArray();
    }

    private string? Remember(JoinRoomResponse response, string name)
    {
        if (!response.Success || response.RoomState == null)
            return response.ErrorMessage ?? "Ошибка входа.";
        Name = name;
        LastRoomState = response.RoomState;
        Level = response.CurrentLevel;
        levelRoomId = response.RoomState.RoomId;
        resumeToken = response.ResumeToken;
        if (resumeToken != null) tickets.Save(_hubUri, name, levelRoomId, resumeToken);
        return null;
    }

    public async Task<(bool Ok, string? RoomId, string? Error)> CreateRoomWithSettingsAsync(
        string playerName, LobbyCreateRoomForm form, CancellationToken ct = default)
    {
        if (form.Validate() is { } validation) return (false, null, validation);
        await ConnectAsync(ct);
        var settings = new RoomSettingsDto(Enum.GetValues<GameMode>().Single(m => m.Russian() == form.GameMode), form.Difficulty,
            form.LevelCount, form.DurationMinutes * 60, form.AllowViewOpponentCode,
            form.EnableFreeze, form.BracketMode == "Любое чётное число" ? BracketMode.AnyEven : BracketMode.PowerOfTwoOnly,
            Unlimited: form.GameMode == "Гонка" && form.DurationMinutes == 0);
        var result = await GetConnection().InvokeAsync<JoinRoomResponse>("CreateRoomWithSettings", playerName, settings, ct);
        var error = Remember(result, playerName);
        return (error == null, result.RoomState?.RoomId, error);
    }

    async Task<string?> IGameHubLobbyClient.JoinRoomAsync(string roomId, string playerName, CancellationToken ct)
    {
        var result = await JoinRoomAsync(roomId, playerName, ct);
        return result.Success ? null : result.ErrorMessage ?? "Ошибка входа.";
    }

    public Task StartAsync(string room) => GetConnection().InvokeAsync("StartMatch", room);
    public Task<SubmissionResultDto> CustomAsync(string code, string input) =>
        GetConnection().InvokeAsync<SubmissionResultDto>("RunCustom", code, input);
    public Task<SubmissionResultDto> SamplesAsync(string code) =>
        GetConnection().InvokeAsync<SubmissionResultDto>("RunSamples", code);
    public Task<LevelDto> SelectTaskAsync(int match, int fromId, int position) =>
        GetConnection().InvokeAsync<LevelDto>("SelectTask", match, fromId, position);

    public Task<LevelDto?> CurrentAsync() => GetConnection().InvokeAsync<LevelDto?>("GetCurrentLevel");
    public Task<SolutionDto[]> SolutionsAsync(int level) => GetConnection().InvokeAsync<SolutionDto[]>("GetOpponentSolutions", level);
    public Task<LeaderDto[]> LeadersAsync() => GetConnection().InvokeAsync<LeaderDto[]>("GetLeaderboard");
    public Task<HistoryDto[]> HistoryAsync(string name) => GetConnection().InvokeAsync<HistoryDto[]>("GetMatchHistory", name);
    public Task<int[]> SolvedAsync(string name) => GetConnection().InvokeAsync<int[]>("GetSolvedLevels", name);

    private void RegisterServerEvents(HubConnection connection)
    {
        connection.On<RoomStateV4Dto>("RoomStateV4Updated", state => RunOnUiThread(() =>
        {
            Snapshot = state;
            Updated?.Invoke(state);
        }));
        connection.On<MatchTimerDto>("TimerTick", timer => RunOnUiThread(() => Tick?.Invoke(timer)));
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

        connection.Reconnected += async _ =>
        {
            try
            {
                if (LastRoomState != null && resumeToken != null)
                {
                    var response = await connection.InvokeAsync<JoinRoomResponse>("ResumeRoom", LastRoomState.RoomId, resumeToken);
                    if (Remember(response, Name) is { } error) throw new InvalidOperationException(error);
                }
                RunOnUiThread(() => ConnectionStatusChanged?.Invoke("Соединение восстановлено."));
            }
            catch (Exception ex) { RunOnUiThread(() => ConnectionStatusChanged?.Invoke(ex.Message)); }
        };

        connection.Closed += error =>
        {
            if (connection != GetConnection()) return Task.CompletedTask;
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
            nameof(IGameHubServer.CreateRoom), playerName);
        Remember(response, playerName);
        return response;
    }

    public async Task<JoinRoomResponse> JoinRoomAsync(string roomId, string playerName, CancellationToken ct = default)
    {
        await ConnectAsync(ct);
        var connection = GetConnection();
        roomId = roomId.Trim().ToUpperInvariant();
        JoinRoomResponse? resume = null;
        if (!ReturnUnavailable && tickets.Read(_hubUri, playerName).TryGetValue(roomId, out var token))
            resume = await connection.InvokeAsync<JoinRoomResponse>(nameof(IGameHubServer.ResumeRoom), roomId, token, ct);

        // A previous visit to a waiting room can also leave a cached ticket.
        var result = resume is { Success: true } ? resume :
            await connection.InvokeAsync<JoinRoomResponse>(nameof(IGameHubServer.JoinRoom), roomId, playerName, ct);
        if (!result.Success) return resume ?? result;
        Remember(result, playerName);
        return result;
    }

    private void ClearRoomCache()
    {
        resumeToken = null;
        LastRoomState = null;
        Snapshot = null;
        Level = null;
        levelRoomId = null;
    }

    public async Task LeaveRoomAsync()
    {
        try
        {
            if (IsConnected)
                await GetConnection().InvokeAsync(nameof(IGameHubServer.LeaveRoom));
        }
        finally { ClearRoomCache(); }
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
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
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

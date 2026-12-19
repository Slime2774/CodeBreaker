using System.Windows;
using CodeBreaker.Shared.Contracts;
using CodeBreaker.Shared.Models;
using Microsoft.AspNetCore.SignalR.Client;

namespace CodeBreaker.Client.Services;

public sealed class GameHubClient : IAsyncDisposable
{
    private readonly HubConnection _connection;

    public HubConnectionState State => _connection.State;
    public bool IsConnected => _connection.State == HubConnectionState.Connected;

    public event Action<RoomStateDto>? RoomStateUpdated;
    public event Action<string, int>? PlayerSolvedLevel;
    public event Action<string>? ConnectionStatusChanged;

    public GameHubClient(string hubUrl = "http://localhost:5000/gamehub")
    {
        _connection = new HubConnectionBuilder()
            .WithUrl(hubUrl)
            .WithAutomaticReconnect()
            .Build();

        RegisterServerEvents();
        RegisterLifecycleEvents();
    }

    private void RegisterServerEvents()
    {
        _connection.On<RoomStateDto>(nameof(IGameHubClient.RoomStateUpdated), state =>
        {
            RunOnUiThread(() => RoomStateUpdated?.Invoke(state));
        });

        _connection.On<string, int>(nameof(IGameHubClient.PlayerSolvedLevel), (playerName, levelId) =>
        {
            RunOnUiThread(() => PlayerSolvedLevel?.Invoke(playerName, levelId));
        });
    }

    private void RegisterLifecycleEvents()
    {
        _connection.Reconnecting += error =>
        {
            RunOnUiThread(() => ConnectionStatusChanged?.Invoke("Соединение потеряно. Переподключение..."));
            return Task.CompletedTask;
        };

        _connection.Reconnected += connectionId =>
        {
            RunOnUiThread(() => ConnectionStatusChanged?.Invoke("Соединение восстановлено."));
            return Task.CompletedTask;
        };

        _connection.Closed += error =>
        {
            var message = error is null ? "Отключено от сервера." : $"Соединение закрыто: {error.Message}";
            RunOnUiThread(() => ConnectionStatusChanged?.Invoke(message));
            return Task.CompletedTask;
        };
    }

    public async Task ConnectAsync(CancellationToken cancellationToken = default)
    {
        if (_connection.State != HubConnectionState.Disconnected)
            return;

        await _connection.StartAsync(cancellationToken);
        RunOnUiThread(() => ConnectionStatusChanged?.Invoke("Подключено к серверу."));
    }

    public async Task DisconnectAsync()
    {
        if (_connection.State != HubConnectionState.Disconnected)
            await _connection.StopAsync();
    }

    public async Task<JoinRoomResponse> CreateRoomAsync(string playerName)
    {
        await ConnectAsync();
        return await _connection.InvokeAsync<JoinRoomResponse>(
            nameof(IGameHubServer.CreateRoom),
            playerName);
    }

    public async Task<JoinRoomResponse> JoinRoomAsync(string roomId, string playerName)
    {
        await ConnectAsync();
        return await _connection.InvokeAsync<JoinRoomResponse>(
            nameof(IGameHubServer.JoinRoom),
            roomId,
            playerName);
    }

    public async Task LeaveRoomAsync()
    {
        if (!IsConnected)
            return;

        await _connection.InvokeAsync(nameof(IGameHubServer.LeaveRoom));
    }

    public async Task<SubmissionResultDto> SubmitCodeAsync(string code)
    {
        await ConnectAsync();
        return await _connection.InvokeAsync<SubmissionResultDto>(
            nameof(IGameHubServer.SubmitCode),
            code);
    }

    private static void RunOnUiThread(Action action)
    {
        var dispatcher = Application.Current?.Dispatcher;
        if (dispatcher is null || dispatcher.CheckAccess())
        {
            action();
            return;
        }

        dispatcher.Invoke(action);
    }

    public async ValueTask DisposeAsync()
    {
        await _connection.DisposeAsync();
    }
}
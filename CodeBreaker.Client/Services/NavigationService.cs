using System.Windows;
using CodeBreaker.Client.Lobby;
using CodeBreaker.Client.Views;
using CodeBreaker.Shared.Models;

namespace CodeBreaker.Client.Services;

public interface IGameHubLobbyClient
{
    Task ConfigureEndpointAsync(Uri hubUri, CancellationToken ct = default);
    Task<IReadOnlyList<OpenRoomItem>> GetOpenRoomsAsync(CancellationToken ct = default);
    Task<(bool Ok, string? RoomId, string? Error)> CreateRoomWithSettingsAsync(
        string playerName,
        LobbyCreateRoomForm settings,
        CancellationToken ct = default);
    Task<string?> JoinRoomAsync(string roomId, string playerName, CancellationToken ct = default);
}

public sealed class NavigationService : INavigationService
{
    private readonly IGameHubLobbyClient _hubClient;
    private readonly ServerHealthChecker _healthChecker;

    public NavigationService(IGameHubLobbyClient hubClient, ServerHealthChecker? healthChecker = null)
    {
        _hubClient = hubClient;
        _healthChecker = healthChecker ?? new ServerHealthChecker();
    }

    public async Task<(bool Ok, Uri? HubUri, string Error)> ValidateAndConnectAsync(
        string rawServerAddress,
        string nickname,
        CancellationToken ct = default)
    {
        var nickError = ServerEndpointValidator.ValidateNickname(nickname);
        if (!string.IsNullOrEmpty(nickError))
            return (false, null, nickError);

        var endpoint = ServerEndpointValidator.ValidateAndNormalize(rawServerAddress);
        if (!endpoint.IsValid || endpoint.HubUri is null || endpoint.HealthUri is null)
            return (false, null, endpoint.ErrorMessage ?? "Некорректный адрес сервера.");

        var reachability = await _healthChecker.CheckAsync(endpoint.HubUri, endpoint.HealthUri, ct);
        if (!reachability.IsReachable)
            return (false, null, reachability.UserMessage);

        await _hubClient.ConfigureEndpointAsync(endpoint.HubUri, ct);
        return (true, endpoint.HubUri, string.Empty);
    }

    public void ShowLoginWindow()
    {
        if (_hubClient is not GameHubClient concreteClient)
            throw new InvalidOperationException("Для LoginWindow требуется экземпляр GameHubClient.");

        var login = new LoginWindow(concreteClient, this)
        {
            WindowStartupLocation = WindowStartupLocation.CenterScreen
        };

        Application.Current.MainWindow = login;
        login.Show();
    }

    public void ShowRoomWindow(RoomStateDto initialRoomState, LevelDto? initialLevel = null)
    {
        if (_hubClient is not GameHubClient concreteClient)
            throw new InvalidOperationException("Для RoomWindow требуется экземпляр GameHubClient.");

        // Если у RoomWindow другой конструктор — поправь аргументы в этой строке
        var room = new RoomWindow(concreteClient, this, initialRoomState, initialLevel);
        Application.Current.MainWindow = room;
        room.Show();
    }

    public LobbyWindow ShowLobbyWindow(string playerName, Window? owner = null)
    {
        var lobby = new LobbyWindow(playerName)
        {
            Owner = owner,
            WindowStartupLocation = WindowStartupLocation.CenterScreen
        };

        lobby.RefreshRoomsRequested += () => _hubClient.GetOpenRoomsAsync();
        lobby.JoinRoomRequested += roomId => _hubClient.JoinRoomAsync(roomId, lobby.PlayerName);
        lobby.CreateRoomRequested += form =>
            _hubClient.CreateRoomWithSettingsAsync(lobby.PlayerName, form);

        var enteredRoom = lobby.ShowDialog() == true;
        if (enteredRoom && _hubClient is GameHubClient concrete && concrete.LastRoomState is not null)
        {
            ShowRoomWindow(concrete.LastRoomState);
        }

        return lobby;
    }
}
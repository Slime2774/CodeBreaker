using System.Windows;
using CodeBreaker.Client.Lobby;
using CodeBreaker.Client.Views;
using CodeBreaker.Shared.Models;

namespace CodeBreaker.Client.Services;

public interface IGameHubLobbyClient
{
    Task ConfigureEndpointAsync(Uri hubUri, CancellationToken ct = default);
    Task<IReadOnlyList<OpenRoomItem>> GetOpenRoomsAsync(string playerName, CancellationToken ct = default);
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
    public string CurrentPlayerName { get; private set; } = "Player";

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

    public LobbyWindow ShowLobbyWindow(string playerName, Window? owner = null)
    {
        var effectiveName = string.IsNullOrWhiteSpace(playerName)
            ? CurrentPlayerName
            : playerName.Trim();
        CurrentPlayerName = effectiveName;

        var lobby = new LobbyWindow(effectiveName)
        {
            Owner = owner,
            WindowStartupLocation = WindowStartupLocation.CenterScreen
        };

        var isTransitioning = false;

        lobby.RefreshRoomsRequested += async () =>
        {
            var rooms = await _hubClient.GetOpenRoomsAsync(lobby.PlayerName);
            lobby.ShowServerWarning(_hubClient is GameHubClient { ReturnUnavailable: true });
            return rooms;
        };
        lobby.JoinRoomRequested += roomId =>
        {
            CurrentPlayerName = lobby.PlayerName;
            return _hubClient.JoinRoomAsync(roomId, lobby.PlayerName);
        };
        lobby.CreateRoomRequested += form =>
        {
            CurrentPlayerName = lobby.PlayerName;
            return _hubClient.CreateRoomWithSettingsAsync(lobby.PlayerName, form);
        };

        if (_hubClient is GameHubClient client)
            lobby.OpenLeaderboardRequested += () => new LeaderboardWindow(client, lobby.PlayerName) { Owner = lobby }.ShowDialog();

        lobby.RoomEntered += args =>
        {
            if (isTransitioning)
                return;

            isTransitioning = true;
            CurrentPlayerName = lobby.PlayerName;

            var concrete = _hubClient as GameHubClient;
            var state = concrete?.GetRoomStateFor(args.RoomId);
            var initialLevel = concrete?.GetInitialLevelFor(args.RoomId);

            ShowRoomWindow(state, args.RoomId, args.CreatedRoomForm, initialLevel);
            lobby.Close();
        };

        if (Application.Current is not null)
            Application.Current.MainWindow = lobby;

        lobby.Show();
        return lobby;
    }

    public void ShowRoomWindow(
        RoomStateDto? initialRoomState,
        string? roomId = null,
        LobbyCreateRoomForm? createdRoomForm = null,
        LevelDto? initialLevel = null)
    {
        if (_hubClient is not GameHubClient hubClient)
            throw new InvalidOperationException("GameHubClient не инициализирован для открытия RoomWindow.");

        var effectiveRoomId = !string.IsNullOrWhiteSpace(roomId)
            ? roomId
            : initialRoomState?.RoomId ?? string.Empty;

        var roomState = initialRoomState ?? new RoomStateDto(
            effectiveRoomId,
            createdRoomForm?.LevelCount ?? 1,
            Array.Empty<PlayerDto>());

        var roomWindow = new RoomWindow(hubClient, this, roomState, initialLevel ?? hubClient.GetInitialLevelFor(effectiveRoomId))
        {
            WindowStartupLocation = WindowStartupLocation.CenterScreen
        };

        if (!string.IsNullOrWhiteSpace(effectiveRoomId))
            roomWindow.Title = $"CodeBreaker — Комната {effectiveRoomId}";

        if (Application.Current is not null)
            Application.Current.MainWindow = roomWindow;

        roomWindow.Show();
    }
}

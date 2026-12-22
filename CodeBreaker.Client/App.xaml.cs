using System.Windows;
using CodeBreaker.Client.Services;

namespace CodeBreaker.Client;

public partial class App : Application
{
    public GameHubClient? HubClient { get; private set; }
    public NavigationService? Navigation { get; private set; }

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        var hubClient = new GameHubClient();
        var healthChecker = new ServerHealthChecker();
        var navigation = new NavigationService(hubClient, healthChecker);

        HubClient = hubClient;
        Navigation = navigation;

        // Вход через LoginWindow удалён: запуск идёт в LobbyWindow через NavigationService,
        // а RoomEntered внутри ShowLobbyWindow открывает RoomWindow и закрывает лобби.
        MainWindow = navigation.ShowLobbyWindow(playerName: "Player");
    }

    protected override async void OnExit(ExitEventArgs e)
    {
        if (HubClient is object client)
        {
            if (client is IAsyncDisposable asyncDisposable)
                await asyncDisposable.DisposeAsync();
            else if (client is IDisposable disposable)
                disposable.Dispose();
        }

        base.OnExit(e);
    }
}
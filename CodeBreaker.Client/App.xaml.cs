using System.Windows;
using CodeBreaker.Client.Services;

namespace CodeBreaker.Client;

public partial class App : Application
{
    public GameHubClient HubClient { get; private set; } = null!;
    public INavigationService Navigation { get; private set; } = null!;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        ShutdownMode = ShutdownMode.OnMainWindowClose;

        HubClient = new GameHubClient("http://localhost:5000/gamehub");
        Navigation = new NavigationService(HubClient);

        var savedNickname = PlayerProfileStore.LoadNickname("Player");
        MainWindow = Navigation.ShowLobbyWindow(playerName: savedNickname);
    }

    protected override async void OnExit(ExitEventArgs e)
    {
        if (HubClient is not null)
            await HubClient.DisposeAsync();

        base.OnExit(e);
    }
}
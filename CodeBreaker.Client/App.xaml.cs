using System.Windows;
using CodeBreaker.Client.Services;

namespace CodeBreaker.Client;

public partial class App : Application
{
    public NavigationService? Navigation { get; private set; }

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        ShutdownMode = ShutdownMode.OnExplicitShutdown;

        var hubClient = new GameHubClient();
        Navigation = new NavigationService(hubClient, new ServerHealthChecker());
        Navigation.ShowLobbyWindow("Player");

        if (MainWindow is not null)
            ShutdownMode = ShutdownMode.OnMainWindowClose;
        else
            Shutdown();
    }
}
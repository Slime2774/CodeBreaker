using System.Windows;
using CodeBreaker.Client.Services;

namespace CodeBreaker.Client;

public partial class App : Application
{
    private GameHubClient? _hubClient;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        _hubClient = new GameHubClient("http://localhost:5000/gamehub");
        var navigationService = new NavigationService(_hubClient);

        navigationService.ShowLoginWindow();
    }

    protected override async void OnExit(ExitEventArgs e)
    {
        if (_hubClient is not null)
            await _hubClient.DisposeAsync();

        base.OnExit(e);
    }
}
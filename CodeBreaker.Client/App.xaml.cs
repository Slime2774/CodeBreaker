using System.Windows;
using CodeBreaker.Client.Services;

namespace CodeBreaker.Client;

public partial class App : Application
{
    public NavigationService? Navigation { get; private set; }

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        // Ожидается, что GameHubClient реализует IGameHubLobbyClient и создаётся без зашитого URL
        IGameHubLobbyClient hubClient = CreateHubClient();
        Navigation = new NavigationService(hubClient, new ServerHealthChecker());
    }

    private static IGameHubLobbyClient CreateHubClient() =>
        throw new NotImplementedException("Подключите ваш экземпляр GameHubClient из DI/контекста клиента.");
}
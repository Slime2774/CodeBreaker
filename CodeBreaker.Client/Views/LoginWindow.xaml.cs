using System.Windows;
using CodeBreaker.Client.Services;
using CodeBreaker.Shared.Models;

namespace CodeBreaker.Client.Views;

public partial class LoginWindow : Window
{
    private readonly NavigationService navigation;
    private readonly GameHubClient client;

    public LoginWindow(NavigationService navigation, GameHubClient client)
    {
        InitializeComponent();
        this.navigation = navigation;
        this.client = client;
        BuildInfo.Text = $"Клиент v{MatchReturn.Version}   ·   Возврат в матч за {MatchReturn.Seconds} с";
        Nickname.Focus();
    }

    private async void Login(object sender, RoutedEventArgs e)
    {
        Connect.IsEnabled = Nickname.IsEnabled = Address.IsEnabled = false;
        Error.Text = "Подключение…";
        try
        {
            var result = await navigation.ValidateAndConnectAsync(Address.Text, Nickname.Text);
            if (!result.Ok) { Error.Text = result.Error; return; }
            await client.ConnectAsync();
            navigation.ShowLobbyWindow(Nickname.Text.Trim());
            Close();
        }
        catch (Exception ex) { Error.Text = ex.Message; }
        finally { Connect.IsEnabled = Nickname.IsEnabled = Address.IsEnabled = true; }
    }
}

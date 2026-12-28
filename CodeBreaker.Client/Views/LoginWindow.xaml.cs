using System.IO;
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
        try
        {
            if (File.Exists(AddressPath) && PublicAddress(File.ReadAllText(AddressPath)) is string saved)
                Address.Text = saved;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        Nickname.Focus();
    }

    private static readonly string AddressPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "CodeBreaker", "server.txt");

    private static string? PublicAddress(string value) =>
        Uri.TryCreate(value.Trim(), UriKind.Absolute, out var uri) &&
        uri.Scheme is "http" or "https" or "ws" or "wss" && uri.UserInfo.Length == 0 &&
        uri.Query.Length == 0 && uri.Fragment.Length == 0 ? uri.GetLeftPart(UriPartial.Path).TrimEnd('/') : null;

    private void RememberServer()
    {
        if (PublicAddress(Address.Text) is not string server) return;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(AddressPath)!);
            File.WriteAllText(AddressPath, server);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    private bool teacher;
    private string playerName = "";

    private void ToggleTeacher(object sender, RoutedEventArgs e)
    {
        if (teacher == (sender == SwitchMode)) return;
        if (!teacher) playerName = Nickname.Text;
        teacher = !teacher;
        TeacherFields.Visibility = teacher ? Visibility.Visible : Visibility.Collapsed;
        UserLabel.Text = teacher ? "Логин преподавателя" : "Имя игрока";
        Connect.Content = teacher ? "Открыть банк задач" : "Войти в лобби";
        (SwitchMode.Background, PlayerRole.Background) = (PlayerRole.Background, SwitchMode.Background);
        Nickname.MaxLength = teacher ? 64 : 24;
        Nickname.Text = teacher ? "" : playerName;
        Secret.Clear();
        Error.Text = "";
        Nickname.Focus();
    }

    private async void Login(object sender, RoutedEventArgs e)
    {
        Roles.IsEnabled = Secret.IsEnabled = Connect.IsEnabled = Nickname.IsEnabled = Address.IsEnabled = false;
        Error.Text = "Подключение…";
        try
        {
            if (teacher)
            {
                using var session = new TeacherClient(Address.Text);
                var snapshot = await session.LoginAsync(Nickname.Text.Trim(), Secret.Password);
                if (!IsLoaded) return;
                RememberServer();
                Secret.Clear();
                Error.Text = "";
                new CodeBreaker.Admin.MainWindow(snapshot, session.Address, session.ChangeAsync)
                    { Owner = this }.ShowDialog();
                return;
            }
            var result = await navigation.ValidateAndConnectAsync(Address.Text, Nickname.Text);
            if (!result.Ok) { Error.Text = result.Error; return; }
            await client.ConnectAsync();
            RememberServer();
            navigation.ShowLobbyWindow(Nickname.Text.Trim());
            Close();
        }
        catch (Exception ex) { Error.Text = ex.Message; }
        finally { Secret.Clear(); Roles.IsEnabled = Secret.IsEnabled = Connect.IsEnabled = Nickname.IsEnabled = Address.IsEnabled = true; }
    }
}

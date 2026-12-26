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

    private bool teacher;
    private string playerName = "";

    private void ToggleTeacher(object sender, RoutedEventArgs e)
    {
        if (!teacher) playerName = Nickname.Text;
        teacher = !teacher;
        TeacherFields.Visibility = teacher ? Visibility.Visible : Visibility.Collapsed;
        UserLabel.Text = teacher ? "Логин преподавателя" : "Имя игрока";
        Connect.Content = teacher ? "Открыть банк задач" : "Войти в лобби";
        SwitchMode.Content = teacher ? "Вернуться ко входу игрока" : "Войти как преподаватель";
        Nickname.MaxLength = teacher ? 64 : 24;
        Nickname.Text = teacher ? "" : playerName;
        Secret.Clear();
        Error.Text = "";
        Nickname.Focus();
    }

    private async void Login(object sender, RoutedEventArgs e)
    {
        SwitchMode.IsEnabled = Secret.IsEnabled = Connect.IsEnabled = Nickname.IsEnabled = Address.IsEnabled = false;
        Error.Text = "Подключение…";
        try
        {
            if (teacher)
            {
                using var session = new TeacherClient(Address.Text);
                var snapshot = await session.LoginAsync(Nickname.Text.Trim(), Secret.Password);
                if (!IsLoaded) return;
                Secret.Clear();
                Error.Text = "";
                new CodeBreaker.Admin.MainWindow(snapshot, session.Address, session.ChangeAsync)
                    { Owner = this }.ShowDialog();
                return;
            }
            var result = await navigation.ValidateAndConnectAsync(Address.Text, Nickname.Text);
            if (!result.Ok) { Error.Text = result.Error; return; }
            await client.ConnectAsync();
            navigation.ShowLobbyWindow(Nickname.Text.Trim());
            Close();
        }
        catch (Exception ex) { Error.Text = ex.Message; }
        finally { Secret.Clear(); SwitchMode.IsEnabled = Secret.IsEnabled = Connect.IsEnabled = Nickname.IsEnabled = Address.IsEnabled = true; }
    }
}

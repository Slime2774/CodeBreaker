using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using CodeBreaker.Server.Models;

namespace CodeBreaker.Client.Services;

public sealed class TeacherClient : IDisposable
{
    private readonly HttpClient http;
    public string Address => http.BaseAddress!.GetLeftPart(UriPartial.Authority);

    public TeacherClient(string address)
    {
        var endpoint = ServerEndpointValidator.ValidateAndNormalize(address);
        if (endpoint.HealthUri is not { } uri || uri.UserInfo != "")
            throw new ArgumentException("Проверьте адрес сервера.");
        if (uri.Scheme != "https" && !uri.IsLoopback)
            throw new ArgumentException("Для удалённого входа укажите адрес HTTPS или WSS.");
        http = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false })
        {
            BaseAddress = new Uri(uri, "/teacher/"),
            Timeout = TimeSpan.FromSeconds(60)
        };
    }

    private sealed record Session(string AccessToken);

    public async Task<BankSnapshot> LoginAsync(string login, string password)
    {
        using var response = await http.PostAsJsonAsync("login", new { login, password });
        var session = await ReadAsync<Session>(response, true);
        http.DefaultRequestHeaders.Authorization = new("Bearer", session.AccessToken);
        using var bank = await http.GetAsync("levels");
        return await ReadAsync<BankSnapshot>(bank);
    }

    public async Task<BankSnapshot> ChangeAsync(Guid revision, int id, LevelConfig? level)
    {
        string route = $"levels/{id}/{revision}";
        using var response = level == null ? await http.DeleteAsync(route) : await http.PutAsJsonAsync(route, level);
        return await ReadAsync<BankSnapshot>(response);
    }

    private static async Task<T> ReadAsync<T>(HttpResponseMessage response, bool login = false)
    {
        if (!response.IsSuccessStatusCode)
            throw new InvalidOperationException(response.StatusCode switch
            {
                HttpStatusCode.Unauthorized => login ? "Неверный логин или пароль." : "Сеанс истёк. Войдите заново.",
                HttpStatusCode.Forbidden => "Для входа нужен защищённый адрес сервера.",
                HttpStatusCode.Conflict => "Банк изменился или недоступен. Откройте панель заново.",
                HttpStatusCode.TooManyRequests => "Слишком много попыток. Повторите через минуту.",
                HttpStatusCode.ServiceUnavailable => "Попросите администратора настроить учётную запись преподавателя.",
                HttpStatusCode.BadRequest => await response.Content.ReadAsStringAsync(),
                HttpStatusCode.NotFound => "Обновите сервер до версии с кабинетом преподавателя.",
                _ => $"Ошибка сервера ({(int)response.StatusCode}). Проверьте журнал сервера."
            });
        return await response.Content.ReadFromJsonAsync<T>() ?? throw new InvalidOperationException("Нет ответа сервера.");
    }

    public void Dispose() => http.Dispose();
}

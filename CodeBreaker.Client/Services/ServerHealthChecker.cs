using System.Net.Http;
using System.Net.Sockets;

namespace CodeBreaker.Client.Services;

public sealed record ServerReachabilityResult(
    bool IsReachable,
    string UserMessage);

public sealed class ServerHealthChecker
{
    private readonly HttpClient _httpClient;

    public ServerHealthChecker(HttpClient? httpClient = null)
    {
        _httpClient = httpClient ?? new HttpClient { Timeout = TimeSpan.FromSeconds(4) };
    }

    public async Task<ServerReachabilityResult> CheckAsync(Uri hubUri, Uri healthUri, CancellationToken ct = default)
    {
        try
        {
            using var response = await _httpClient.GetAsync(healthUri, HttpCompletionOption.ResponseHeadersRead, ct);
            if (response.IsSuccessStatusCode)
            {
                return new ServerReachabilityResult(true, "Сервер доступен.");
            }
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return new ServerReachabilityResult(false, "Сервер не ответил за отведённое время. Проверьте адрес и сеть.");
        }
        catch
        {
            // Для части сборок /health может отсутствовать — пробуем TCP-проверку хоста и порта
        }

        try
        {
            using var tcpClient = new TcpClient();
            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeoutCts.CancelAfter(TimeSpan.FromSeconds(3));

            await tcpClient.ConnectAsync(hubUri.Host, hubUri.Port, timeoutCts.Token);
            return new ServerReachabilityResult(true, "Соединение с хостом установлено.");
        }
        catch (SocketException)
        {
            return new ServerReachabilityResult(
                false,
                $"Не удалось подключиться к {hubUri.Host}:{hubUri.Port}. Убедитесь, что сервер запущен.");
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return new ServerReachabilityResult(
                false,
                "Таймаут подключения к серверу. Проверьте WSS/HTTPS-адрес и доступность порта.");
        }
        catch (Exception ex)
        {
            return new ServerReachabilityResult(false, $"Ошибка проверки сервера: {ex.Message}");
        }
    }
}
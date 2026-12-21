using System.Net.Sockets;

namespace CodeBreaker.Client.Services;

public sealed record EndpointValidationResult(
    bool IsValid,
    Uri? HubUri,
    Uri? HealthUri,
    string? ErrorMessage);

public static class ServerEndpointValidator
{
    public static EndpointValidationResult ValidateAndNormalize(string? rawInput)
    {
        if (string.IsNullOrWhiteSpace(rawInput))
        {
            return new EndpointValidationResult(
                false, null, null, "Укажите адрес сервера (например, http://localhost:5000 или wss://example.com).");
        }

        var trimmed = rawInput.Trim();
        if (!trimmed.Contains("://", StringComparison.Ordinal))
        {
            var isLocal = trimmed.StartsWith("localhost", StringComparison.OrdinalIgnoreCase)
                          || trimmed.StartsWith("127.0.0.1", StringComparison.Ordinal);
            trimmed = (isLocal ? "http://" : "https://") + trimmed;
        }

        if (!Uri.TryCreate(trimmed, UriKind.Absolute, out var uri))
        {
            return new EndpointValidationResult(
                false, null, null, "Некорректный формат адреса сервера.");
        }

        var scheme = uri.Scheme.ToLowerInvariant();
        if (scheme is not ("http" or "https" or "ws" or "wss"))
        {
            return new EndpointValidationResult(
                false, null, null, "Поддерживаются только протоколы http, https, ws и wss.");
        }

        var httpScheme = scheme is "wss" or "https" ? "https" : "http";
        var builder = new UriBuilder(uri)
        {
            Scheme = httpScheme,
            Port = uri.IsDefaultPort ? (httpScheme == "https" ? 443 : 80) : uri.Port
        };

        var baseHttpUri = builder.Uri;
        var hubPath = baseHttpUri.AbsolutePath.TrimEnd('/');
        if (!hubPath.EndsWith("/hubs/game", StringComparison.OrdinalIgnoreCase))
        {
            hubPath = string.IsNullOrEmpty(hubPath) ? "/hubs/game" : $"{hubPath}/hubs/game";
        }

        var hubBuilder = new UriBuilder(baseHttpUri) { Path = hubPath, Query = string.Empty };
        var healthBuilder = new UriBuilder(baseHttpUri) { Path = "/health", Query = string.Empty };

        return new EndpointValidationResult(
            true,
            hubBuilder.Uri,
            healthBuilder.Uri,
            null);
    }

    public static string ValidateNickname(string? nickname)
    {
        var value = nickname?.Trim() ?? string.Empty;
        if (value.Length < 2)
            return "Никнейм должен содержать минимум 2 символа.";
        if (value.Length > 24)
            return "Никнейм не должен превышать 24 символа.";
        return string.Empty;
    }
}
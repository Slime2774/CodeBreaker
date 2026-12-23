using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace CodeBreaker.Client.Services;

// Keep the latest rooms across restarts. Only the server can decide if a seat is still reserved.
internal sealed class ReturnTickets
{
    private readonly Dictionary<string, Dictionary<string, string>> cache = new();

    public Dictionary<string, string> Read(Uri endpoint, string name)
    {
        lock (cache)
            return new(Load(PathFor(endpoint, name)));
    }

    public void Save(Uri endpoint, string name, string room, string token)
    {
        lock (cache)
        {
            var path = PathFor(endpoint, name);
            var tickets = Load(path).Where(entry => entry.Key != room)
                .TakeLast(15).ToDictionary();
            tickets[room] = token;
            cache[path] = tickets;
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                var data = ProtectedData.Protect(JsonSerializer.SerializeToUtf8Bytes(tickets),
                    null, DataProtectionScope.CurrentUser);
                File.WriteAllBytes(path, data);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or CryptographicException)
            {
                // In-memory return is still available if the profile is read-only.
            }
        }
    }

    private Dictionary<string, string> Load(string path)
    {
        if (cache.TryGetValue(path, out var tickets)) return tickets;
        try
        {
            if (File.Exists(path))
            {
                var data = ProtectedData.Unprotect(File.ReadAllBytes(path), null, DataProtectionScope.CurrentUser);
                return cache[path] = JsonSerializer.Deserialize<Dictionary<string, string>>(data) ?? new();
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or CryptographicException or JsonException)
        {
            // A damaged or unreadable cache should never block login.
        }
        return cache[path] = new();
    }

    private static string PathFor(Uri endpoint, string name)
    {
        var key = Encoding.UTF8.GetBytes(endpoint.AbsoluteUri + "\n" + name.Trim());
        return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "CodeBreaker", "ReturnTickets", Convert.ToHexString(SHA256.HashData(key)));
    }
}

using System.Net;
using System.Security.Claims;
using System.Text;
using System.Text.Json;
using CodeBreaker.Server.Models;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.AspNetCore.DataProtection;

namespace CodeBreaker.Server.Services;

public sealed record TeacherAccount(string Login, string Hash, Guid Version)
{
    public static string FilePath(IConfiguration config) => config["TeacherFile"] ??
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "CodeBreaker", "teacher.json");

    public static TeacherAccount Create(string login, string password)
    {
        if (string.IsNullOrWhiteSpace(login) || login.Length > 64 || password.Length is < 12 or > 256 ||
            string.IsNullOrWhiteSpace(password))
            throw new ArgumentException("Укажите логин до 64 символов и пароль длиной 12–256 символов.");
        return new(login.Trim(), new PasswordHasher<string>().HashPassword(login.Trim(), password), Guid.NewGuid());
    }

    public static void Configure(string path)
    {
        static string ReadPassword()
        {
            var buffer = new StringBuilder();
            while (true)
            {
                var key = Console.ReadKey(true);
                if (key.Key == ConsoleKey.Enter) { Console.WriteLine(); return buffer.ToString(); }
                if (key.Key == ConsoleKey.Backspace && buffer.Length > 0) buffer.Length--;
                else if (!char.IsControl(key.KeyChar)) buffer.Append(key.KeyChar);
            }
        }
        if (File.Exists(path))
        {
            Console.Write("Заменить текущую учётную запись? Введите YES для подтверждения: ");
            if (Console.ReadLine() != "YES") return;
        }
        Console.Write("Логин преподавателя: ");
        string login = Console.ReadLine() ?? "";
        Console.Write("Пароль (12–256 символов, ввод скрыт): ");
        var password = ReadPassword();
        Console.Write("Повторите пароль: ");
        if (ReadPassword() != password) { Console.WriteLine("Пароли не совпадают."); return; }
        TeacherAccount account;
        try { account = Create(login, password); }
        catch (ArgumentException ex) { Console.WriteLine(ex.Message); return; }
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        var temp = path + "." + Guid.NewGuid().ToString("N");
        File.WriteAllText(temp, JsonSerializer.Serialize(account));
        if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(temp, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        File.Move(temp, path, true);
        Console.WriteLine("Учётная запись сохранена. Можно войти через клиент.");
    }
}

public static class TeacherAccess
{
    private const string Scheme = "Teacher";
    public sealed record Credentials(string Login, string Password);

    public static void AddTeacherAccess(this IServiceCollection services)
    {
        services.AddDataProtection().UseEphemeralDataProtectionProvider();
        services.AddAuthentication(Scheme).AddBearerToken(Scheme, o =>
            o.BearerTokenExpiration = TimeSpan.FromMinutes(45));
        services.AddAuthorization();
        services.AddRateLimiter(options =>
        {
            options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
            options.AddFixedWindowLimiter("teacher-login", o =>
            {
                o.Window = TimeSpan.FromMinutes(1);
                o.PermitLimit = 10;
            });
        });
    }

    public static void MapTeacherAccess(this WebApplication app)
    {
        var path = TeacherAccount.FilePath(app.Configuration);
        TeacherAccount? Account() => File.Exists(path)
            ? JsonSerializer.Deserialize<TeacherAccount>(File.ReadAllText(path)) : null;
        app.UseWhen(ctx => ctx.Request.Path.StartsWithSegments("/teacher"), branch =>
            branch.Use(async (ctx, next) =>
            {
                ctx.Response.Headers.CacheControl = "no-store";
                var ip = ctx.Connection.RemoteIpAddress;
                if (!ctx.Request.IsHttps && !(ip != null && IPAddress.IsLoopback(ip)) &&
                    !(app.Configuration.GetValue<bool>("TeacherBehindHttpsProxy") &&
                      ctx.Request.Headers["X-Forwarded-Proto"] == "https"))
                {
                    ctx.Response.StatusCode = 403;
                    return;
                }
                await next();
            }));
        app.UseRateLimiter();
        app.UseAuthentication();
        app.UseAuthorization();
        var group = app.MapGroup("/teacher");
        group.MapPost("/login", (Credentials input) =>
        {
            var account = Account();
            if (account == null) return Results.StatusCode(503);
            if (input.Login is not { Length: > 0 and <= 64 } || input.Password is not { Length: >= 12 and <= 256 } ||
                new PasswordHasher<string>().VerifyHashedPassword(account.Login, account.Hash, input.Password)
                    == PasswordVerificationResult.Failed || account.Login != input.Login)
                return Results.Unauthorized();
            var identity = new ClaimsIdentity([new Claim("account", account.Version.ToString())], Scheme);
            return Results.SignIn(new ClaimsPrincipal(identity), authenticationScheme: Scheme);
        }).RequireRateLimiting("teacher-login");

        var bank = group.MapGroup("/levels").RequireAuthorization()
            .AddEndpointFilter(async (ctx, next) =>
            {
                if (Account() is not { } account ||
                    ctx.HttpContext.User.FindFirstValue("account") != account.Version.ToString())
                    return Results.Unauthorized();
                try { return await next(ctx); }
                catch (InvalidDataException ex) { return Results.Text(ex.Message, statusCode: 400); }
                catch (IOException) { return Results.Text("Проверьте файл банка и откройте панель заново.", statusCode: 409); }
                catch (JsonException) { return Results.Text("Ошибка в файле банка на сервере.", statusCode: 409); }
            });
        bank.MapGet("/", (LevelLoader loader, CancellationToken ct) => loader.SnapshotAsync(ct));
        bank.MapPut("/{id:int}/{revision:guid}", (int id, Guid revision, LevelConfig level,
            LevelLoader loader, CancellationToken ct) => loader.ChangeAsync(revision, id, level, ct));
        bank.MapDelete("/{id:int}/{revision:guid}", (int id, Guid revision,
            LevelLoader loader, CancellationToken ct) => loader.ChangeAsync(revision, id, null, ct));
    }
}

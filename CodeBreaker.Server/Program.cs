using CodeBreaker.Sandbox;
using CodeBreaker.Server.Data;
using CodeBreaker.Server.Hubs;
using CodeBreaker.Server.Services;
using CodeBreaker.Shared.Contracts;
using CodeBreaker.Shared.Models;
using Microsoft.EntityFrameworkCore;

var builder = WebApplication.CreateBuilder(args);

if (args.Contains("--setup-teacher"))
{
    TeacherAccount.Configure(TeacherAccount.FilePath(builder.Configuration));
    return;
}
if (builder.Configuration.GetValue<bool>("SeedLevelBank") &&
    builder.Configuration["LevelsPath"] is { } bankPath && !File.Exists(bankPath))
{
    File.Copy(Path.Combine(builder.Environment.ContentRootPath, "levels.json"), bankPath);
}
builder.Services.AddTeacherAccess();
builder.Services.AddDbContext<CodeBreakerDbContext>(options =>
    options.UseSqlite(builder.Configuration.GetConnectionString("Game") ?? "Data Source=codebreaker.db"));

builder.Services.AddSingleton<IRoomManager, RoomManager>();
builder.Services.AddSingleton<LevelLoader>();
builder.Services.AddSingleton<ILevelLoader>(sp => sp.GetRequiredService<LevelLoader>());
builder.Services.AddHostedService(sp => sp.GetRequiredService<LevelLoader>());
builder.Services.AddSignalR();
var sandboxOptions = builder.Configuration
    .GetSection(SandboxOptions.SectionName)
    .Get<SandboxOptions>() ?? new SandboxOptions();
builder.Services.AddSingleton(sandboxOptions);
builder.Services.AddSingleton<ISandboxExecutor>(sp =>
    new SandboxExecutor(sp.GetRequiredService<SandboxOptions>()));
builder.Services.AddSingleton<MatchTimerService>();
builder.Services.AddHostedService(sp => sp.GetRequiredService<MatchTimerService>());
builder.Services.AddScoped<IMatchHistoryService, MatchHistoryService>();

var app = builder.Build();

using (var scope = app.Services.CreateScope())
{
    var db = scope.ServiceProvider.GetRequiredService<CodeBreakerDbContext>();
    db.Database.Migrate();

    var levelLoader = scope.ServiceProvider.GetRequiredService<ILevelLoader>();
    await levelLoader.InitializeAsync();
}

app.Logger.LogInformation("CodeBreaker {Version} · возврат в матч {Seconds} с", MatchReturn.Version, MatchReturn.Seconds);
app.MapGet("/health", () => Results.Ok(new
{
    status = "ok",
    levelCount = app.Services.GetRequiredService<ILevelLoader>().TotalLevels,
    version = MatchReturn.Version,
    returnSeconds = MatchReturn.Seconds
}));
app.MapTeacherAccess();
app.MapHub<GameHub>("/gamehub");

app.Run();

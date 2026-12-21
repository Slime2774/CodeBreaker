using CodeBreaker.Sandbox;
using CodeBreaker.Server.Data;
using CodeBreaker.Server.Hubs;
using CodeBreaker.Server.Services;
using CodeBreaker.Shared.Contracts;
using Microsoft.EntityFrameworkCore;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddDbContext<CodeBreakerDbContext>(options =>
    options.UseSqlite("Data Source=codebreaker.db"));

builder.Services.AddSingleton<IRoomManager, RoomManager>();
builder.Services.AddSingleton<ILevelLoader, LevelLoader>();
builder.Services.AddSignalR();
builder.Services.AddSingleton<ISandboxExecutor, SandboxExecutor>();
builder.Services.AddSingleton<MatchTimerService>();
builder.Services.AddHostedService(sp => sp.GetRequiredService<MatchTimerService>());
builder.Services.AddScoped<IMatchHistoryService, MatchHistoryService>();

var app = builder.Build();

using (var scope = app.Services.CreateScope())
{
    var db = scope.ServiceProvider.GetRequiredService<CodeBreakerDbContext>();
    db.Database.EnsureCreated();

    var levelLoader = scope.ServiceProvider.GetRequiredService<ILevelLoader>();
    await levelLoader.InitializeAsync();
}

app.MapHub<GameHub>("/gamehub");

app.Run();
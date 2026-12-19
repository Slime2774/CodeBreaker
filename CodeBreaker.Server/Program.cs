using CodeBreaker.Sandbox;
using CodeBreaker.Server.Hubs;
using CodeBreaker.Server.Services;
using CodeBreaker.Shared.Contracts;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddSingleton<IRoomManager, RoomManager>();
builder.Services.AddSingleton<ILevelLoader, LevelLoader>();
builder.Services.AddSignalR();
builder.Services.AddSingleton<ISandboxExecutor, SandboxExecutor>();

var app = builder.Build();

// Самопроверка уровней при старте сервера
using (var scope = app.Services.CreateScope())
{
    var levelLoader = scope.ServiceProvider.GetRequiredService<ILevelLoader>();
    await levelLoader.InitializeAsync();
}

app.MapHub<GameHub>("/gamehub");

app.Run();
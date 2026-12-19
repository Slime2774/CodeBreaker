using CodeBreaker.Sandbox;
using CodeBreaker.Server.Hubs;
using CodeBreaker.Server.Services;
using CodeBreaker.Shared.Contracts;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddSingleton<IRoomManager, RoomManager>();
builder.Services.AddSignalR();
builder.Services.AddSingleton<ISandboxExecutor, SandboxExecutor>();

var app = builder.Build();

app.MapHub<GameHub>("/gamehub");

app.Run();
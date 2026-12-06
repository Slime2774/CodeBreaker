using CodeBreaker.Sandbox;
using CodeBreaker.Server.Hubs;
using CodeBreaker.Shared.Contracts;
using CodeBreaker.Server.Services;


var builder = WebApplication.CreateBuilder(args);

builder.Services.AddSignalR();
builder.Services.AddSingleton<ISandboxExecutor, SandboxExecutor>();
builder.Services.AddSingleton<IRoomManager, RoomManager>();

var app = builder.Build();

app.MapGet("/", () => "CodeBreaker Server is running.");
app.MapHub<GameHub>("/gamehub");

app.Run();

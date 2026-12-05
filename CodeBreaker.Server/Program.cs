using CodeBreaker.Sandbox;
using CodeBreaker.Server.Hubs;
using CodeBreaker.Shared.Contracts;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddSignalR();
builder.Services.AddSingleton<ISandboxExecutor, SandboxExecutor>();

var app = builder.Build();

app.MapGet("/", () => "CodeBreaker Server is running.");
app.MapHub<GameHub>("/gamehub");

app.Run();

using CodeBreaker.Server.Hubs;
using CodeBreaker.Server.Services;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddSingleton<IRoomManager, RoomManager>();
builder.Services.AddSignalR();

var app = builder.Build();

app.MapHub<GameHub>("/gamehub");

app.Run();
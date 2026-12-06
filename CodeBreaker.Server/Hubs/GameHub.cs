using CodeBreaker.Shared.Contracts;
using CodeBreaker.Shared.Models;
using CodeBreaker.Server.Services;
using Microsoft.AspNetCore.SignalR;

namespace CodeBreaker.Server.Hubs;

public sealed class GameHub(IRoomManager roomManager) : Hub<IGameHubClient>, IGameHubServer
{
    public async Task<JoinRoomResponse> CreateRoom(string playerName)
    {
        if (string.IsNullOrWhiteSpace(playerName))
        {
            return new JoinRoomResponse(false, "Имя игрока не может быть пустым.", null, null);
        }

        var room = roomManager.CreateRoom();
        var joinResult = roomManager.JoinRoom(room.RoomId, Context.ConnectionId, playerName);

        if (!joinResult.Success || joinResult.Room is null || joinResult.Player is null)
        {
            return new JoinRoomResponse(false, joinResult.ErrorMessage ?? "Не удалось создать комнату.", null, null);
        }

        await Groups.AddToGroupAsync(Context.ConnectionId, room.RoomId);

        var roomState = room.ToDto(totalLevels: 1);
        await Clients.Group(room.RoomId).RoomStateUpdated(roomState);

        return new JoinRoomResponse(true, null, roomState, null);
    }

    public async Task<JoinRoomResponse> JoinRoom(string roomId, string playerName)
    {
        if (string.IsNullOrWhiteSpace(playerName))
        {
            return new JoinRoomResponse(false, "Имя игрока не может быть пустым.", null, null);
        }

        var joinResult = roomManager.JoinRoom(roomId, Context.ConnectionId, playerName);

        if (!joinResult.Success || joinResult.Room is null || joinResult.Player is null)
        {
            return new JoinRoomResponse(false, joinResult.ErrorMessage, null, null);
        }

        var room = joinResult.Room;

        await Groups.AddToGroupAsync(Context.ConnectionId, room.RoomId);

        var roomState = room.ToDto(totalLevels: 1);
        await Clients.Group(room.RoomId).RoomStateUpdated(roomState);

        return new JoinRoomResponse(true, null, roomState, null);
    }

    public async Task LeaveRoom()
    {
        var connectionId = Context.ConnectionId;

        var (room, _) = roomManager.RemovePlayer(connectionId);

        if (room is not null)
        {
            await Groups.RemoveFromGroupAsync(connectionId, room.RoomId);

            if (!room.Players.IsEmpty)
            {
                var roomState = room.ToDto(totalLevels: 1);
                await Clients.Group(room.RoomId).RoomStateUpdated(roomState);
            }
        }
    }

    public override async Task OnDisconnectedAsync(Exception? exception)
    {
        var connectionId = Context.ConnectionId;

        var (room, _) = roomManager.RemovePlayer(connectionId);

        if (room is not null)
        {
            await Groups.RemoveFromGroupAsync(connectionId, room.RoomId);

            if (!room.Players.IsEmpty)
            {
                var roomState = room.ToDto(totalLevels: 1);
                await Clients.Group(room.RoomId).RoomStateUpdated(roomState);
            }
        }

        await base.OnDisconnectedAsync(exception);
    }

    // ТУТ ОСТАВЛЯЕМ КАК БЫЛО (зона Участника 1)
    public Task<SubmissionResultDto> SubmitCode(string code)
        => throw new NotImplementedException("Реализуется в feature/server-submit-pipeline");
}
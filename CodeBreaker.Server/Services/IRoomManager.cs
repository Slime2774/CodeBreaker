using CodeBreaker.Server.Models;

namespace CodeBreaker.Server.Services;

public interface IRoomManager
{
    Room CreateRoom();
    Room? GetRoom(string roomId);
    IReadOnlyList<Room> GetAllRooms() => [];
    (Room? Room, Player? Player) GetByConnectionId(string connectionId);
    (bool Success, string? ErrorMessage, Room? Room, Player? Player) JoinRoom(string roomId, string connectionId, string playerName);
    (Room? Room, Player? RemovedPlayer) RemovePlayer(string connectionId);
}

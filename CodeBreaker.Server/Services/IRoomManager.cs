using CodeBreaker.Server.Models;

namespace CodeBreaker.Server.Services;

public interface IRoomManager
{
    Room CreateRoom();
    bool ReserveSeat(Room room, string connectionId, DateTimeOffset now);
    Player? Resume(Room room, string token, string connectionId);
    Room? GetRoom(string roomId);
    IReadOnlyList<Room> GetAllRooms() => [];
    (Room? Room, Player? Player) GetByConnectionId(string connectionId);
    (bool Success, string? ErrorMessage, Room? Room, Player? Player) JoinRoom(string roomId, string connectionId, string playerName);
    (Room? Room, Player? RemovedPlayer) RemovePlayer(string connectionId);
}

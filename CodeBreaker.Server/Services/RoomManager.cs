using System.Collections.Concurrent;
using CodeBreaker.Server.Models;
using CodeBreaker.Shared.Models;

namespace CodeBreaker.Server.Services;

public class RoomManager : IRoomManager
{
    private readonly ConcurrentDictionary<string, Room> _rooms = new();
    private readonly ConcurrentDictionary<string, string> _connectionToRoom = new();

    public Room CreateRoom()
    {
        while (true)
        {
            var roomId = Guid.NewGuid().ToString("N")[..6].ToUpperInvariant();
            var room = new Room(roomId);
            if (_rooms.TryAdd(roomId, room))
                return room;
        }
    }

    public Room? GetRoom(string roomId)
    {
        if (string.IsNullOrWhiteSpace(roomId))
            return null;
        _rooms.TryGetValue(roomId.Trim().ToUpperInvariant(), out var room);
        return room;
    }

    public IReadOnlyList<Room> GetAllRooms() => _rooms.Values.ToList();

    public (Room? Room, Player? Player) GetByConnectionId(string connectionId)
    {
        if (!_connectionToRoom.TryGetValue(connectionId, out var roomId))
            return (null, null);

        if (!_rooms.TryGetValue(roomId, out var room))
            return (null, null);

        room.Players.TryGetValue(connectionId, out var player);
        return (room, player);
    }

    public (bool Success, string? ErrorMessage, Room? Room, Player? Player) JoinRoom(
        string roomId,
        string connectionId,
        string playerName)
    {
        if (_connectionToRoom.ContainsKey(connectionId))
            return (false, "Игрок уже подключен к комнате.", null, null);

        if (string.IsNullOrWhiteSpace(playerName))
            return (false, "Имя игрока не может быть пустым.", null, null);

        var room = GetRoom(roomId);
        if (room is null)
            return (false, $"Комната {roomId} не найдена.", null, null);

        var trimmedName = playerName.Trim();

        lock (room)
        {
            if (room.IsMatchRunning || room.Game.Finished || room.Players.Count >= 16 || GetRoom(roomId) != room)
                return (false, "Матч уже начался или комната заполнена.", null, null);

            if (room.Players.Values.Any(p => p.Name.Equals(trimmedName, StringComparison.OrdinalIgnoreCase)))
                return (false, $"Игрок с именем {trimmedName} уже существует в комнате.", null, null);

            var player = new Player(connectionId, trimmedName);
            if (!room.Players.TryAdd(connectionId, player))
                return (false, "Не удалось подключиться к комнате.", null, null);

            room.Host ??= player.Name;
            _connectionToRoom[connectionId] = room.RoomId;
            return (true, null, room, player);
        }
    }

    public bool ReserveSeat(Room room, string connectionId, DateTimeOffset now)
    {
        lock (room)
        {
            if (!room.IsMatchRunning || !room.Players.TryRemove(connectionId, out var player))
                return false;

            // Free the live connection for the lobby. The timer removes expired seats by id.
            _connectionToRoom.TryRemove(connectionId, out _);
            player.ConnectionId = $"reserved:{Guid.NewGuid():N}";
            player.ReconnectUntil = now.AddSeconds(MatchReturn.Seconds);
            room.Players[player.ConnectionId] = player;
            _connectionToRoom[player.ConnectionId] = room.RoomId;
            return true;
        }
    }

    public Player? Resume(Room room, string token, string connectionId)
    {
        lock (room)
        {
            var player = room.Players.Values.FirstOrDefault(p => p.ResumeToken == token);
            if (!room.IsMatchRunning || room.Game.Finished || player?.ReconnectUntil is not { } until || until <= DateTimeOffset.UtcNow ||
                !_connectionToRoom.TryAdd(connectionId, room.RoomId)) return null;
            _connectionToRoom.TryRemove(player.ConnectionId, out _);
            room.Players.TryRemove(player.ConnectionId, out _);
            player.ConnectionId = connectionId;
            room.Host ??= player.Name;
            player.ReconnectUntil = null;
            player.ResumeToken = Guid.NewGuid().ToString("N");
            room.Players[connectionId] = player;
            return player;
        }
    }

    public (Room? Room, Player? RemovedPlayer) RemovePlayer(string connectionId)
    {
        if (!_connectionToRoom.TryRemove(connectionId, out var roomId))
            return (null, null);

        if (!_rooms.TryGetValue(roomId, out var room))
            return (null, null);

        lock (room)
        {
            room.Players.TryRemove(connectionId, out var removedPlayer);

            if (room.Host == removedPlayer?.Name)
                room.Host = room.Players.Values.FirstOrDefault(p => p.ReconnectUntil == null)?.Name;
            if (room.Players.IsEmpty)
                _rooms.TryRemove(roomId, out _);

            return (room, removedPlayer);
        }
    }
}

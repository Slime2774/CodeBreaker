using System.Collections.Concurrent;
using CodeBreaker.Server.Models;

namespace CodeBreaker.Server.Services;

public class RoomManager : IRoomManager
{
    private readonly ConcurrentDictionary<string, Room> _rooms = new(); // Список комнат (ключ - Id комнаты, значение - объект Room)
    private readonly ConcurrentDictionary<string, string> _connectionToRoom = new(); // Словарь для сопоставления ConnectionId игрока с Id комнаты (ключ - ConnectionId игрока, значение - Id комнаты
    
    public Room CreateRoom()
    {
        while (true) // Генерируем уникальный Id комнаты до тех пор, пока не получим уникальный Id
        {
            var roomId = Guid.NewGuid().ToString("N")[..6].ToUpperInvariant(); // Генерируем уникальный Id комнаты
            var room = new Room(roomId); // Создаем объект Room с уникальным Id
            if (_rooms.TryAdd(roomId, room)) // Добавляем комнату в список комнат
                return room; // Возвращаем объект Room
        } 
    }

    public Room? GetRoom(string roomId)
    {
        if (string.IsNullOrWhiteSpace(roomId)) // Проверяем, что Id комнаты не пустой
            return null; // Возвращаем null, если Id комнаты пустой
        _rooms.TryGetValue(roomId.Trim().ToUpperInvariant(), out var room); // Получаем объект Room по Id комнаты)
        return room; // Возвращаем объект Room
    }

    public (Room? Room, Player? Player) GetByConnectionId(string connectionId)
    {
        if (!_connectionToRoom.TryGetValue(connectionId, out var roomId)) // Проверяем, что ConnectionId игрока существует в словаре
            return (null, null); // Возвращаем null, если ConnectionId игрока не существует в словаре

        if (!_rooms.TryGetValue(roomId, out var room)) // Проверяем, что Id комнаты существует в списке комнат
            return (null, null); // Возвращаем null, если Id комнаты не существует в списке комнат)

        room.Players.TryGetValue(connectionId, out var player); // Получаем объект Player по ConnectionId игрока
        return (room, player); // Возвращаем объект Room и объект Player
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
            if (room.Players.Values.Any(p => p.Name.Equals(trimmedName, StringComparison.OrdinalIgnoreCase)))
                return (false, $"Игрок с именем {trimmedName} уже существует в комнате.", null, null);

            var player = new Player(connectionId, trimmedName);
            if (!room.Players.TryAdd(connectionId, player))
                return (false, "Не удалось подключиться к комнате.", null, null);

            _connectionToRoom[connectionId] = room.RoomId; // Добавляем сопоставление ConnectionId игрока с Id комнаты в словарь
            return (true, null, room, player); // Возвращаем объект Room и объект Player)
        }
    }
    
    public (Room? Room, Player? RemovedPlayer) RemovePlayer(string connectionId)
    {
        if (!_connectionToRoom.TryRemove(connectionId, out var roomId)) // Проверяем, что ConnectionId игрока существует в словаре и удаляем его
            return (null, null); // Возвращаем null, если ConnectionId игрока не существует в словаре

        if (!_rooms.TryGetValue(roomId, out var room)) // Проверяем, что Id комнаты существует в списке комнат
            return (null, null); // Возвращаем null, если Id комнаты не существует в списке комнат


        lock (room) // Блокируем объект Room для предотвращения одновременного доступа к нему
        {
            room.Players.TryRemove(connectionId, out var removedPlayer); // Удаляем игрока из комнаты по ConnectionId игрока

            if (room.Players.IsEmpty) // Проверяем, что в комнате больше нет игроков
                _rooms.TryRemove(roomId, out _); // Удаляем комнату из списка комнат)

            return (room, removedPlayer); // Возвращаем объект Room и объект Player
        } 
    }


}
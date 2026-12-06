using System.Collections.Concurrent;
using CodeBreaker.Shared.Models;

namespace CodeBreaker.Server.Models;

public class Room
{
    public string RoomId { get; } // Id - комнаты (используется для идентификации комнаты в SignalR)
    public DateTime CreatedAt { get; } = DateTime.UtcNow; // Время создания комнаты
    public ConcurrentDictionary<string, Player> Players { get; } = new(); // Список игроков в комнате (ключ - ConnectionId игрока, значение - объект Player)

    //Конструктор класса Room
    public Room(string roomId)
    {
        RoomId = roomId;
    }

    //Обновление информации о комнате
    public RoomStateDto ToDto(int totalLevels)
    {
        var playerDtos = Players.Values // Получаем список игроков в комнате
            .OrderBy(p => p.Name) // Сортируем игроков по имени
            .Select(p => p.ToDto()) // Преобразуем каждого игрока в объект PlayerDto
            .ToList(); // Преобразуем список игроков в List<PlayerDto>

        return new RoomStateDto(RoomId, totalLevels, playerDtos); // Возвращаем объект RoomStateDto с информацией о комнате и сиском игроков
    }
        
}
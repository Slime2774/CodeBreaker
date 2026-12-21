using CodeBreaker.Shared.Models;


namespace CodeBreaker.Server.Models;
public class Player
{
    public string ConnectionId { get;  } = string.Empty; // Id - Игрока (используется для идентификации игрока в SignalR)
    public string Name { get; } = string.Empty; // Имя игрока
    public int CurrentLevel { get; set; } = 1; //Текущий уровень игрока (Начиная с 1)
    public int Attempts { get; set; } = 0; // Количество попыток игрока
    public DateTime LastSubmitTime { get; set; } = DateTime.MinValue; // Время последней отправки игрока (в секундах)
    public bool IsFinished { get; set; } = false; //Флаг показывающий, завершил ли игрок уровень
    public SemaphoreSlim SubmitLock { get; } = new(1, 1); //Защита от 2 клика
    public int Score { get; set; } // Очки игрока
    public int PenaltySeconds { get; set; } // Штрафные секунды игрока
    public int WrongAttempts { get; set; } // Количество неправильных попыток игрока
    public int SolvedCount { get; set; } // Количество решенных уровней игрока

    //Конструктор класса Player
    public Player(string connectionId, string name)
    {
        ConnectionId = connectionId;
        Name = name;
    }

    //Обновление информации о игроке
    public PlayerDto ToDto() => new(
        ConnectionId, // Id - комнаты
        Name, // Имя игрока
        CurrentLevel, //Текущий уровень игрока (Начиная с 1)
        Attempts, // Количество попыток игрока
        IsFinished // Флаг показывающий, завершил ли игрок уровень
        );
}


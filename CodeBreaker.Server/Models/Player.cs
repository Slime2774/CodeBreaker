using CodeBreaker.Shared.Models;


namespace CodeBreaker.Server.Models;
public class Player
{
    public string ConnectionId { get; internal set; } = string.Empty; // Id - Игрока (используется для идентификации игрока в SignalR)
    public string Name { get; } = string.Empty; // Имя игрока
    public int CurrentLevel { get; set; } = 1; //Текущий уровень игрока (Начиная с 1)
    public int Attempts { get; set; } = 0; // Количество попыток игрока
    public DateTime LastSubmitTime { get; set; } = DateTime.MinValue; // Время последней отправки игрока (в секундах)
    public bool IsFinished { get; set; } = false; //Флаг показывающий, завершил ли игрок уровень
    public SemaphoreSlim SubmitLock { get; } = new(1, 1); //Защита от 2 клика
    public int Score { get; set; } // Очки игрока
    public int PenaltySeconds { get; set; } // Штрафные секунды игрока
    public int AppliedPenalty { get; set; }
    public int WrongAttempts { get; set; } // Количество неправильных попыток игрока
    public int SolvedCount { get; set; } // Количество решенных уровней игрока

    //Конструктор класса Player
    public Player(string connectionId, string name)
    {
        ConnectionId = connectionId;
        Name = name;
    }

    public string ResumeToken { get; internal set; } = Guid.NewGuid().ToString("N");
    public DateTimeOffset? ReconnectUntil { get; set; }
    public bool Spectating { get; set; }
    public int ElapsedSeconds { get; set; }
    public Dictionary<int, TaskResultDto> Results { get; } = [];
    public Dictionary<int, string> Solutions { get; } = [];

    public void Reset()
    {
        CurrentLevel = 1;
        Attempts = Score = AppliedPenalty = SolvedCount = PenaltySeconds = WrongAttempts = ElapsedSeconds = 0;
        IsFinished = Spectating = false;
        LastSubmitTime = DateTime.MinValue;
        Results.Clear();
        Solutions.Clear();
    }

    public PlayerDto ToDto() => new(ConnectionId, Name, CurrentLevel, Attempts, IsFinished,
        Score, AppliedPenalty, SolvedCount, ElapsedSeconds, Spectating, ReconnectUntil, Results.Values.ToArray());
}

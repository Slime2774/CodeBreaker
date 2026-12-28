using CodeBreaker.Shared.Models;

namespace CodeBreaker.Server.Models;

// Mutations and snapshots are serialized by the room lock.
public sealed class MatchEngine
{
    public int Number { get; private set; }
    public bool Finished { get; private set; }
    public List<DuelDto> Bracket { get; } = [];
    public DateTimeOffset Started { get; private set; }
    private PlayerDto[]? frozen;
    private readonly List<string> places = [];
    private readonly HashSet<string> withdrawn = [];

    public static bool ValidSize(int count, BracketMode format) =>
        count is >= 2 and <= 16 && count % 2 == 0 &&
        (format == BracketMode.AnyEven || (count & (count - 1)) == 0);

    public void Start(Room room, RoomMatchState state, DateTimeOffset now)
    {
        Number++;
        room.RoundNumber = state.RoundNumber;
        Started = now;
        Finished = false;
        frozen = null;
        Bracket.Clear();
        places.Clear();
        withdrawn.Clear();
        foreach (var p in room.Players.Values) p.Reset();
        // В группе ведущий наблюдает. В одиночной комнате можно пройти пробный экзамен.
        if (room.Settings.Mode == GameMode.Exam && room.Players.Count > 1)
            foreach (var p in room.Players.Values) p.Spectating = p.Name == room.Host;
        if (room.Settings.Mode == GameMode.BattleRoyale)
        {
            var names = room.Players.Values.Select(p => p.Name).ToArray();
            Random.Shared.Shuffle(names);
            Pair(names, 1);
            UpdateSpectators(room, state);
        }
        Freeze(room, state, now);
    }

    private void Pair(string[] names, int round)
    {
        int power = 1;
        while (power * 2 <= names.Length) power *= 2;
        int playing = power == names.Length ? power : 2 * (names.Length - power);
        for (int i = 0; i < playing; i += 2)
            Bracket.Add(new(round, names[i], names[i + 1], null, false));
        foreach (var name in names.Skip(playing))
            Bracket.Add(new(round, name, null, name, false));
    }

    public static IEnumerable<Player> Rank(IEnumerable<Player> players, GameMode mode) => mode switch
    {
        GameMode.Blitz => players.OrderByDescending(p => p.Score).ThenByDescending(p => p.SolvedCount),
        GameMode.Exam => players.OrderBy(p => p.Spectating).ThenByDescending(p => p.SolvedCount).ThenBy(p => p.Attempts),
        GameMode.Sprint => players.OrderByDescending(p => p.SolvedCount).ThenBy(p => p.AppliedPenalty),
        _ => players.OrderByDescending(p => p.IsFinished).ThenByDescending(p => p.SolvedCount)
            .ThenBy(p => p.ElapsedSeconds).ThenBy(p => p.AppliedPenalty)
    };

    public List<Player> Standings(Room room)
    {
        var ranked = Rank(room.Players.Values.OrderBy(p => p.Attempts).ThenBy(p => p.Name), room.Settings.Mode);
        return ranked.OrderBy(p => places.Contains(p.Name) ? places.IndexOf(p.Name) : int.MaxValue)
            .ThenByDescending(p => room.Settings.Mode == GameMode.BattleRoyale ? p.CurrentLevel : 0).ToList();
    }

    public PlayerDto[] PublicPlayers(Room room) =>
        frozen ?? Standings(room).Select(p => p.ToDto()).ToArray();

    public void Freeze(Room room, RoomMatchState state, DateTimeOffset now)
    {
        if (state.IsFrozen(now)) frozen ??= PublicPlayers(room);
    }

    public void Record(Room room, RoomMatchState state, Player p, int id, string code,
        bool accepted, string status, DateTimeOffset now)
    {
        Freeze(room, state, now);
        var mode = room.Settings.Mode;
        p.Attempts++;
        int attempts = (p.Results.GetValueOrDefault(id)?.Attempts ?? 0) + 1;
        p.Results[id] = new(id, attempts, accepted, 0);
        if (!accepted)
        {
            if (status != "CompilationError")
            {
                p.WrongAttempts++;
                if (mode is GameMode.Race or GameMode.Sprint) p.PenaltySeconds += 300;
            }
            return;
        }

        p.Solutions[id] = code;
        p.SolvedCount++;
        p.ElapsedSeconds = Number == 0 ? 0 : (int)(now - Started).TotalSeconds;
        int points = 100;
        if (mode == GameMode.Blitz)
        {
            int speed = 100 + 100 * state.GetRemainingSeconds(now) / Math.Max(1, state.DurationSec);
            points = speed * Math.Max(0, 10 - p.WrongAttempts) / 10;
        }
        else if (mode is GameMode.Race or GameMode.Sprint)
            p.AppliedPenalty = p.PenaltySeconds;

        p.WrongAttempts = 0;
        p.Score += points;
        p.Results[id] = new(id, attempts, true, points);
        if (mode == GameMode.BattleRoyale)
        {
            int index = Bracket.FindIndex(d => d.Winner == null && (d.Left == p.Name || d.Right == p.Name));
            Bracket[index] = Bracket[index] with { Winner = p.Name };
            Advance(room, state, now, false);
        }
        else if (mode == GameMode.Blitz)
        {
            p.Spectating = true;
            AdvanceBlitzIfSolved(room, state, now);
        }
        else if (mode.CanSkip() && p.SolvedCount < room.Settings.LevelCount)
        {
            // Search cyclically so completing the last position also revisits earlier gaps.
            int count = room.Settings.LevelCount;
            p.CurrentLevel = Enumerable.Range(0, count)
                .Select(offset => (p.CurrentLevel + offset) % count + 1)
                .First(pos => !p.Solutions.ContainsKey(room.LevelId(pos)));
        }
        else if (!mode.CanSkip() && p.CurrentLevel < room.Settings.LevelCount) p.CurrentLevel++;
        else
        {
            p.IsFinished = true;
            if (mode == GameMode.Race) Finish(room, state);
        }
    }

    public void AdvanceBlitzIfSolved(Room room, RoomMatchState state, DateTimeOffset now)
    {
        // A reserved seat still belongs to the round until the reconnect deadline.
        if (state.IsRunning && room.Settings.Mode == GameMode.Blitz && !room.Players.IsEmpty &&
            room.Players.Values.All(player => player.Spectating))
            Advance(room, state, now, false);
    }

    public void Withdraw(Room room, RoomMatchState state, string name, DateTimeOffset now)
    {
        withdrawn.Add(name);
        Advance(room, state, now, false);
    }

    private void UpdateSpectators(Room room, RoomMatchState state)
    {
        foreach (var p in room.Players.Values)
        {
            bool playing = Bracket.Any(d => d.Winner == null && (d.Left == p.Name || d.Right == p.Name));
            p.Spectating = !playing;
            if (playing && p.CurrentLevel != state.RoundNumber)
            {
                p.WrongAttempts = 0;
                p.CurrentLevel = state.RoundNumber;
            }
        }
    }

    private static string Loser(DuelDto duel) => duel.Winner == duel.Left ? duel.Right! : duel.Left;

    public void Advance(Room room, RoomMatchState state, DateTimeOffset now, bool timeout)
    {
        if (Finished) return;
        if (room.Settings.Mode == GameMode.BattleRoyale)
        {
            for (int i = 0; i < Bracket.Count; i++)
            {
                var d = Bracket[i];
                if (d.Winner != null) continue;
                bool absent(string name) => withdrawn.Contains(name) ||
                    !room.Players.Values.Any(p => p.Name == name);
                if (absent(d.Left)) Bracket[i] = d with { Winner = d.Right };
                else if (absent(d.Right!)) Bracket[i] = d with { Winner = d.Left };
                else if (timeout)
                {
                    var winner = room.Players.Values.Where(p => p.Name == d.Left || p.Name == d.Right)
                        .OrderBy(p => p.ReconnectUntil != null).ThenBy(p => p.WrongAttempts)
                        .ThenBy(p => p.Name == d.Left ? 0 : 1).First();
                    Bracket[i] = d with { Winner = winner.Name };
                }
            }
            UpdateSpectators(room, state);
            var round = Bracket.Where(d => d.Round == state.RoundNumber && !d.Bronze).ToArray();
            if (Bracket.Any(d => d.Winner == null)) return;
            if (round.Length == 1)
            {
                places.Add(round[0].Winner!);
                places.Add(Loser(round[0]));
                if (Bracket.FirstOrDefault(d => d.Bronze) is { } bronze)
                {
                    places.Add(bronze.Winner!);
                    places.Add(Loser(bronze));
                }
                Finish(room, state);
                return;
            }
            state.RoundNumber++;
            Pair(round.Select(d => d.Winner!).ToArray(), state.RoundNumber);
            if (round.Length == 2)
                Bracket.Add(new(state.RoundNumber, Loser(round[0]), Loser(round[1]), null, true));
            state.EndsAtUtc = now.AddSeconds(state.DurationSec);
            Advance(room, state, now, false);
        }
        else if (room.Settings.Mode == GameMode.Blitz && state.RoundNumber < room.Settings.LevelCount)
        {
            room.RoundNumber = ++state.RoundNumber;
            room.MatchEndsAtUtc = state.EndsAtUtc = now.AddSeconds(state.DurationSec);
            foreach (var p in room.Players.Values)
            {
                p.CurrentLevel = state.RoundNumber;
                p.Spectating = false;
                p.WrongAttempts = 0;
            }
            Freeze(room, state, now);
        }
        else Finish(room, state);
    }

    private void Finish(Room room, RoomMatchState state)
    {
        Finished = state.IsExpired = true;
        frozen = null;
        state.IsRunning = state.IsBoardFrozen = room.IsMatchRunning = room.IsBoardFrozen = false;
        state.EndsAtUtc = room.MatchEndsAtUtc = null;
        state.FreezeUntilUtc = room.FreezeUntilUtc = null;
    }
}

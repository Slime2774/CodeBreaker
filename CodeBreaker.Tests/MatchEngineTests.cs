using CodeBreaker.Server.Models;
using CodeBreaker.Server.Services;
using CodeBreaker.Shared.Models;

namespace CodeBreaker.Tests;

public sealed class MatchEngineTests
{
    private static readonly DateTimeOffset Now = DateTimeOffset.UtcNow;

    private static (Room Room, RoomMatchState State) Match(GameMode mode, int count = 2)
    {
        var room = new Room("ABCDEF") { Settings = new(mode, LevelCount: 3, EnableFreeze: true) };
        var state = new RoomMatchState { IsRunning = true, EndsAtUtc = Now.AddMinutes(15), Settings = room.Settings };
        for (int i = 0; i < count; i++) room.Players[$"p{i}"] = new($"p{i}", $"p{i}");
        room.Game.Start(room, state, Now);
        return (room, state);
    }

    [Theory]
    [InlineData(2)]
    [InlineData(4)]
    [InlineData(6)]
    [InlineData(8)]
    [InlineData(10)]
    [InlineData(12)]
    [InlineData(14)]
    [InlineData(16)]
    public void Bracket_ReachesFinalAndRanksBronze(int count)
    {
        Assert.True(MatchEngine.ValidSize(count, BracketMode.AnyEven));
        Assert.Equal(count is 2 or 4 or 8 or 16, MatchEngine.ValidSize(count, BracketMode.PowerOfTwoOnly));
        var (room, state) = Match(GameMode.BattleRoyale, count);
        var game = room.Game;
        for (int i = 0; i <= count && !game.Finished; i++)
        {
            var duel = game.Bracket.First(d => d.Winner == null);
            var winner = room.Players[duel.Left];
            Assert.False(winner.Spectating);
            game.Record(room, state, winner, state.RoundNumber, "ok", true, "Accepted", Now);
        }
        Assert.True(game.Finished);
        Assert.Equal(Math.Ceiling(Math.Log2(count)), state.RoundNumber);
        var ranked = game.Standings(room);
        var final = game.Bracket.Single(d => d.Round == state.RoundNumber && !d.Bronze);
        Assert.Equal(final.Winner, ranked[0].Name);
        Assert.Equal(final.Right, ranked[1].Name);
        if (count > 2) Assert.Equal(game.Bracket.Single(d => d.Bronze).Winner, ranked[2].Name);
    }

    [Fact]
    public void Bracket_TimeoutAndWithdrawalAdvanceRemainingPlayers()
    {
        var (room, state) = Match(GameMode.BattleRoyale, 6);
        var duel = room.Game.Bracket.First(d => d.Right != null);
        room.Game.Withdraw(room, state, duel.Left, Now);
        Assert.Equal(duel.Right, room.Game.Bracket.First(d => d.Left == duel.Left).Winner);
        for (int i = 1; i <= 3; i++)
            room.Game.Advance(room, state, Now.AddMinutes(i * 15), true);
        Assert.True(room.Game.Finished);
        Assert.DoesNotContain(room.Game.Bracket, d => d.Winner == null);
    }

    [Fact]
    public void Reconnect_RequiresTokenAndUnexpiredDeadline()
    {
        Assert.False(MatchEngine.ValidSize(3, BracketMode.AnyEven));
        Assert.False(MatchEngine.ValidSize(18, BracketMode.AnyEven));
        var manager = new RoomManager();
        var room = manager.CreateRoom();
        var player = manager.JoinRoom(room.RoomId, "old", "Alice").Player!;
        room.IsMatchRunning = true;
        Assert.True(manager.ReserveSeat(room, "old", DateTimeOffset.UtcNow));
        var token = player.ResumeToken;
        Assert.Null(manager.Resume(room, "invalid", "other"));
        Assert.Same(player, manager.Resume(room, token, "new"));
        Assert.Null(manager.GetByConnectionId("old").Player);
        Assert.NotEqual(token, player.ResumeToken);
        player.ReconnectUntil = Now.AddSeconds(-1);
        Assert.Null(manager.Resume(room, player.ResumeToken, "late"));
    }

    [Fact]
    public void Sprint_FreezeHidesAttemptsAndScoresUntilTimeExpires()
    {
        var (room, state) = Match(GameMode.Sprint);
        var p = room.Players["p0"];
        room.Game.Record(room, state, p, 1, "", false, "CompilationError", Now);
        room.Game.Record(room, state, p, 1, "", false, "WrongAnswer", Now);
        Assert.Equal(0, p.ToDto().PenaltySeconds);
        room.Game.Record(room, state, p, 1, "code", true, "Accepted", Now.AddMinutes(14));
        Assert.Equal(300, p.ToDto().PenaltySeconds);
        Assert.All(room.ToDto(3).Players, x => Assert.Equal(0, x.Solved));
        room.Game.Advance(room, state, Now.AddMinutes(15), true);
        Assert.Equal(1, room.ToDto(3).Players.First().Solved);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(3)]
    public void Blitz_LastAcceptedSubmissionStartsFullRoundOrFinishes(int count)
    {
        var (room, state) = Match(GameMode.Blitz, count);
        for (int round = 1; round <= 3; round++)
        {
            var now = Now.AddSeconds(10 * round);
            var deadline = state.EndsAtUtc;
            var last = room.Players["p0"];
            foreach (var player in room.Players.Values.Where(p => p != last))
                room.Game.Record(room, state, player, round, "ok", true, "Accepted", now);
            room.Game.Record(room, state, last, round, "", false, "WrongAnswer", now);
            Assert.Equal(round, state.RoundNumber);
            Assert.Equal(deadline, state.EndsAtUtc);
            Assert.False(room.Game.Finished);
            room.Game.Record(room, state, last, round, "ok", true, "Accepted", now);
            Assert.All(room.Players.Values, p => Assert.Equal(round, p.SolvedCount));
            if (round == 3) break;
            Assert.Equal(round + 1, state.RoundNumber);
            Assert.Equal(now.AddSeconds(state.DurationSec), state.EndsAtUtc);
            Assert.Equal(round == 2, state.IsFrozen(now));
            Assert.All(room.Players.Values, p =>
            {
                Assert.Equal(round + 1, p.CurrentLevel);
                Assert.False(p.Spectating);
                Assert.Equal(0, p.WrongAttempts);
            });
        }
        Assert.True(room.Game.Finished);
        Assert.False(state.IsRunning);
        Assert.Null(state.EndsAtUtc);
    }

    [Fact]
    public void Blitz_AdvancesEveryoneAndFreezesFinalRound()
    {
        var (room, state) = Match(GameMode.Blitz);
        var p = room.Players["p0"];
        room.Game.Record(room, state, p, 1, "", false, "WrongAnswer", Now);
        room.Game.Record(room, state, p, 1, "ok", true, "Accepted", Now);
        Assert.Equal(180, p.Score);
        Assert.True(p.Spectating);
        for (int i = 1; i <= 2; i++) room.Game.Advance(room, state, Now.AddMinutes(15*i), true);
        Assert.All(room.Players.Values, x => Assert.Equal(3, x.CurrentLevel));
        Assert.True(state.IsFrozen(Now.AddMinutes(31)));
        room.Game.Advance(room, state, Now.AddMinutes(45), true);
        Assert.True(room.Game.Finished);
    }

    [Fact]
    public void Race_RematchResetsCompletedMatch()
    {
        var (room, state) = Match(GameMode.Race);
        var p = room.Players["p1"];
        for (int i = 1; i <= 3; i++) room.Game.Record(room, state, p, i, "code", true, "Accepted", Now);
        Assert.True(room.Game.Finished);
        Assert.Same(p, room.Game.Standings(room).First());
        room.Game.Start(room, state, Now);
        Assert.Empty(p.Solutions);
        Assert.Equal(0, p.Attempts);
        Assert.Equal(1, p.CurrentLevel);
        Assert.False(p.IsFinished);
    }
}

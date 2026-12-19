using CodeBreaker.Server.Services;
using Xunit;

namespace CodeBreaker.Tests;

public sealed class RoomManagerTests
{
    [Fact]
    public void CreateRoom_GeneratesUniqueSixCharUpperCaseId()
    {
        var manager = new RoomManager();

        var room1 = manager.CreateRoom();
        var room2 = manager.CreateRoom();

        Assert.Equal(6, room1.RoomId.Length);
        Assert.Equal(room1.RoomId.ToUpperInvariant(), room1.RoomId);
        Assert.NotEqual(room1.RoomId, room2.RoomId);
    }

    [Fact]
    public void JoinRoom_ValidPlayer_AddsToRoomAndLookup()
    {
        var manager = new RoomManager();
        var room = manager.CreateRoom();

        var result = manager.JoinRoom(room.RoomId, "conn-1", "Alice");

        Assert.True(result.Success);
        Assert.Null(result.ErrorMessage);
        Assert.NotNull(result.Room);
        Assert.NotNull(result.Player);
        Assert.Equal("Alice", result.Player!.Name);

        var (foundRoom, foundPlayer) = manager.GetByConnectionId("conn-1");
        Assert.Equal(room.RoomId, foundRoom?.RoomId);
        Assert.Equal("Alice", foundPlayer?.Name);
    }

    [Fact]
    public void JoinRoom_DuplicateNameCaseInsensitive_ReturnsFailure()
    {
        var manager = new RoomManager();
        var room = manager.CreateRoom();
        manager.JoinRoom(room.RoomId, "conn-1", "Alice");

        var duplicate = manager.JoinRoom(room.RoomId, "conn-2", "alice");

        Assert.False(duplicate.Success);
        Assert.NotNull(duplicate.ErrorMessage);
        Assert.Single(room.Players);
    }

    [Fact]
    public void JoinRoom_NonExistentRoom_ReturnsFailure()
    {
        var manager = new RoomManager();

        var result = manager.JoinRoom("ZZZZZZ", "conn-1", "Alice");

        Assert.False(result.Success);
        Assert.NotNull(result.ErrorMessage);
    }

    [Fact]
    public void JoinRoom_SameConnectionTwice_ReturnsFailure()
    {
        var manager = new RoomManager();
        var room = manager.CreateRoom();
        manager.JoinRoom(room.RoomId, "conn-1", "Alice");

        var secondJoin = manager.JoinRoom(room.RoomId, "conn-1", "Bob");

        Assert.False(secondJoin.Success);
        Assert.NotNull(secondJoin.ErrorMessage);
    }

    [Fact]
    public void RemovePlayer_LastPlayerLeaves_DeletesRoom()
    {
        var manager = new RoomManager();
        var room = manager.CreateRoom();
        manager.JoinRoom(room.RoomId, "conn-1", "Alice");

        var (removedFrom, removedPlayer) = manager.RemovePlayer("conn-1");

        Assert.Equal(room.RoomId, removedFrom?.RoomId);
        Assert.Equal("Alice", removedPlayer?.Name);
        Assert.Null(manager.GetRoom(room.RoomId));
        Assert.Equal((null, null), manager.GetByConnectionId("conn-1"));
    }

    [Fact]
    public void RemovePlayer_RoomStillHasPlayers_KeepsRoom()
    {
        var manager = new RoomManager();
        var room = manager.CreateRoom();
        manager.JoinRoom(room.RoomId, "conn-1", "Alice");
        manager.JoinRoom(room.RoomId, "conn-2", "Bob");

        manager.RemovePlayer("conn-1");

        var existingRoom = manager.GetRoom(room.RoomId);
        Assert.NotNull(existingRoom);
        Assert.Single(existingRoom!.Players);
        Assert.Equal("Bob", existingRoom.Players.Values.First().Name);
    }
}
using CodeBreaker.Shared.Contracts;
using CodeBreaker.Shared.Models;
using Microsoft.AspNetCore.SignalR;

namespace CodeBreaker.Server.Hubs;

public class GameHub : Hub<IGameHubClient>, IGameHubServer
{
    public Task<JoinRoomResponse> CreateRoom(string playerName)
        => throw new NotImplementedException("Реализуется в feature/server-hub-joinroom");

    public Task<JoinRoomResponse> JoinRoom(string roomId, string playerName)
        => throw new NotImplementedException("Реализуется в feature/server-hub-joinroom");

    public Task<SubmissionResultDto> SubmitCode(string code)
        => throw new NotImplementedException("Реализуется в feature/server-submit-pipeline");

    public Task LeaveRoom()
        => throw new NotImplementedException("Реализуется в feature/server-hub-joinroom");
}

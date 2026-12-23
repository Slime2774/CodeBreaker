using CodeBreaker.Shared.Models;
using Microsoft.AspNetCore.SignalR.Client;

internal static class SmokeTest
{
    public static async Task Run(string endpoint)
    {
        await using var a = new HubConnectionBuilder().WithUrl(endpoint).Build();
        await using var b = new HubConnectionBuilder().WithUrl(endpoint).Build();
        await Task.WhenAll(a.StartAsync(), b.StartAsync());
        string suffix = Guid.NewGuid().ToString("N")[..6];
        string alice = "Alice" + suffix;
        var join = await a.InvokeAsync<JoinRoomResponse>("CreateRoomWithSettings", alice,
            new RoomSettingsDto(Difficulty: "Easy", LevelCount: 1, AllowViewOpponentCode: true));
        string id = join.RoomState!.RoomId;
        if (!(await b.InvokeAsync<OpenRoomDto[]>("GetOpenRooms")).Any(x => x.RoomId == id))
            throw new Exception("Room missing");
        var other = await b.InvokeAsync<JoinRoomResponse>("JoinRoom", id, "Bob" + suffix);
        if (!other.Success) throw new Exception(other.ErrorMessage);
        await a.InvokeAsync("StartMatch", id);
        await b.InvokeAsync("LeaveRoom");
        var tickets = new Dictionary<string, string> { [id] = other.ResumeToken! };
        var seat = (await b.InvokeAsync<OpenRoomDto[]>("GetReturnRooms", tickets)).Single();
        if (seat.RoomId != id || seat.ReturnSeconds is not (>= 1 and <= MatchReturn.Seconds))
            throw new Exception("Missing return seat");
        var resumed = await b.InvokeAsync<JoinRoomResponse>("ResumeRoom", id, other.ResumeToken!);
        if (!resumed.Success || resumed.RoomState?.Players.Count != 2 || resumed.CurrentLevel?.LevelId != 1)
            throw new Exception("Match return failed");
        const string solution = "public class Solution { public bool Solve(string s) { var a=s.Replace(\" \",\"\").ToLowerInvariant();return a.SequenceEqual(a.Reverse()); } }";
        var sample = await a.InvokeAsync<SubmissionResultDto>("RunSamples", solution);
        if (!sample.Success || sample.Outcomes.Count != 2) throw new Exception(sample.Message);
        var result = await a.InvokeAsync<SubmissionResultDto>("SubmitCode", solution);
        if (!result.GameCompleted || !result.Success) throw new Exception(result.Message);
        var code = await b.InvokeAsync<SolutionDto[]>("GetOpponentSolutions", 1);
        if (code.Single().Code != solution) throw new Exception("Solutions missing");
        if (!(await b.InvokeAsync<LeaderDto[]>("GetLeaderboard")).Any(p => p.Player == alice && p.Wins == 1) ||
            (await b.InvokeAsync<HistoryDto[]>("GetMatchHistory", alice)).Single().Place != 1 ||
            (await b.InvokeAsync<int[]>("GetSolvedLevels", alice)).Single() != 1)
            throw new Exception("Invalid SQLite results");
        await a.InvokeAsync("StartMatch", id);
        if ((await a.InvokeAsync<LevelDto>("GetCurrentLevel")).LevelId != 1) throw new Exception("Rematch failed");
        await b.InvokeAsync("LeaveRoom");
        await a.InvokeAsync("LeaveRoom");
        Console.WriteLine("OK: SignalR, match return, samples, submit, podium, SQLite, rematch.");
    }
}

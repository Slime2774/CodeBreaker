using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using CodeBreaker.Client.Services;
using CodeBreaker.Server.Models;
using CodeBreaker.Server.Services;
using CodeBreaker.Shared.Contracts;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;

namespace CodeBreaker.Tests;

public class TeacherAccessTests
{
    [Fact]
    public void RemoteLoginRequiresTls()
    {
        Assert.Throws<ArgumentException>(() => new TeacherClient("http://school.example:5000"));
        using var client = new TeacherClient("wss://school.example/gamehub");
        Assert.Equal("https://school.example", client.Address);
    }

    [Fact]
    public async Task ClientAndServer_AuthValidationConcurrencyAndPersistence()
    {
        var dir = Directory.CreateTempSubdirectory();
        try
        {
            string account = Path.Combine(dir.FullName, "teacher.json");
            string path = Path.Combine(dir.FullName, "levels.json");
            var builder = WebApplication.CreateBuilder();
            builder.Configuration["TeacherFile"] = account;
            builder.Configuration["LevelsPath"] = path;
            builder.Services.AddTeacherAccess();
            builder.Services.AddSingleton<ISandboxExecutor>(WorkerFixture.Create());
            builder.Services.AddSingleton<LevelLoader>();
            await using var app = builder.Build();
            app.MapTeacherAccess();
            var test = new LevelTestCase { InputJson = "[1]", ExpectedOutputJson = "1" };
            LevelConfig Draft(int id, string title, string code = "return x;") => new()
            {
                LevelId = id, Title = title, Description = "Echo", Difficulty = "Easy", Category = "Numbers",
                MethodSignature = "public int Solve(int x)", TargetAlgorithm = code,
                StarterCode = "return 0;", SampleTests = [test,test], HiddenTests = [test,test,test]
            };
            File.WriteAllText(path, JsonSerializer.Serialize(new[] { Draft(1, "Original") }));
            var loader = app.Services.GetRequiredService<LevelLoader>();
            await loader.InitializeAsync();
            app.Urls.Clear();
            app.Urls.Add("http://127.0.0.1:0");
            await app.StartAsync();
            using var http = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };
            using var client = new TeacherClient(app.Urls.Single());
            string password = Guid.NewGuid().ToString();
            Assert.Equal(HttpStatusCode.ServiceUnavailable,
                (await http.PostAsJsonAsync("/teacher/login", new { login = "teacher", password })).StatusCode);
            void Reset() => File.WriteAllText(account, JsonSerializer.Serialize(TeacherAccount.Create("teacher", password)));
            Reset();
            await Assert.ThrowsAsync<InvalidOperationException>(() => client.LoginAsync("teacher", password + "x"));
            var initial = await client.LoginAsync("teacher", password);
            var route = "/teacher/levels/1/" + initial.Revision;
            Assert.Equal(HttpStatusCode.Unauthorized, (await http.GetAsync("/teacher/levels")).StatusCode);
            Assert.Equal(HttpStatusCode.Unauthorized, (await http.PutAsJsonAsync(route, Draft(1, "Edit"))).StatusCode);
            Assert.Equal(HttpStatusCode.Unauthorized, (await http.DeleteAsync(route)).StatusCode);

            var before = File.ReadAllText(path);
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                client.ChangeAsync(initial.Revision, 2, Draft(2, "Broken", "return 0;")));
            Assert.Equal(before, File.ReadAllText(path));
            var added = await client.ChangeAsync(initial.Revision, 2, Draft(2, "New"));
            Assert.Equal(2, loader.TotalLevels);
            await Assert.ThrowsAsync<InvalidOperationException>(() => client.ChangeAsync(initial.Revision, 2, null));
            var edited = await client.ChangeAsync(added.Revision, 2, Draft(2, "Edited"));
            Assert.Equal("Edited", loader.GetLevelConfig(2)!.Title);
            var removed = await client.ChangeAsync(edited.Revision, 1, null);
            Assert.Equal(2, Assert.Single(removed.Levels).LevelId);
            Assert.Equal("Edited", Assert.Single(new CodeBreaker.Admin.LevelBank(path).Levels).Title);
            Reset();
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                client.ChangeAsync(removed.Revision, 2, Draft(2, "Old session")));
            Assert.Equal("Edited", loader.GetLevelConfig(2)!.Title);
            await app.StopAsync();
        }
        finally { dir.Delete(true); }
    }
}

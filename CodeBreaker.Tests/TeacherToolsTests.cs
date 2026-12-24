using CodeBreaker.Admin;
using CodeBreaker.Server.Models;
using CodeBreaker.Shared.Contracts;

namespace CodeBreaker.Tests;

public class TeacherToolsTests
{
    [Fact]
    public void Bank_RoundTripsEditsAndPreservesPreviousFile()
    {
        string path = Path.GetTempFileName();
        try
        {
            File.WriteAllText(path, """[{"LevelId":1,"Title":"Existing"}]""");
            var bank = new LevelBank(path);
            LevelConfig Draft(string title, string input = "[1]") {
                var test = new LevelTestCase { InputJson = input, ExpectedOutputJson = "1" };
                return new LevelConfig {
                    LevelId = 2, Title = title, Description = "Echo", Difficulty = "Easy", Category = "Numbers",
                    MethodSignature = "public int Solve(int x)", TargetAlgorithm = "return x;",
                    StarterCode = "return 0;", SampleTests = [test,test], HiddenTests = [test,test,test]
                };
            }
            Assert.Throws<InvalidDataException>(() => bank.Save(Draft("")));
            Assert.Throws<InvalidDataException>(() => bank.Save(Draft("Invalid", "1")));
            bank.Save(Draft("New"));
            var stale = new LevelBank(path);
            bank.Save(Draft("Edited"));
            Assert.Throws<IOException>(() => stale.Delete(1));
            Assert.Equal("Edited", new LevelBank(path).Levels[1].Title);
            Assert.Equal("New", new LevelBank(path + ".bak").Levels[1].Title);
            bank.Delete(2);
            Assert.Equal("Existing", Assert.Single(new LevelBank(path).Levels).Title);
            Assert.Throws<InvalidDataException>(() => bank.Delete(1));
        }
        finally { File.Delete(path); File.Delete(path + ".bak"); }
    }

    [Fact]
    public async Task Worker_ReturnsActualOutputWithoutComparingIt()
    {
        var worker = WorkerFixture.Create();
        var request = new SandboxRequest("return a+b;", "public int Solve(int a, int b)",
            [new("[25,13]", "null")], [], CustomRun: true);
        var result = await worker.ExecuteAsync(request, default);
        Assert.True(result.Success, result.Message);
        var outcome = Assert.Single(result.Outcomes);
        Assert.Equal("38", outcome.ActualOutput);
        Assert.Null(outcome.ExpectedOutput);
        Assert.False((await worker.ExecuteAsync(request with { SampleTests = [new("[1]", "null")] }, default)).Success);
        Assert.Equal("CompilationError", (await worker.ExecuteAsync(request with { PlayerCode = "return ;" }, default)).Status);
    }
}

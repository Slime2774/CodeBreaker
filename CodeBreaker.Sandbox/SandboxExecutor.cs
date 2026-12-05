using CodeBreaker.Shared.Contracts;

namespace CodeBreaker.Sandbox;

public class SandboxExecutor : ISandboxExecutor
{
    public Task<SandboxExecutionResult> ExecuteAsync(
        SandboxRequest request,
        CancellationToken cancellationToken)
    {
        throw new NotImplementedException("Реализуется в задачах песочницы (Неделя 1-2).");
    }
}

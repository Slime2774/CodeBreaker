using CodeBreaker.Shared.Contracts;
using CodeBreaker.Shared.Models;

namespace CodeBreaker.Sandbox.Reporting;

public interface ITestReportMasker
{
    SandboxExecutionResult MaskReport(
        SandboxExecutionResult rawResult,
        int sampleTestsCount,
        bool hideActualOutputOnFailedHiddenTests = false);

    IReadOnlyList<TestOutcomeDto> MaskOutcomes(
        IReadOnlyList<TestOutcomeDto> outcomes,
        int sampleTestsCount,
        bool hideActualOutputOnFailedHiddenTests = false);
}
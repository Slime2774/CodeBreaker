using CodeBreaker.Shared.Contracts;
using CodeBreaker.Shared.Models;

namespace CodeBreaker.Sandbox.Reporting;

public sealed class TestReportMasker : ITestReportMasker
{
    public SandboxExecutionResult MaskReport(
        SandboxExecutionResult rawResult,
        int sampleTestsCount,
        bool hideActualOutputOnFailedHiddenTests = false)
    {
        ArgumentNullException.ThrowIfNull(rawResult);

        var maskedOutcomes = MaskOutcomes(
            rawResult.Outcomes,
            sampleTestsCount,
            hideActualOutputOnFailedHiddenTests);

        return rawResult with { Outcomes = maskedOutcomes };
    }

    public IReadOnlyList<TestOutcomeDto> MaskOutcomes(
        IReadOnlyList<TestOutcomeDto> outcomes,
        int sampleTestsCount,
        bool hideActualOutputOnFailedHiddenTests = false)
    {
        ArgumentNullException.ThrowIfNull(outcomes);
        if (sampleTestsCount < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(sampleTestsCount));
        }

        var result = new List<TestOutcomeDto>(outcomes.Count);

        for (var i = 0; i < outcomes.Count; i++)
        {
            var outcome = outcomes[i];
            var isHidden = outcome.IsHidden || outcome.TestIndex >= sampleTestsCount;

            if (!isHidden)
            {
                result.Add(outcome with { IsHidden = false });
                continue;
            }

            var actualOutput = (!outcome.Passed && hideActualOutputOnFailedHiddenTests)
                ? null
                : outcome.ActualOutput;

            result.Add(outcome with
            {
                IsHidden = true,
                Input = null,
                ExpectedOutput = null,
                ActualOutput = actualOutput
            });
        }

        return result;
    }
}
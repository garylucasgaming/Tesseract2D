using System.Xml.Linq;

namespace Editor.Backend.Diagnostics;

/// <summary>Aggregated outcome of one `dotnet test` run, parsed from its TRX file.</summary>
internal sealed record TestRunSummary(
    int Passed,
    int Failed,
    int Skipped,
    IReadOnlyList<string> FailedTests);

/// <summary>
/// Parses the minimal slice of a Visual Studio TRX file the Test Runner panel
/// needs: total passed/failed/skipped counts and the failing test names. TRX is
/// XML (<c>UnitTestResult</c> elements with <c>testName</c>/<c>outcome</c>
/// attributes); we match by local name so the namespace version pinned in the
/// logger output does not matter.
/// </summary>
internal static class TestRunTrxParser
{
    /// <summary>Outcome values other than Passed/Failed (NotExecuted, Inconclusive, ...).</summary>
    private static readonly HashSet<string> SkippedOutcomes = new(StringComparer.OrdinalIgnoreCase)
    {
        "NotExecuted",
        "Inconclusive",
        "Aborted",
        "PassedButRunAborted",
    };

    public static TestRunSummary Parse(TextReader reader)
    {
        var document = XDocument.Load(reader);
        var results = document
            .Descendants()
            .Where(element => element.Name.LocalName == "UnitTestResult")
            .ToList();

        var passed = 0;
        var failed = 0;
        var skipped = 0;
        var failedTests = new List<string>();
        foreach (var result in results)
        {
            var outcome = result.Attribute("outcome")?.Value ?? string.Empty;
            if (string.Equals(outcome, "Passed", StringComparison.OrdinalIgnoreCase))
            {
                passed++;
            }
            else if (string.Equals(outcome, "Failed", StringComparison.OrdinalIgnoreCase))
            {
                failed++;
                var testName = result.Attribute("testName")?.Value;
                if (!string.IsNullOrEmpty(testName))
                {
                    failedTests.Add(testName);
                }
            }
            else if (SkippedOutcomes.Contains(outcome))
            {
                skipped++;
            }
            else
            {
                // Unknown outcome values (logger changes, custom adapters) are
                // counted as skipped so totals stay consistent with the sum.
                skipped++;
            }
        }

        return new TestRunSummary(passed, failed, skipped, failedTests.Distinct(StringComparer.Ordinal).ToList());
    }

    public static TestRunSummary Parse(string trxContent)
    {
        using var reader = new StringReader(trxContent);
        return Parse(reader);
    }
}

using System.Runtime.CompilerServices;
using Xunit.Abstractions;

namespace Ksyrt.Tests.Conformance;

/// <summary>
/// The conformance runner: one parameterised test over the vendored cases of Kaitai's test suite,
/// and <c>passing.txt</c>, the committed list of the cases that pass. A case that passes without
/// being listed fails here until it is added - a newly passing case is a change to record - and a
/// listed case that does not pass is a regression, so the list only ever grows. A case that is
/// neither is a known gap: its reason is in the summary this class prints.
///
/// <para>Set <c>KSYRT_UPDATE_CONFORMANCE=1</c> to rewrite <c>passing.txt</c> from a run.</para>
/// </summary>
public class ConformanceRunnerTests(ITestOutputHelper output)
{
    private static readonly Lazy<IReadOnlyDictionary<string, CaseResult>> Results = new(() =>
    {
        var results = new Dictionary<string, CaseResult>(StringComparer.Ordinal);
        foreach (var id in KstCase.Ids)
        {
            results[id] = ConformanceRunner.Run(id);
        }

        return results;
    });

    private static readonly Lazy<HashSet<string>> Listed = new(() => File
        .ReadAllLines(Path.Combine(AppContext.BaseDirectory, "Conformance", "passing.txt"))
        .Select(line => line.Trim())
        .Where(line => line.Length > 0 && line[0] != '#')
        .ToHashSet(StringComparer.Ordinal));

    [Fact]
    public void TheCasesAreThere() => Assert.True(KstCase.Ids.Count >= 300, $"Found {KstCase.Ids.Count} cases.");

    [Theory]
    [MemberData(nameof(KstCase.IdData), MemberType = typeof(KstCase))]
    public void Case_MatchesThePassingList(string id)
    {
        var result = Results.Value[id];
        var isListed = Listed.Value.Contains(id);
        if (result.Passed)
        {
            Assert.True(isListed, $"{id} passes now: add it to Conformance/passing.txt (or set KSYRT_UPDATE_CONFORMANCE=1).");
        }
        else
        {
            Assert.False(isListed, $"{id} is a regression ({result.Category}): {result.Detail}");
        }
    }

    [Fact]
    public void EveryListedCase_IsACase()
    {
        var unknown = Listed.Value.Where(id => !KstCase.Ids.Contains(id)).ToList();
        Assert.True(unknown.Count == 0, "passing.txt lists cases that do not exist: " + string.Join(", ", unknown));
    }

    [Fact]
    public void Summary_SaysWhyTheOthersDoNot()
    {
        var results = Results.Value.Values.ToList();
        var passed = results.Count(result => result.Passed);
        output.WriteLine($"{passed} of {results.Count} cases pass.");
        foreach (var group in results.Where(result => !result.Passed).GroupBy(result => result.Category).OrderByDescending(grouped => grouped.Count()))
        {
            output.WriteLine($"-- {group.Key}: {group.Count()}");
            foreach (var result in group.OrderBy(result => result.Id, StringComparer.Ordinal))
            {
                output.WriteLine($"   {result.Id}: {result.Detail}");
            }
        }

        if (Environment.GetEnvironmentVariable("KSYRT_UPDATE_CONFORMANCE") == "1")
        {
            var lines = new List<string> { "# The Kaitai test-suite cases that pass, one id per line (see README.md)." };
            lines.AddRange(results.Where(result => result.Passed).Select(result => result.Id).Order(StringComparer.Ordinal));
            File.WriteAllLines(SourcePath(), lines);
            output.WriteLine("Rewrote " + SourcePath());
        }
    }

    private static string SourcePath([CallerFilePath] string here = "") => Path.Combine(Path.GetDirectoryName(here)!, "passing.txt");
}

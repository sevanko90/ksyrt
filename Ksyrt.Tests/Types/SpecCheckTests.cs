using System.Runtime.CompilerServices;
using Ksyrt.Specs;
using Ksyrt.Tests.Support;
using Ksyrt.Types;
using Xunit.Abstractions;

namespace Ksyrt.Tests.Types;

/// <summary>
/// The suite's deliberately broken specs (<c>formats_err/</c>): each opens with the error the
/// reference compiler gives, and <c>formats_err_passing.txt</c> lists those for which Ksyrt gives
/// the same - found loading or by <see cref="KsSpecChecks.Check"/> - at the same line, called by the
/// problem the compiler's sentence means (wording is the compiler's own). As for <c>passing.txt</c>,
/// a newly passing case fails until it is listed and a listed one that stops is a regression;
/// <c>KSYRT_UPDATE_CONFORMANCE=1</c> rewrites the list. A case that is not listed is on the written
/// list in <c>Conformance/README.md</c>, with its reason.
/// </summary>
public class SpecCheckTests(ITestOutputHelper output)
{
    /// <summary>Specs of <c>formats_err/</c> that are not errors: the specs others import.</summary>
    private static readonly HashSet<string> Helpers = new(StringComparer.Ordinal) { "params_def_subtype_imported.ksy", "params_def_top_imported.ksy" };

    private static readonly Lazy<IReadOnlyDictionary<string, string>> Results = new(() =>
    {
        var results = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var name in ConformanceSpecs.Errors.All)
        {
            if (!Helpers.Contains(name))
            {
                results[name] = Run(name);
            }
        }

        return results;
    });

    private static readonly Lazy<HashSet<string>> Listed = new(() => File
        .ReadAllLines(Path.Combine(AppContext.BaseDirectory, "Conformance", "formats_err_passing.txt"))
        .Select(line => line.Trim())
        .Where(line => line.Length > 0 && line[0] != '#')
        .ToHashSet(StringComparer.Ordinal));

    /// <summary>Every spec of <c>formats_err/</c> that is an error.</summary>
    public static TheoryData<string> ErrorNames
    {
        get
        {
            var names = new TheoryData<string>();
            foreach (var name in ConformanceSpecs.Errors.All)
            {
                if (!Helpers.Contains(name))
                {
                    names.Add(name);
                }
            }

            return names;
        }
    }

    [Theory]
    [MemberData(nameof(ErrorNames))]
    public void ABrokenSpec_IsReported_Exactly_WhenItIsListed(string name)
    {
        var why = Results.Value[name];
        var passes = why.Length == 0;
        Assert.True(passes == Listed.Value.Contains(name), passes ? $"{name} is now reported as the compiler does: add it to Conformance/formats_err_passing.txt." : $"{name} is no longer reported: {why}");
    }

    [Fact]
    public void EveryListedSpec_Exists()
        => Assert.All(Listed.Value, name => Assert.Contains(name, ConformanceSpecs.Errors.All));

    [Fact]
    public void ACorrectSpec_HasNothingToReport()
        => Assert.Empty(KsySpec.Load("meta: {id: t, endian: le}\nseq:\n  - {id: len, type: u1}\n  - {id: body, size: len}\n").Check());

    [Fact]
    public void AProblem_IsAtTheExpressionAndWhatItIs()
    {
        var spec = KsySpec.Load("meta: {id: t, endian: le}\nseq:\n  - id: len\n    type: u1\n  - id: body\n    size: len + missing\n");

        var problem = Assert.Single(spec.Check());

        Assert.Equal((SpecProblem.UnknownName, SpecSeverity.Error, new SpecPosition(6, 17)), (problem.Problem, problem.Severity, problem.Position));
    }

    [Fact]
    public void AnEncodingSpeltOddly_IsAWarning_AndAnUnknownOneToo()
    {
        var spec = KsySpec.Load("meta: {id: t}\nseq:\n  - {id: a, type: strz, encoding: utf-8}\n  - {id: b, type: strz, encoding: nowhere}\n");

        var problems = spec.Check();

        Assert.Equal([SpecProblem.NonCanonicalEncoding, SpecProblem.UnknownEncoding], problems.Select(problem => problem.Problem));
        Assert.All(problems, problem => Assert.Equal(SpecSeverity.Warning, problem.Severity));
    }

    [Fact]
    public void AProblemInAnImport_IsFollowedByTheImportsIdentity()
    {
        var resolver = new DictionaryResolver(new Dictionary<string, string> { ["child"] = "meta: {id: child}\nseq:\n  - {id: x, type: u1, if: 5}\n" });
        var spec = KsySpec.Load("meta: {id: t, imports: [child]}\nseq:\n  - {id: c, type: child}\n", new SpecOptions { ImportResolver = resolver });

        var problem = Assert.Single(spec.Check());

        Assert.Equal((SpecProblem.TypeMismatch, "mem:child"), (problem.Problem, problem.Source));
    }

    [Fact]
    public void Summary_SaysWhyTheOthersAreNot()
    {
        var failing = Results.Value.Where(result => result.Value.Length > 0).OrderBy(result => result.Key, StringComparer.Ordinal).ToList();
        output.WriteLine($"{Results.Value.Count - failing.Count} of {Results.Value.Count} broken specs are reported as the compiler does.");
        foreach (var (name, why) in failing)
        {
            output.WriteLine($"   {name}: {why}");
        }

        if (Environment.GetEnvironmentVariable("KSYRT_UPDATE_CONFORMANCE") == "1")
        {
            var lines = new List<string> { "# The formats_err specs Ksyrt reports as the compiler does, one name per line (see Conformance/README.md)." };
            lines.AddRange(Results.Value.Where(result => result.Value.Length == 0).Select(result => result.Key).Order(StringComparer.Ordinal));
            File.WriteAllLines(SourcePath(), lines);
        }
    }

    /// <summary>Empty when the spec is reported as its comment says; otherwise why not.</summary>
    private static string Run(string name)
    {
        var spec = ConformanceSpecs.Errors.Load(name);
        var expected = ExpectedSpecError.Read(name, ConformanceSpecs.Errors.Read(name));
        if (expected is null)
        {
            return "its comment names no error";
        }

        // The comment may name an imported spec, which is where its path leads.
        var named = expected.SpecName is { } id && !string.Equals(id, Path.GetFileNameWithoutExtension(name), StringComparison.Ordinal)
            ? spec.Imports.FirstOrDefault(imported => string.Equals(imported.Root.Name, id, StringComparison.Ordinal))
            : spec;
        if (named is null)
        {
            return $"the comment is of {expected.SpecName}, which is not an import";
        }

        var (first, last) = expected.LinesIn(named.Document);
        if (first == 0)
        {
            return $"the comment's path {expected.Path} leads nowhere in the spec";
        }

        var problems = expected.Problems;
        var found = spec.Diagnostics.Where(diagnostic => diagnostic.Problem != SpecProblem.ImportNotFound || problems.Contains(SpecProblem.ImportNotFound)).Concat(spec.Check()).ToList();
        foreach (var diagnostic in found)
        {
            var inNamed = ReferenceEquals(named, spec) ? diagnostic.Source is null : diagnostic.Source == named.Identity;
            if (inNamed && diagnostic.Position.Line >= first && diagnostic.Position.Line <= last && problems.Contains(diagnostic.Problem))
            {
                return string.Empty;
            }
        }

        return $"expected {string.Join("/", problems)} at line {first} ({expected.Message}); got " + (found.Count == 0 ? "nothing" : string.Join(" | ", found.Take(3)));
    }

    private static string SourcePath([CallerFilePath] string here = "")
        => Path.Combine(Path.GetDirectoryName(Path.GetDirectoryName(here))!, "Conformance", "formats_err_passing.txt");
}

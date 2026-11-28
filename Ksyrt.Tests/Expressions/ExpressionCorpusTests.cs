using Ksyrt.Expressions;
using Ksyrt.Specs;
using Ksyrt.Tests.Support;
using Xunit.Abstractions;

namespace Ksyrt.Tests.Expressions;

/// <summary>
/// Every expression in the suite's vendored specs parses: every one of <c>formats/</c>, and every
/// <c>type</c> and <c>process</c> reference with its arguments. Of <c>formats_err/</c>, the specs
/// whose expected error is in parsing an expression give it, at the offset the compiler's
/// message names; every other one parses clean, its error being one of types or meaning, which
/// the checker reports once step 4 resolves names (or a later step's).
/// </summary>
public class ExpressionCorpusTests(ITestOutputHelper output)
{
    /// <summary>
    /// The <c>formats_err</c> specs whose error is a parse error, with the problem, the path of the
    /// key holding the expression, and the 0-based offset in its text (the compiler's 1-based
    /// column, less one).
    /// </summary>
    public static TheoryData<string, ExpressionProblem, string, int> ParseErrors => new()
    {
        { "expr_bad_id_inst_value.ksy", ExpressionProblem.InvalidName, "/instances/foo/value", 0 },
        { "expr_bad_id_size.ksy", ExpressionProblem.InvalidName, "/seq/foo/size", 0 },
        { "expr_broken_inst_value.ksy", ExpressionProblem.Syntax, "/instances/foo/value", 2 },
        { "expr_broken_kind_str_unclosed.ksy", ExpressionProblem.Syntax, "/instances/qux/value", 0 },
        { "expr_broken_kind_unbalanced.ksy", ExpressionProblem.Syntax, "/seq/magic/size", 0 },
        { "expr_broken_kind_wrong_and.ksy", ExpressionProblem.Syntax, "/instances/both/value", 9 },
        { "expr_broken_switch_cases.ksy", ExpressionProblem.Syntax, "/seq/foo/type/cases", 0 },
        { "expr_broken_switch_on.ksy", ExpressionProblem.Syntax, "/seq/foo/type/switch-on", 2 },
        { "expr_broken_switch_params_call.ksy", ExpressionProblem.Syntax, "/seq/foo/type/cases/42", 6 },
        { "expr_broken_valid_eq_long.ksy", ExpressionProblem.Syntax, "/seq/foo/valid/eq", 2 },
        { "expr_broken_valid_eq_short.ksy", ExpressionProblem.Syntax, "/seq/foo/valid", 2 },
        { "params_call_malformed.ksy", ExpressionProblem.Syntax, "/seq/buf/type", 12 },
        { "switch_cases_malformed_quoting2.ksy", ExpressionProblem.InvalidName, "/seq/foo/type/cases", 0 },
    };

    private static IEnumerable<(SpecExpression Found, IReadOnlyList<ExpressionDiagnostic> Diagnostics)> Parse(KsySpec spec)
    {
        foreach (var found in SpecExpressions.In(spec))
        {
            var text = found.Scalar.Text;
            yield return (found, found.IsReference ? ExpressionParser.ParseReference(text).Diagnostics : ExpressionParser.Parse(text).Diagnostics);
        }
    }

    [Theory]
    [MemberData(nameof(ConformanceSpecs.FormatNames), MemberType = typeof(ConformanceSpecs))]
    public void EveryExpression_InEverySpec_Parses(string name)
    {
        var spec = KsySpec.Load(ConformanceSpecs.Formats.Read(name));
        var failures = Parse(spec)
            .Where(parsed => parsed.Diagnostics.Count > 0)
            .Select(parsed => $"{parsed.Found.Path} '{parsed.Found.Scalar.Text}': {string.Join("; ", parsed.Diagnostics)}")
            .ToList();

        Assert.True(failures.Count == 0, string.Join(Environment.NewLine, failures));
    }

    [Fact]
    public void TheCorpus_HoldsManyExpressions()
    {
        var expressions = 0;
        var references = 0;
        foreach (var name in ConformanceSpecs.Formats.All)
        {
            foreach (var found in SpecExpressions.In(KsySpec.Load(ConformanceSpecs.Formats.Read(name))))
            {
                _ = found.IsReference ? references++ : expressions++;
            }
        }

        output.WriteLine($"{expressions} expressions and {references} type and process references in {ConformanceSpecs.Formats.All.Count} specs.");
        Assert.True(expressions > 900, $"Found {expressions} expressions.");
        Assert.True(references > 900, $"Found {references} references.");
    }

    [Theory]
    [MemberData(nameof(ParseErrors))]
    public void AnErrorSpecMeantToFailParsing_GivesTheParseError(string name, ExpressionProblem problem, string path, int offset)
    {
        var spec = KsySpec.Load(ConformanceSpecs.Errors.Read(name));
        var failed = Parse(spec).Where(parsed => parsed.Diagnostics.Count > 0).ToList();

        var (found, diagnostics) = Assert.Single(failed);
        Assert.EndsWith(path, found.Path, StringComparison.Ordinal);
        var diagnostic = Assert.Single(diagnostics);
        Assert.Equal((problem, offset), (diagnostic.Problem, diagnostic.Offset));
        Assert.Equal(found.Scalar.Position.Line, diagnostic.PositionIn(found.Scalar).Line);
    }

    [Theory]
    [MemberData(nameof(ConformanceSpecs.ErrorNames), MemberType = typeof(ConformanceSpecs))]
    public void EveryOtherErrorSpec_ParsesClean(string name)
    {
        if (ParseErrors.Any(row => (string)row[0] == name))
        {
            return;
        }

        var spec = KsySpec.Load(ConformanceSpecs.Errors.Read(name));
        var failures = Parse(spec)
            .Where(parsed => parsed.Diagnostics.Count > 0)
            .Select(parsed => $"{parsed.Found.Path} '{parsed.Found.Scalar.Text}': {string.Join("; ", parsed.Diagnostics)}")
            .ToList();

        Assert.True(failures.Count == 0, string.Join(Environment.NewLine, failures));
    }

    [Fact]
    public void AParseError_PointsAtItsColumnInTheFile()
    {
        // expr_broken_inst_value.ksy: "    value: '1 *'" on line 8; the '*' is column 15.
        var spec = KsySpec.Load(ConformanceSpecs.Errors.Read("expr_broken_inst_value.ksy"));
        var (found, diagnostics) = Assert.Single(Parse(spec), parsed => parsed.Diagnostics.Count > 0);
        Assert.Equal(new SpecPosition(8, 15), diagnostics[0].PositionIn(found.Scalar));
    }
}

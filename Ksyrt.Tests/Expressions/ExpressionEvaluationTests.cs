using Ksyrt.Expressions;
using Ksyrt.Specs;
using Ksyrt.Tests.Support;

namespace Ksyrt.Tests.Expressions;

/// <summary>
/// Evaluation failures are results, never exceptions, each pointing at the part that failed;
/// what a runtime answers incomplete or pending passes through unchanged; and compiling once
/// then evaluating many times allocates nothing for integer and boolean results.
/// </summary>
public class ExpressionEvaluationTests
{
    private static readonly TestExpressionScope Empty = new();

    [Theory]
    [InlineData("1 / 0", 0, 5, "zero")]
    [InlineData("1 + 5 / (2 - 2)", 4, 11, "zero")]
    [InlineData("5 % 0", 0, 5, "zero")]
    [InlineData("5 % -3", 0, 6, "positive")]
    [InlineData("1 << -1", 0, 7, "negative")]
    [InlineData("1 >> -1", 0, 7, "negative")]
    [InlineData("[1, 2][2]", 0, 9, "outside")]
    [InlineData("[1, 2][-1]", 0, 10, "outside")]
    [InlineData("[1, 300][5]", 0, 11, "outside")]
    [InlineData("[].first", 0, 8, "empty")]
    [InlineData("[].min", 0, 6, "empty")]
    [InlineData("'9173abc'.to_i", 0, 14, "not an integer")]
    [InlineData("'123_.^'.to_i", 0, 13, "not an integer")]
    [InlineData("''.to_i", 0, 7, "not an integer")]
    [InlineData("'-'.to_i", 0, 8, "not an integer")]
    [InlineData("'18446744073709551616'.to_i", 0, 27, "not an integer")]
    [InlineData("'10'.to_i(1)", 0, 12, "radix")]
    [InlineData("'10'.to_i(37)", 0, 13, "radix")]
    [InlineData("'abc'.substring(2, 1)", 0, 21, "outside")]
    [InlineData("'abc'.substring(0, 4)", 0, 21, "outside")]
    [InlineData("'abc'.substring(-1, 2)", 0, 22, "outside")]
    [InlineData("(1.0 / 0).to_i", 0, 14, "no integer")]
    [InlineData("1e30.to_i", 0, 9, "no integer")]
    public void Failures_AreResults_AtTheFailingPart(string text, int offset, int length, string message)
    {
        var evaluation = Empty.Evaluate(text);
        Assert.Equal(ExpressionStatus.Failed, evaluation.Status);
        Assert.Equal((offset, length), (evaluation.Failure!.Offset, evaluation.Failure.Length));
        Assert.Contains(message, evaluation.Failure.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ARuntimeFailure_PassesThrough()
    {
        var scope = new TestExpressionScope().WithEvaluation("gone", KsType.Integer, KsEvaluation.Failed("could not read 'gone'"));
        var evaluation = scope.Evaluate("gone + 1");
        Assert.Equal(ExpressionStatus.Failed, evaluation.Status);
        Assert.Equal("could not read 'gone'", evaluation.Failure!.Message);
    }

    [Theory]
    [InlineData(ExpressionStatus.Incomplete)]
    [InlineData(ExpressionStatus.Pending)]
    public void IncompleteAndPending_PassThrough(ExpressionStatus status)
    {
        var answer = status == ExpressionStatus.Incomplete ? KsEvaluation.Incomplete : KsEvaluation.Pending;
        var scope = new TestExpressionScope().WithEvaluation("later", KsType.Integer, answer);
        Assert.Equal(status, scope.Evaluate("(later + 1) * 2 == 4").Status);
        Assert.Equal(status, scope.Evaluate("[later].as<bytes>").Status);
        Assert.Equal(status, scope.Evaluate("f\"{later}\"").Status);
    }

    [Fact]
    public void AValueOfTheWrongKind_FromARuntime_IsAFailure_NotACrash()
    {
        var scope = new TestExpressionScope().With("lying", KsType.Integer, KsValue.FromString("not a number"));
        var evaluation = scope.Evaluate("lying + 1");
        Assert.Equal(ExpressionStatus.Failed, evaluation.Status);
        Assert.Contains("'lying'", evaluation.Failure!.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ConstantExpressions_NeedNoRuntime()
    {
        var compiled = Empty.Compile("-1");
        Assert.True(compiled.IsConstant);
        Assert.True(Empty.Compile("sizeof<u4>").IsConstant);
        Assert.True(Empty.Compile("[1, 2.5]").IsConstant);
        Assert.False(new TestExpressionScope().WithInteger("x", 1).Compile("x").IsConstant);
    }

    [Fact]
    public void ACompiledExpression_IsEvaluatedManyTimes_WithoutReparsing()
    {
        var scope = new TestExpressionScope().WithExpression("n", "40").WithInteger("x", 2);
        var compiled = scope.Compile("n + x == 42");
        for (var i = 0; i < 100; i++)
        {
            Assert.True(compiled.Evaluate(scope).Result.AsBoolean());
        }

        Assert.Equal(100, scope.Reads["x"]);
    }

    [Fact]
    public void IntegerAndBooleanResults_AllocateNothing()
    {
        var scope = new CountingRuntime();
        var arithmetic = KsExpression.Compile("(a * 3 + 7) / 2 % 1000 - (a << 2) + (a & 0xff)", scope).Expression!;
        var comparison = KsExpression.Compile("a > 10 and a % 7 != 3 or not (a == 5)", scope).Expression!;
        var mixed = KsExpression.Compile("[1, 2, 3][a % 3] + (a > 2 ? 18446744073709551615 / 3 : -1)", scope).Expression!;

        // Warm up past tiered compilation's promotion (30 calls, then a background recompile), so no
        // first-call or tier-up cost lands inside the measurement.
        for (var i = 0; i < 2_000; i++)
        {
            arithmetic.Evaluate(scope);
            comparison.Evaluate(scope);
            mixed.Evaluate(scope);
        }

        // A real allocation per evaluation shows in every round; a one-off runtime cost on this thread (a
        // tier-up or an on-stack replacement landing late, which a loaded machine delays) shows in a few at
        // most. So the test passes on the first round that allocates nothing, and fails only if none does.
        long sum = 0;
        long allocated = -1;
        for (var round = 0; round < 20 && allocated != 0; round++)
        {
            var before = GC.GetAllocatedBytesForCurrentThread();
            for (var i = 0; i < 100_000; i++)
            {
                scope.Counter = i;
                sum += arithmetic.Evaluate(scope).Result.Bits;
                sum += comparison.Evaluate(scope).Result.Bits;
                sum += mixed.Evaluate(scope).Result.Bits;
            }

            allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        }

        Assert.NotEqual(0, sum);
        Assert.Equal(0, allocated);
    }

    [Fact]
    public void ComparingByteRanges_AllocatesNothing()
    {
        var input = new Ksyrt.Input.MemoryInput(new byte[] { 1, 2, 3, 1, 2, 3 });
        var scope = new TestExpressionScope()
            .With("a", KsType.Bytes, KsValue.FromByteRange(input, new Ksyrt.Streams.ByteRange(0, 3)))
            .With("b", KsType.Bytes, KsValue.FromByteRange(input, new Ksyrt.Streams.ByteRange(3, 3)));
        var compiled = scope.Compile("a == b and a[2] == 3 and a.max == 3 and a < [1, 2, 4]");
        compiled.Evaluate(scope);

        var before = GC.GetAllocatedBytesForCurrentThread();
        for (var i = 0; i < 1000; i++)
        {
            Assert.True(compiled.Evaluate(scope).Result.AsBoolean());
        }

        // The test scope counts reads in a dictionary, which allocates nothing once its keys exist.
        Assert.Equal(0, GC.GetAllocatedBytesForCurrentThread() - before);
    }

    [Theory]
    [InlineData("1 *", SpecScalarStyle.Plain, 4, 9)]
    [InlineData("1 *", SpecScalarStyle.SingleQuoted, 4, 10)]
    [InlineData("1 *", SpecScalarStyle.DoubleQuoted, 4, 10)]
    [InlineData("'a' + 1 *", SpecScalarStyle.SingleQuoted, 4, 18)]
    public void Diagnostics_MapToTheFile_ThroughTheirScalar(string text, SpecScalarStyle style, int line, int column)
    {
        var scalar = new SpecScalar(text, style, new SpecPosition(4, 7));
        var diagnostic = Assert.Single(ExpressionParser.Parse(text).Diagnostics);
        Assert.Equal(new SpecPosition(line, column), diagnostic.PositionIn(scalar));
    }

    [Fact]
    public void Diagnostics_InABlockScalar_MapToTheirLine()
    {
        var scalar = new SpecScalar("a +\n  b +\n  *\n", SpecScalarStyle.Literal, new SpecPosition(10, 12));
        var diagnostic = Assert.Single(ExpressionParser.Parse(scalar.Text).Diagnostics);
        Assert.Equal(13, diagnostic.PositionIn(scalar).Line);
    }

    /// <summary>A runtime with one integer name, <c>a</c>, whose value a test sets; it allocates nothing.</summary>
    private sealed class CountingRuntime : IExpressionScope, IExpressionRuntime
    {
        public long Counter { get; set; }

        public bool TryResolveName(string name, out KsNameBinding binding)
        {
            binding = new KsNameBinding(KsType.Unsigned(4), 0);
            return name == "a";
        }

        public IExpressionEnum? FindEnum(IReadOnlyList<string> path) => null;

        public IExpressionUserType? FindType(IReadOnlyList<string> path) => null;

        public KsEvaluation ReadName(int slot) => KsEvaluation.Done(KsValue.FromInt64(this.Counter));
    }
}

using BenchmarkDotNet.Attributes;
using Ksyrt.Expressions;

namespace Ksyrt.Tests.Benchmarks;

/// <summary>
/// Evaluating a compiled expression, the cost a <c>repeat-until</c> condition or a <c>size</c>
/// pays per element: an arithmetic expression, a comparison, and the same comparison over byte
/// ranges read in place. Each should allocate nothing.
/// </summary>
[MemoryDiagnoser]
public class ExpressionBenchmarks
{
    private readonly FieldRuntime runtime = new();
    private KsExpression arithmetic = null!;
    private KsExpression comparison = null!;
    private KsExpression bytes = null!;

    /// <summary>Compiles the expressions once.</summary>
    [GlobalSetup]
    public void Compile()
    {
        this.arithmetic = KsExpression.Compile("(len * 3 + 7) / 2 % 1000 - (len << 2) + (len & 0xff)", this.runtime).Expression!;
        this.comparison = KsExpression.Compile("len > 10 and len % 7 != 3 or not (len == 5)", this.runtime).Expression!;
        this.bytes = KsExpression.Compile("magic == [0x50, 0x4b, 0x03, 0x04] and magic[3] < 5", this.runtime).Expression!;
    }

    /// <summary>An arithmetic expression over an integer field.</summary>
    [Benchmark]
    public long Arithmetic() => this.arithmetic.Evaluate(this.runtime).Result.TryGetInt64(out var n) ? n : 0;

    /// <summary>A comparison over an integer field.</summary>
    [Benchmark]
    public bool Comparison() => this.comparison.Evaluate(this.runtime).Result.AsBoolean();

    /// <summary>A byte range compared with a literal and indexed, in place.</summary>
    [Benchmark]
    public bool ByteRangeComparison() => this.bytes.Evaluate(this.runtime).Result.AsBoolean();

    private sealed class FieldRuntime : IExpressionScope, IExpressionRuntime
    {
        private readonly KsValue magic = KsValue.FromByteRange(new Ksyrt.Input.MemoryInput(new byte[] { 0x50, 0x4b, 0x03, 0x04 }), new Ksyrt.Streams.ByteRange(0, 4));

        public bool TryResolveName(string name, out KsNameBinding binding)
        {
            binding = name switch
            {
                "len" => new KsNameBinding(KsType.Unsigned(4), 0),
                "magic" => new KsNameBinding(KsType.Bytes, 1),
                _ => default,
            };
            return binding.Type is not null;
        }

        public IExpressionEnum? FindEnum(IReadOnlyList<string> path) => null;

        public IExpressionUserType? FindType(IReadOnlyList<string> path) => null;

        public KsEvaluation ReadName(int slot) => KsEvaluation.Done(slot == 0 ? KsValue.FromInt64(1234) : this.magic);
    }
}

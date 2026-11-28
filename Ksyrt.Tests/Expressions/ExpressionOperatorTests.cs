using Ksyrt.Expressions;
using Ksyrt.Input;
using Ksyrt.Streams;
using Ksyrt.Tests.Support;

namespace Ksyrt.Tests.Expressions;

/// <summary>
/// Every operator, evaluated with Kaitai's semantics: floor division and a never-negative modulo,
/// exact integers over the whole of <c>s8</c> and <c>u8</c> with wrapping past them, signed and
/// unsigned compared by value, shifts, bitwise operators, string and byte-array ordering,
/// concatenation, logic that evaluates only what it needs.
/// </summary>
public class ExpressionOperatorTests
{
    private static readonly TestExpressionScope Empty = new();

    private static string Of(string text) => Empty.Value(text).ToString();

    [Theory]
    [InlineData("1 + 2", "3")]
    [InlineData("7 - 10", "-3")]
    [InlineData("6 * 7", "42")]
    [InlineData("7 / 2", "3")]
    [InlineData("-7 / 2", "-4")]
    [InlineData("7 / -2", "-4")]
    [InlineData("-7 / -2", "3")]
    [InlineData("-6 / 2", "-3")]
    [InlineData("9837 / 13", "756")]
    [InlineData("-9837 / 13", "-757")]
    [InlineData("7 % 3", "1")]
    [InlineData("-5 % 3", "1")]
    [InlineData("-9837 % 13", "4")]
    [InlineData("9837 % 13", "9")]
    [InlineData("-6 % 3", "0")]
    [InlineData("2 + 3 * 4 - 1", "13")]
    public void IntegerArithmetic(string text, string expected) => Assert.Equal(expected, Of(text));

    [Theory]
    // Exact over -2^63..2^64-1, whatever the operands' representations.
    [InlineData("9223372036854775807 + 1", "9223372036854775808")]
    [InlineData("18446744073709551615 - 1", "18446744073709551614")]
    [InlineData("0 - 9223372036854775807 - 1", "-9223372036854775808")]
    [InlineData("-9223372036854775808 / -1", "9223372036854775808")]
    [InlineData("18446744073709551615 / 5", "3689348814741910323")]
    [InlineData("18446744073709551615 % 10", "5")]
    [InlineData("4294967296 * 4294967295", "18446744069414584320")]
    [InlineData("-(18446744073709551615 - 9223372036854775807)", "-9223372036854775808")]
    // Past the range, the low 64 bits read as signed.
    [InlineData("18446744073709551615 + 1", "0")]
    [InlineData("18446744073709551615 + 2", "1")]
    [InlineData("-9223372036854775808 - 1", "9223372036854775807")]
    [InlineData("4294967296 * 4294967296", "0")]
    [InlineData("18446744073709551615 * 18446744073709551615", "1")]
    [InlineData("-18446744073709551615", "1")]
    public void IntegerOverflow_IsExactInRange_AndWrapsOutsideIt(string text, string expected) => Assert.Equal(expected, Of(text));

    [Theory]
    [InlineData("1 << 4", "16")]
    [InlineData("1 << 63", "9223372036854775808")]
    [InlineData("1 << 64", "0")]
    [InlineData("3 << 63", "-9223372036854775808")]
    [InlineData("-1 << 4", "-16")]
    [InlineData("0x80000000 >> 1", "1073741824")]
    [InlineData("0xa0000000 >> 8", "10485760")]
    [InlineData("-16 >> 2", "-4")]
    [InlineData("-1 >> 70", "-1")]
    [InlineData("18446744073709551615 >> 60", "15")]
    [InlineData("0xf0 & 0x3c", "48")]
    [InlineData("0xf0 | 0x0f", "255")]
    [InlineData("0xff ^ 0x0f", "240")]
    [InlineData("-1 & 0xff", "255")]
    [InlineData("-1 | 1", "-1")]
    [InlineData("-1 ^ 1", "-2")]
    [InlineData("18446744073709551615 & 0xff", "255")]
    [InlineData("18446744073709551615 & -1", "18446744073709551615")]
    [InlineData("~0", "-1")]
    [InlineData("~5", "-6")]
    [InlineData("~-1", "0")]
    [InlineData("~18446744073709551615", "0")]
    public void ShiftsAndBitwise(string text, string expected) => Assert.Equal(expected, Of(text));

    [Theory]
    [InlineData("1.5 + 2", "3.5")]
    [InlineData("7 / 2.0", "3.5")]
    [InlineData("2 * 1.25", "2.5")]
    [InlineData("-2.5", "-2.5")]
    [InlineData("5.5 % 2", "1.5")]
    [InlineData("-5.5 % 2", "0.5")]
    [InlineData("1.0 / 0", "Infinity")]
    public void FloatArithmetic(string text, string expected) => Assert.Equal(expected, Of(text));

    [Theory]
    [InlineData("1 < 2", true)]
    [InlineData("2 <= 2", true)]
    [InlineData("3 > 2", true)]
    [InlineData("2 >= 3", false)]
    [InlineData("2 == 2", true)]
    [InlineData("2 != 2", false)]
    [InlineData("-1 < 18446744073709551615", true)]
    [InlineData("18446744073709551615 > 9223372036854775807", true)]
    [InlineData("9223372036854775808 == 9223372036854775807 + 1", true)]
    [InlineData("-9223372036854775808 < 9223372036854775808", true)]
    [InlineData("1 == 1.0", true)]
    [InlineData("1 < 1.5", true)]
    [InlineData("2.5 >= 2", true)]
    [InlineData("true == true", true)]
    [InlineData("true != false", true)]
    [InlineData("\"abc\" == 'abc'", true)]
    [InlineData("\"abc\" < \"abd\"", true)]
    [InlineData("\"ab\" < \"abc\"", true)]
    [InlineData("\"b\" > \"abc\"", true)]
    [InlineData("\"\" < \"a\"", true)]
    [InlineData("\"\\u00e9\" > \"z\"", true)]
    [InlineData("[1, 2] == [1, 2]", true)]
    [InlineData("[1, 2] != [1, 3]", true)]
    [InlineData("[1, 2] < [1, 2, 0]", true)]
    [InlineData("[0x90, 67] > [0x41, 0x43, 0x4b]", true)]
    [InlineData("[] < [0]", true)]
    [InlineData("[255] > [1]", true)]
    public void Comparisons(string text, bool expected) => Assert.Equal(expected, Empty.Value(text).AsBoolean());

    [Fact]
    public void StringsOrderByCodePoint_NotByUtf16Unit()
    {
        // U+1F600 is after U+FFFD as a code point, though its first UTF-16 unit (0xD83D) is before it.
        var scope = new TestExpressionScope().WithString("smile", "\U0001F600").WithString("replacement", "\uFFFD");
        Assert.True(scope.Value("smile > replacement").AsBoolean());
    }

    [Fact]
    public void ByteRanges_CompareInPlace_AgainstArraysAndEachOther()
    {
        var input = new MemoryInput(new byte[] { 0x41, 0x43, 0x4b, 0x50, 0x41, 0x43, 0x4b });
        var scope = new TestExpressionScope()
            .With("first", KsType.Bytes, KsValue.FromByteRange(input, new ByteRange(0, 3)))
            .With("second", KsType.Bytes, KsValue.FromByteRange(input, new ByteRange(4, 3)))
            .With("p", KsType.Bytes, KsValue.FromByteRange(input, new ByteRange(3, 1)));

        Assert.True(scope.Value("first == second").AsBoolean());
        Assert.True(scope.Value("first == [65, 67, 75]").AsBoolean());
        Assert.True(scope.Value("first < [65, 67, 75, 50]").AsBoolean());
        Assert.True(scope.Value("p > first").AsBoolean());
        Assert.Equal(0x4b, scope.Value("second[2]").Bits);
    }

    [Theory]
    [InlineData("\"@\" + \"ACK\"", "\"@ACK\"")]
    [InlineData("\"_\" + 'a' + \"_\"", "\"_a_\"")]
    [InlineData("\"\" + \"\"", "\"\"")]
    [InlineData("[1, 2] + [3]", "[0x01, 0x02, 0x03]")]
    public void Plus_ConcatenatesStringsAndByteArrays(string text, string expected) => Assert.Equal(expected, Of(text));

    [Fact]
    public void Plus_ConcatenatesArrays()
    {
        var joined = Empty.Value("[1, 1000] + [2, 3000]").AsArray();
        Assert.Equal(4, joined.Count().Result.Bits);
        Assert.Equal(1000, joined.ElementAt(1).Result.Bits);
        Assert.Equal(3000, joined.ElementAt(3).Result.Bits);
        Assert.Equal("\"c\"", Empty.Value("([\"a\"] + [\"b\", \"c\"]).last").ToString());
    }

    [Theory]
    [InlineData("true and true", true)]
    [InlineData("true and false", false)]
    [InlineData("false or true", true)]
    [InlineData("false or false", false)]
    [InlineData("not true", false)]
    [InlineData("not false or false", true)]
    [InlineData("not (1 == 2) and 3 > 2", true)]
    public void Logic(string text, bool expected) => Assert.Equal(expected, Empty.Value(text).AsBoolean());

    [Fact]
    public void AndOrAndTheTernary_EvaluateOnlyWhatDecidesTheResult()
    {
        var scope = new TestExpressionScope()
            .WithEvaluation("broken", KsType.Boolean, KsEvaluation.Failed("never read"))
            .WithEvaluation("broken_int", KsType.Integer, KsEvaluation.Failed("never read"));

        Assert.False(scope.Value("false and broken").AsBoolean());
        Assert.True(scope.Value("true or broken").AsBoolean());
        Assert.Equal(1, scope.Value("true ? 1 : broken_int").Bits);
        Assert.Equal(2, scope.Value("false ? broken_int : 2").Bits);
        Assert.False(scope.Reads.ContainsKey("broken"));
        Assert.False(scope.Reads.ContainsKey("broken_int"));

        Assert.Equal(ExpressionStatus.Failed, scope.Evaluate("true and broken").Status);
    }

    [Theory]
    [InlineData("true ? 1 : 2", "1")]
    [InlineData("false ? 1 : 2", "2")]
    [InlineData("false ? 1 : 2.5", "2.5")]
    [InlineData("true ? 1 : 2.5", "1")]
    [InlineData("true ? \"a\" : \"b\"", "\"a\"")]
    [InlineData("1 > 2 ? [1] : [2, 3]", "[0x02, 0x03]")]
    public void Ternary(string text, string expected) => Assert.Equal(expected, Of(text));

    [Fact]
    public void TheTernary_MixingIntegerAndFloat_IsAFloat()
    {
        var value = Empty.Value("true ? 1 : 2.5");
        Assert.Equal(KsValueKind.Float, value.Kind);
        Assert.Equal(1.0, value.AsDouble());
    }

    [Theory]
    [InlineData("-5", "-5")]
    [InlineData("-(-5)", "5")]
    [InlineData("-9223372036854775808", "-9223372036854775808")]
    [InlineData("--9223372036854775808", "9223372036854775808")]
    [InlineData("-0.5", "-0.5")]
    public void Negation(string text, string expected) => Assert.Equal(expected, Of(text));

    [Fact]
    public void Negation_OfAnAttribute_IsAnIntegerOfTheWholeRange()
    {
        // type_int_unary_op.kst: -value_s8 for 0x4150ffff312d4b43.
        var scope = new TestExpressionScope()
            .WithInteger("value_s2", 0x4150, KsType.Signed(2))
            .WithInteger("value_s8", 0x4150ffff312d4b43, KsType.Signed(8));
        Assert.Equal(-0x4150, scope.Value("-value_s2").Bits);
        Assert.Equal(-0x4150ffff312d4b43, scope.Value("-value_s8").Bits);
        Assert.Equal(KsType.Integer, scope.Compile("-value_s2").ResultType);
    }
}

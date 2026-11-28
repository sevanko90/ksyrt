using Ksyrt.Specs;

namespace Ksyrt.Tests.Specs;

public class SpecScalarTests
{
    [Theory]
    [InlineData("16", 16)]
    [InlineData("0x10", 16)]
    [InlineData("0X1f", 31)]
    [InlineData("0o17", 15)]
    [InlineData("0b101", 5)]
    [InlineData("1_000", 1000)]
    [InlineData("0xff_ff", 65535)]
    [InlineData("-1", -1)]
    [InlineData("-0x10", -16)]
    [InlineData("+7", 7)]
    [InlineData("007", 7)]
    public void PlainIntegers_InKaitaisForms(string text, long expected)
    {
        var scalar = SpecScalar.Plain(text);

        Assert.Equal(SpecScalarResolution.Integer, scalar.Resolution);
        Assert.True(scalar.TryGetInteger(out var number));
        Assert.Equal(expected, number);
    }

    [Fact]
    public void Integers_SpanBothS8AndU8()
    {
        Assert.True(SpecScalar.Plain("18446744073709551615").TryGetInteger(out var u8Max));
        Assert.Equal((Int128)ulong.MaxValue, u8Max);
        Assert.True(SpecScalar.Plain("-9223372036854775808").TryGetInteger(out var s8Min));
        Assert.Equal((Int128)long.MinValue, s8Min);
        Assert.True(SpecScalar.Plain("-170141183460469231731687303715884105728").TryGetInteger(out var widest));
        Assert.Equal(Int128.MinValue, widest);
    }

    [Theory]
    [InlineData("170141183460469231731687303715884105728")]
    [InlineData("0x1_0000_0000_0000_0000_0000_0000_0000_0000")]
    public void AnIntegerPastInt128_IsNotRead(string text)
        => Assert.False(SpecScalar.Plain(text).TryGetInteger(out _));

    [Theory]
    [InlineData("0x10")]
    [InlineData("16")]
    [InlineData("true")]
    [InlineData("")]
    public void AQuotedScalar_IsAlwaysAString(string text)
    {
        var scalar = SpecScalar.Quoted(text);

        Assert.Equal(SpecScalarResolution.String, scalar.Resolution);
        Assert.False(scalar.TryGetInteger(out _));
        Assert.False(scalar.TryGetBoolean(out _));
        Assert.False(scalar.IsNull);
    }

    [Theory]
    [InlineData("", SpecScalarResolution.Null)]
    [InlineData("~", SpecScalarResolution.Null)]
    [InlineData("null", SpecScalarResolution.Null)]
    [InlineData("NULL", SpecScalarResolution.Null)]
    [InlineData("true", SpecScalarResolution.Boolean)]
    [InlineData("False", SpecScalarResolution.Boolean)]
    [InlineData("1.5", SpecScalarResolution.Float)]
    [InlineData("0.10", SpecScalarResolution.Float)]
    [InlineData("1e3", SpecScalarResolution.Float)]
    [InlineData(".5", SpecScalarResolution.Float)]
    [InlineData("-.inf", SpecScalarResolution.Float)]
    [InlineData(".nan", SpecScalarResolution.Float)]
    [InlineData("u4", SpecScalarResolution.String)]
    [InlineData("_", SpecScalarResolution.String)]
    [InlineData("_1", SpecScalarResolution.String)]
    [InlineData("0x", SpecScalarResolution.String)]
    [InlineData("0xg", SpecScalarResolution.String)]
    [InlineData("-", SpecScalarResolution.String)]
    [InlineData("1.2.3", SpecScalarResolution.String)]
    [InlineData("yes", SpecScalarResolution.String)]
    [InlineData("len * 2", SpecScalarResolution.String)]
    public void PlainScalars_ResolveByTheCoreSchema(string text, SpecScalarResolution expected)
        => Assert.Equal(expected, SpecScalar.Plain(text).Resolution);

    [Theory]
    [InlineData("true", true)]
    [InlineData("True", true)]
    [InlineData("TRUE", true)]
    [InlineData("false", false)]
    [InlineData("FALSE", false)]
    public void Booleans_ReadInAllThreeSpellings(string text, bool expected)
    {
        Assert.True(SpecScalar.Plain(text).TryGetBoolean(out var flag));
        Assert.Equal(expected, flag);
    }

    [Theory]
    [InlineData("A point", SpecScalarStyle.Plain)]
    [InlineData("123", SpecScalarStyle.DoubleQuoted)]
    [InlineData("true", SpecScalarStyle.DoubleQuoted)]
    [InlineData("", SpecScalarStyle.DoubleQuoted)]
    [InlineData("two\nlines", SpecScalarStyle.Literal)]
    public void ForText_PicksAStyleThatStaysAString(string text, SpecScalarStyle expected)
    {
        var scalar = SpecScalar.ForText(text);

        Assert.Equal(expected, scalar.Style);
        Assert.Equal(SpecScalarResolution.String, scalar.Resolution);
        Assert.Equal(text, scalar.Text);
    }

    [Fact]
    public void SameContent_ComparesTextAndResolution_NotStyle()
    {
        Assert.True(new SpecScalar("abc", SpecScalarStyle.SingleQuoted).SameContent(SpecScalar.Plain("abc")));
        Assert.False(SpecScalar.Quoted("16").SameContent(SpecScalar.Plain("16")));
        Assert.True(SpecScalar.Plain("~").SameContent(SpecScalar.Plain(string.Empty)));
        Assert.False(SpecScalar.Plain("0x10").SameContent(SpecScalar.Plain("16")));
    }

    [Fact]
    public void CodeBuiltScalars_HaveNoPosition()
    {
        Assert.False(SpecScalar.Integer(3).Position.IsKnown);
        Assert.Equal("(built in code)", SpecScalar.Boolean(true).Position.ToString());
    }
}

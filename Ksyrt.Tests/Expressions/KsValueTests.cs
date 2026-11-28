using Ksyrt.Expressions;
using Ksyrt.Input;
using Ksyrt.Streams;

namespace Ksyrt.Tests.Expressions;

/// <summary><see cref="KsValue"/>'s representation and <see cref="KsType"/>'s names.</summary>
public class KsValueTests
{
    [Fact]
    public void Integers_HaveOneRepresentationEach()
    {
        Assert.Equal(KsValue.FromInt64(5), KsValue.FromUInt64(5));
        Assert.Equal(KsValue.FromInt64(long.MaxValue), KsValue.FromInt128(long.MaxValue));
        Assert.Equal(KsValue.FromUInt64(ulong.MaxValue), KsValue.FromInt128(ulong.MaxValue));
        Assert.NotEqual(KsValue.FromInt64(-1), KsValue.FromUInt64(ulong.MaxValue));
    }

    [Fact]
    public void Integers_CoverS8AndU8()
    {
        var top = KsValue.FromUInt64(ulong.MaxValue);
        Assert.False(top.TryGetInt64(out _));
        Assert.True(top.TryGetUInt64(out var unsigned));
        Assert.Equal(ulong.MaxValue, unsigned);
        Assert.Equal((Int128)ulong.MaxValue, top.AsInt128());

        var bottom = KsValue.FromInt64(long.MinValue);
        Assert.False(bottom.TryGetUInt64(out _));
        Assert.Equal((Int128)long.MinValue, bottom.AsInt128());
    }

    [Fact]
    public void BeyondTheRange_FromInt128Wraps()
    {
        Assert.Equal(KsValue.FromInt64(0), KsValue.FromInt128((Int128)ulong.MaxValue + 1));
        Assert.Equal(KsValue.FromInt64(long.MaxValue), KsValue.FromInt128((Int128)long.MinValue - 1));
    }

    [Fact]
    public void ByteArrays_AreEqualByContent_WhereverTheyAre()
    {
        var input = new MemoryInput(new byte[] { 9, 1, 2, 3 });
        var ranged = KsValue.FromByteRange(input, new ByteRange(1, 3));
        Assert.Equal(KsValue.FromBytes([1, 2, 3]), ranged);
        Assert.Equal(KsValue.FromBytes([0, 1, 2, 3, 4], 1, 3), ranged);
        Assert.Equal([1, 2, 3], ranged.ToByteArray());
        Assert.True(ranged.TryGetByteRange(out var source, out var range));
        Assert.Same(input, source);
        Assert.Equal(new ByteRange(1, 3), range);
        Assert.False(KsValue.FromBytes([1]).TryGetByteRange(out _, out _));
    }

    [Fact]
    public void AccessorsOfTheWrongKind_Throw()
    {
        Assert.Throws<InvalidOperationException>(() => KsValue.FromInt64(1).AsString());
        Assert.Throws<InvalidOperationException>(() => KsValue.FromString("a").AsDouble());
        Assert.Throws<InvalidOperationException>(() => default(KsValue).AsBoolean());
    }

    [Theory]
    [InlineData("u1", "u1")]
    [InlineData("u2le", "u2")]
    [InlineData("s8be", "s8")]
    [InlineData("b1", "bool")]
    [InlineData("b12", "b12")]
    [InlineData("b64le", "b64")]
    [InlineData("f4", "f4")]
    [InlineData("f8be", "f8")]
    [InlineData("str", "str")]
    [InlineData("strz", "str")]
    [InlineData("bytes", "bytes")]
    [InlineData("bool", "bool")]
    public void BuiltInTypes_AreFoundByName(string name, string type) => Assert.Equal(type, KsType.FindBuiltIn(name)?.ToString());

    [Theory]
    [InlineData("u3")]
    [InlineData("s16")]
    [InlineData("b0")]
    [InlineData("b65")]
    [InlineData("f2")]
    [InlineData("foo")]
    [InlineData("u")]
    [InlineData("u01")]
    public void OtherNames_AreNotBuiltIn(string name) => Assert.Null(KsType.FindBuiltIn(name));

    [Fact]
    public void Types_CompareByValue()
    {
        Assert.Equal(KsType.Unsigned(4), KsType.FindBuiltIn("u4be"));
        Assert.Equal(KsType.ArrayOf(KsType.Signed(2)), KsType.ArrayOf(KsType.Signed(2)));
        Assert.NotEqual(KsType.Unsigned(4), KsType.Signed(4));
        Assert.NotEqual(KsType.Integer, KsType.Unsigned(8));
    }
}

using Ksyrt.Expressions;
using Ksyrt.Input;
using Ksyrt.Streams;
using Ksyrt.Tests.Support;

namespace Ksyrt.Tests.Expressions;

/// <summary>
/// Every built-in method the user guide lists, on integers, floats, booleans, enums, strings,
/// byte arrays, arrays and streams; casts, sizes, enum literals, user-type members and f-strings.
/// </summary>
public class ExpressionMethodTests
{
    private static readonly TestExpressionScope Empty = new();

    private static string Of(string text, TestExpressionScope? scope = null) => (scope ?? Empty).Value(text).ToString();

    [Theory]
    [InlineData("42.to_s", "\"42\"")]
    [InlineData("(-13).to_s", "\"-13\"")]
    [InlineData("18446744073709551615.to_s", "\"18446744073709551615\"")]
    [InlineData("(42 + -13).to_s", "\"29\"")]
    [InlineData("1.234.to_i", "1")]
    [InlineData("1.9.to_i", "1")]
    [InlineData("-2.7.to_i", "-2")]
    [InlineData("(-2.7).to_i", "-2")]
    [InlineData("(6.28 + 2.72).to_i", "9")]
    [InlineData("true.to_i", "1")]
    [InlineData("false.to_i", "0")]
    [InlineData("(1 == 1).to_i", "1")]
    public void Integer_Float_AndBoolean_Methods(string text, string expected) => Assert.Equal(expected, Of(text));

    [Theory]
    [InlineData("'foo|b'.length", "5")]
    [InlineData("''.length", "0")]
    [InlineData("\"\\u00a3\".length", "1")]
    [InlineData("'foo|b'.reverse", "\"b|oof\"")]
    [InlineData("'0123456789'.substring(0, 7)", "\"0123456\"")]
    [InlineData("'0123456789'.substring(4, 10)", "\"456789\"")]
    [InlineData("'foo|b'.substring(3, 3)", "\"\"")]
    [InlineData("'9173'.to_i", "9173")]
    [InlineData("'-072'.to_i(10)", "-72")]
    [InlineData("'+5'.to_i", "5")]
    [InlineData("'1010110'.to_i(2)", "86")]
    [InlineData("'721'.to_i(8)", "465")]
    [InlineData("'47cf'.to_i(16)", "18383")]
    [InlineData("'47CF'.to_i(16)", "18383")]
    [InlineData("'9173abc'.to_i(16)", "152517308")]
    [InlineData("'zz'.to_i(36)", "1295")]
    [InlineData("'18446744073709551615'.to_i", "18446744073709551615")]
    [InlineData("'-9223372036854775808'.to_i", "-9223372036854775808")]
    public void String_Methods(string text, string expected) => Assert.Equal(expected, Of(text));

    [Fact]
    public void StringMethods_CountCodePoints()
    {
        var scope = new TestExpressionScope().WithString("s", "a\U0001F600b");
        Assert.Equal(3, scope.Value("s.length").Bits);
        Assert.Equal("b\U0001F600a", scope.Value("s.reverse").AsString());
        Assert.Equal("\U0001F600", scope.Value("s.substring(1, 2)").AsString());
        Assert.Equal("\U0001F600b", scope.Value("s.substring(1, 3)").AsString());
    }

    [Theory]
    [InlineData("[0x41, 0xff, 0x4b].size", "3")]
    [InlineData("[0x41, 0xff, 0x4b].length", "3")]
    [InlineData("[0x41, 0xff, 0x4b].first", "65")]
    [InlineData("[0x41, 0xff, 0x4b][1]", "255")]
    [InlineData("[0x41, 0xff, 0x4b].last", "75")]
    [InlineData("[0x41, 0xff, 0x4b].min", "65")]
    [InlineData("[0x41, 0xff, 0x4b].max", "255")]
    [InlineData("[0x41, 0xff, 0x4b].max.to_s", "\"255\"")]
    [InlineData("[0x62, 0x61, 0x7a].to_s(\"ASCII\")", "\"baz\"")]
    [InlineData("[0xb4].to_s(\"IBM437\")", "\"\u2524\"")]
    [InlineData("[0xe3, 0x81, 0x93].to_s('UTF-8')", "\"\u3053\"")]
    [InlineData("[].size", "0")]
    public void ByteArray_Methods(string text, string expected) => Assert.Equal(expected, Of(text));

    [Fact]
    public void ByteArrayMethods_ReadARangeInPlace()
    {
        var input = new SplitInput(new byte[] { 0x01, 0x42, 0xff, 0x66, 0x6f, 0x6f }, 2, 4);
        var scope = new TestExpressionScope()
            .With("one", KsType.Bytes, KsValue.FromByteRange(input, new ByteRange(0, 3)))
            .With("text", KsType.Bytes, KsValue.FromByteRange(input, new ByteRange(3, 3)));

        Assert.Equal("3", Of("one.size", scope));
        Assert.Equal("1", Of("one.first", scope));
        Assert.Equal("66", Of("one[1]", scope));
        Assert.Equal("255", Of("one.last", scope));
        Assert.Equal("1", Of("one.min", scope));
        Assert.Equal("255", Of("one.max", scope));
        Assert.Equal("\"foo\"", Of("text.to_s('ASCII')", scope));
        Assert.Equal("[0x01, 0x42, 0xff, 0x66, 0x6f, 0x6f]", Of("one + text", scope));
    }

    [Theory]
    [InlineData("[10, 25, 50, 100, 200, 500, 1000].size", "7")]
    [InlineData("[10, 25, 50, 100, 200, 500, 1000].first", "10")]
    [InlineData("[10, 25, 50, 100, 200, 500, 1000][1]", "25")]
    [InlineData("[10, 25, 50, 100, 200, 500, 1000].last", "1000")]
    [InlineData("[10, 25, 50, 100, 200, 500, 1000].min", "10")]
    [InlineData("[10, 25, 50, 100, 200, 500, 1000].max", "1000")]
    [InlineData("[10.0, 25.0, 50.0, 100.0, 3.14159].min", "3.14159")]
    [InlineData("[10.0, 25.0, 50.0, 100.0, 3.14159].max", "100")]
    [InlineData("[10.0, 25.0, 50.0, 100.0, 3.14159][1]", "25")]
    [InlineData("[1, 2.5].first", "1")]
    [InlineData("[\"un\", \"deux\", \"trois\", \"quatre\"].min", "\"deux\"")]
    [InlineData("[\"un\", \"deux\", \"trois\", \"quatre\"].max", "\"un\"")]
    [InlineData("[\"un\", \"deux\", \"trois\", \"quatre\"].last", "\"quatre\"")]
    [InlineData("[-1, 300].min", "-1")]
    [InlineData("[[1], [2, 3]].last.size", "2")]
    public void Array_Methods(string text, string expected) => Assert.Equal(expected, Of(text));

    [Fact]
    public void ArrayElements_OfMixedIntegersAndFloats_AreFloats()
    {
        Assert.Equal(KsValueKind.Float, Empty.Value("[1, 2.5].first").Kind);
        Assert.Equal(KsType.ArrayOf(KsType.Float), Empty.Compile("[1, 2.5]").ResultType);
    }

    [Fact]
    public void Stream_Methods()
    {
        var stream = new KsStream(new MemoryInput(new byte[10]));
        Assert.Equal(ReadStatus.Done, stream.ReadU2Le(out _));
        var scope = new TestExpressionScope().With("_io", KsType.Stream, KsValue.FromStream(new KsStreamValue(stream)));

        Assert.Equal("2", Of("_io.pos", scope));
        Assert.Equal("10", Of("_io.size", scope));
        Assert.Equal("false", Of("_io.eof", scope));
        Assert.Equal("true", Of("_io.pos < _io.size", scope));
    }

    [Fact]
    public void StreamMethods_OverAnInputStillArriving_AreIncomplete()
    {
        var growing = new GrowingInput(new byte[4], 2);
        var scope = new TestExpressionScope().With("_io", KsType.Stream, KsValue.FromStream(new KsStreamValue(new KsStream(growing))));
        Assert.Equal(ExpressionStatus.Incomplete, scope.Evaluate("_io.size").Status);
        Assert.Equal("0", Of("_io.pos", scope));
    }

    [Fact]
    public void Enums_LiteralsCompare_AndToI()
    {
        var animal = new TestEnum("animal", ("cat", 1), ("dog", 2), ("big", -1));
        var scope = new TestExpressionScope().WithEnum(animal).With("pet", KsType.EnumOf(animal), animal.ValueOf("dog"));

        Assert.True(scope.Value("pet == animal::dog").AsBoolean());
        Assert.True(scope.Value("pet != animal::cat").AsBoolean());
        Assert.Equal("2", Of("pet.to_i", scope));
        Assert.Equal("-1", Of("animal::big.to_i", scope));
        Assert.Equal("1", Of("some::path::animal::cat.to_i", scope));
        Assert.Equal(KsType.EnumOf(animal), scope.Compile("animal::cat").ResultType);
        Assert.True(scope.Compile("animal::cat").IsConstant);
    }

    [Fact]
    public void UserTypes_MembersCastsAndSizes()
    {
        var strval = new TestUserType("strval").WithMember("value", KsType.String);
        var intval = new TestUserType("intval", staticBitSize: 32).WithMember("value", KsType.Unsigned(4));
        var opcode = new TestUserType("opcode").WithMember("body", KsType.Any);
        var scope = new TestExpressionScope()
            .WithType(strval).WithType(intval).WithType(opcode)
            .With("op1", KsType.UserTypeOf(opcode), opcode.NewObject(strval.NewObject(KsValue.FromString("foobar"))))
            .With("op2", KsType.UserTypeOf(opcode), opcode.NewObject(intval.NewObject(KsValue.FromInt64(0x42))));

        Assert.Equal("\"foobar\"", Of("op1.body.as<strval>.value", scope));
        Assert.Equal("66", Of("op2.body.as<opcode::intval>.value", scope));
        Assert.Equal(KsType.Unsigned(4), scope.Compile("op2.body.as<intval>.value").ResultType);
        Assert.Equal("4", Of("sizeof<intval>", scope));
        Assert.Equal("32", Of("bitsizeof<intval>", scope));

        var failed = scope.Evaluate("op1.body.as<intval>.value");
        Assert.Equal(ExpressionStatus.Failed, failed.Status);
        Assert.Contains("'strval'", failed.Failure!.Message, StringComparison.Ordinal);
        Assert.Equal((0, 19), (failed.Failure.Offset, failed.Failure.Length));
    }

    [Theory]
    [InlineData("sizeof<u1>", "1")]
    [InlineData("sizeof<u2le>", "2")]
    [InlineData("sizeof<s4be>", "4")]
    [InlineData("sizeof<u8>", "8")]
    [InlineData("sizeof<f4>", "4")]
    [InlineData("sizeof<f8>", "8")]
    [InlineData("sizeof<b1>", "1")]
    [InlineData("sizeof<b12>", "2")]
    [InlineData("bitsizeof<b12>", "12")]
    [InlineData("bitsizeof<b1>", "1")]
    [InlineData("bitsizeof<u4>", "32")]
    public void SizeOf_BuiltInTypes(string text, string expected) => Assert.Equal(expected, Of(text));

    [Fact]
    public void Sizeof_OfAnAttribute_ReadsItsSize()
    {
        var scope = new TestExpressionScope().WithBytes("buf", 1, 2, 3, 4, 5);
        Assert.Equal("5", Of("buf._sizeof", scope));
    }

    [Theory]
    [InlineData("300.as<u1>", "44")]
    [InlineData("(-1).as<u2>", "65535")]
    [InlineData("255.as<s1>", "-1")]
    [InlineData("0x1fff.as<b12>", "4095")]
    [InlineData("(-1).as<u8>", "18446744073709551615")]
    [InlineData("18446744073709551615.as<s8>", "-1")]
    [InlineData("5.as<f8>", "5")]
    [InlineData("[1, 2].as<bytes>", "[0x01, 0x02]")]
    public void Casts_BetweenBuiltInTypes(string text, string expected) => Assert.Equal(expected, Of(text));

    [Fact]
    public void ArrayOfIntegers_AsBytes_IsCheckedElementByElement()
    {
        var scope = new TestExpressionScope().WithInteger("one", 255, KsType.Unsigned(1)).WithInteger("two", 1, KsType.Unsigned(1)).WithInteger("big", 256);
        Assert.Equal("[0xff, 0x01]", Of("[one, two].as<bytes>", scope));
        Assert.Equal("2", Of("[one, two].as<bytes>.size", scope));
        var failed = scope.Evaluate("[one, big].as<bytes>");
        Assert.Equal(ExpressionStatus.Failed, failed.Status);
        Assert.Contains("256", failed.Failure!.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("f\"\"", "")]
    [InlineData("f\"abc\"", "abc")]
    [InlineData("f\"abc\\n\\tt\"", "abc\n\tt")]
    [InlineData("f\"abc={123}\"", "abc=123")]
    [InlineData("f\"abc={'foo'}\"", "abc=foo")]
    [InlineData("f\"{1 == 1}/{-5}/{18446744073709551615}\"", "true/-5/18446744073709551615")]
    public void InterpolatedStrings(string text, string expected) => Assert.Equal(expected, Empty.Value(text).AsString());
}

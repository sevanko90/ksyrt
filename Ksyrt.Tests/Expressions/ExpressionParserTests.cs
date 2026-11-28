using Ksyrt.Expressions;

namespace Ksyrt.Tests.Expressions;

/// <summary>
/// The lexer and parser: every literal form, names, postfix forms, precedence and associativity,
/// node positions, and parse errors as results at their offsets.
/// </summary>
public class ExpressionParserTests
{
    /// <summary>The tree as a fully parenthesised string, so precedence reads off a test.</summary>
    private static string Shape(string text)
    {
        var parsed = ExpressionParser.Parse(text);
        Assert.True(parsed.Succeeded, string.Join("; ", parsed.Diagnostics));
        return Show(parsed.Syntax!);
    }

    private static string Show(ExpressionSyntax syntax) => syntax switch
    {
        IntegerLiteralSyntax i => i.Number.ToString(),
        FloatLiteralSyntax f => f.Number.ToString("R", System.Globalization.CultureInfo.InvariantCulture) + "f",
        StringLiteralSyntax s => $"\"{s.Text}\"",
        BooleanLiteralSyntax b => b.IsTrue ? "true" : "false",
        ArrayLiteralSyntax a => $"[{string.Join(", ", a.Elements.Select(Show))}]",
        EnumLiteralSyntax e => $"{string.Join("::", e.EnumPath)}::{e.MemberName}",
        InterpolatedStringSyntax f => $"f({string.Join(", ", f.Parts.Select(Show))})",
        NameSyntax n => n.Name,
        MemberSyntax m => $"{Show(m.Target)}.{m.MemberName}",
        CallSyntax c => $"{Show(c.Target)}.{c.MethodName}({string.Join(", ", c.Arguments.Select(Show))})",
        SubscriptSyntax s => $"{Show(s.Target)}[{Show(s.Index)}]",
        CastSyntax c => $"{Show(c.Target)}.as<{c.TargetType}>",
        SizeOfSyntax s => $"{(s.InBits ? "bitsizeof" : "sizeof")}<{s.Measured}>",
        UnarySyntax u => $"({u.Operator} {Show(u.Operand)})",
        BinarySyntax b => $"({Show(b.Left)} {b.Operator} {Show(b.Right)})",
        ConditionalSyntax c => $"({Show(c.Condition)} ? {Show(c.WhenTrue)} : {Show(c.WhenFalse)})",
        _ => "?",
    };

    private static ExpressionDiagnostic Error(string text)
    {
        var parsed = ExpressionParser.Parse(text);
        Assert.False(parsed.Succeeded);
        return Assert.Single(parsed.Diagnostics);
    }

    [Theory]
    [InlineData("0", "0")]
    [InlineData("1234", "1234")]
    [InlineData("1_000_000", "1000000")]
    [InlineData("0x1f", "31")]
    [InlineData("0XFF", "255")]
    [InlineData("0x12_34", "4660")]
    [InlineData("0o17", "15")]
    [InlineData("0b1010", "10")]
    [InlineData("0b1111_0000", "240")]
    [InlineData("18446744073709551615", "18446744073709551615")]
    [InlineData("0xffffffffffffffff", "18446744073709551615")]
    public void IntegerLiterals_InEveryRadix(string text, string expected) => Assert.Equal(expected, Shape(text));

    [Theory]
    [InlineData("1.5", "1.5f")]
    [InlineData("123.456e-55", "1.23456E-53f")]
    [InlineData("1e3", "1000f")]
    [InlineData("2.5E+2", "250f")]
    [InlineData("0.25", "0.25f")]
    public void FloatLiterals_WithFractionsAndExponents(string text, string expected) => Assert.Equal(expected, Shape(text));

    [Fact]
    public void ADotNotFollowedByADigit_IsMemberAccess() => Assert.Equal("5.to_s", Shape("5.to_s"));

    [Theory]
    [InlineData("'raw \\n'", "raw \\n")]
    [InlineData("\"a\\nb\"", "a\nb")]
    [InlineData("\"\\a\\b\\t\\n\\v\\f\\r\\e\"", "\a\b\t\n\v\f\r\u001b")]
    [InlineData("\"\\\" \\' \\\\\"", "\" ' \\")]
    [InlineData("\"\\0\"", "\0")]
    [InlineData("\"\\101\\102\"", "AB")]
    [InlineData("\"1\\02\"", "1\u0002")]
    [InlineData("\"\\1234\"", "S4")]
    [InlineData("\"\\u00a3\"", "\u00a3")]
    [InlineData("\"\\u12bF\"", "\u12bf")]
    [InlineData("\"$foo ${foo} #{foo} @foo\"", "$foo ${foo} #{foo} @foo")]
    [InlineData("''", "")]
    public void StringLiterals_SingleQuotedAreRaw_DoubleQuotedHaveEscapes(string text, string expected)
    {
        var literal = Assert.IsType<StringLiteralSyntax>(ExpressionParser.Parse(text).Syntax);
        Assert.Equal(expected, literal.Text);
    }

    [Theory]
    [InlineData("true", "true")]
    [InlineData("false", "false")]
    [InlineData("[1, 2, 0x03]", "[1, 2, 3]")]
    [InlineData("[]", "[]")]
    [InlineData("[\"a\", 'b']", "[\"a\", \"b\"]")]
    [InlineData("[1, [2]]", "[1, [2]]")]
    public void BooleanAndArrayLiterals(string text, string expected) => Assert.Equal(expected, Shape(text));

    [Fact]
    public void EnumLiterals_WithTypePaths()
    {
        var simple = Assert.IsType<EnumLiteralSyntax>(ExpressionParser.Parse("animal::cat").Syntax);
        Assert.Equal(["animal"], simple.EnumPath);
        Assert.Equal("cat", simple.MemberName);

        var deep = Assert.IsType<EnumLiteralSyntax>(ExpressionParser.Parse("outer :: inner::animal::dog").Syntax);
        Assert.Equal(["outer", "inner", "animal"], deep.EnumPath);
        Assert.Equal("dog", deep.MemberName);
        Assert.Equal((0, 27), (deep.Offset, deep.Length));
    }

    [Theory]
    [InlineData("_io")]
    [InlineData("_root")]
    [InlineData("_parent")]
    [InlineData("_index")]
    [InlineData("_")]
    [InlineData("_sizeof")]
    [InlineData("_on")]
    [InlineData("_is_le")]
    [InlineData("_raw_foo")]
    [InlineData("a1_b2")]
    public void SpecialNames_AreNames(string text) => Assert.Equal(text, Assert.IsType<NameSyntax>(ExpressionParser.Parse(text).Syntax).Name);

    [Theory]
    [InlineData("a.b.c", "a.b.c")]
    [InlineData("buf.to_s('UTF-8')", "buf.to_s(\"UTF-8\")")]
    [InlineData("s.substring(1, 3)", "s.substring(1, 3)")]
    [InlineData("x.f()", "x.f()")]
    [InlineData("a[i]", "a[i]")]
    [InlineData("a[i + 1][0].b", "a[(i Add 1)][0].b")]
    [InlineData("_parent._io.size", "_parent._io.size")]
    [InlineData("_io.pos", "_io.pos")]
    [InlineData("x.as<u4>", "x.as<u4>")]
    [InlineData("x.as<outer::inner>.y", "x.as<outer::inner>.y")]
    [InlineData("x.as<u1[]>", "x.as<u1[]>")]
    [InlineData("[one, two].as<bytes>", "[one, two].as<bytes>")]
    [InlineData("sizeof<u4>", "sizeof<u4>")]
    [InlineData("bitsizeof<b3>", "bitsizeof<b3>")]
    [InlineData("sizeof<a::b>", "sizeof<a::b>")]
    [InlineData("(a + b).to_s", "(a Add b).to_s")]
    public void MemberAccess_Calls_Indexing_Casts_AndSizes(string text, string expected) => Assert.Equal(expected, Shape(text));

    [Theory]
    [InlineData("1 + 2 * 3", "(1 Add (2 Multiply 3))")]
    [InlineData("1 * 2 + 3", "((1 Multiply 2) Add 3)")]
    [InlineData("10 - 3 - 2", "((10 Subtract 3) Subtract 2)")]
    [InlineData("8 / 4 / 2", "((8 Divide 4) Divide 2)")]
    [InlineData("-9837 / 13", "((Negate 9837) Divide 13)")]
    [InlineData("- - 1", "(Negate (Negate 1))")]
    [InlineData("~x & 1", "((Complement x) BitAnd 1)")]
    [InlineData("1 << 2 + 3", "(1 ShiftLeft (2 Add 3))")]
    [InlineData("a & b ^ c | d", "(((a BitAnd b) BitXor c) BitOr d)")]
    [InlineData("a | b ^ c & d", "(a BitOr (b BitXor (c BitAnd d)))")]
    [InlineData("a & 1 == 1", "((a BitAnd 1) Equal 1)")]
    [InlineData("a << 1 < b", "((a ShiftLeft 1) Less b)")]
    [InlineData("a == 1 and b != 2", "((a Equal 1) And (b NotEqual 2))")]
    [InlineData("a or b and c", "(a Or (b And c))")]
    [InlineData("not a == b", "(Not (a Equal b))")]
    [InlineData("not a and b", "((Not a) And b)")]
    [InlineData("not not a", "(Not (Not a))")]
    [InlineData("a ? b : c ? d : e", "(a ? b : (c ? d : e))")]
    [InlineData("a or b ? 1 + 2 : 3", "((a Or b) ? (1 Add 2) : 3)")]
    [InlineData("a >= b", "(a GreaterOrEqual b)")]
    [InlineData("a <= b", "(a LessOrEqual b)")]
    [InlineData("a > b", "(a Greater b)")]
    [InlineData("a % b * c", "((a Modulo b) Multiply c)")]
    [InlineData("-a.b", "(Negate a.b)")]
    [InlineData("(1 + 2) * 3", "((1 Add 2) Multiply 3)")]
    public void Precedence_AndAssociativity_FollowKaitaisGrammar(string text, string expected) => Assert.Equal(expected, Shape(text));

    [Fact]
    public void InterpolatedStrings_SplitIntoTextAndExpressions()
    {
        Assert.Equal("f()", Shape("f\"\""));
        Assert.Equal("f(\"abc\")", Shape("f\"abc\""));
        Assert.Equal("f(\"abc\n\tt\")", Shape("f\"abc\\n\\tt\""));
        Assert.Equal("f(\"abc=\", 123)", Shape("f\"abc={123}\""));
        Assert.Equal("f(\"abc=\", \"foo\")", Shape("f\"abc={'foo'}\""));
        Assert.Equal("f(\"a\", (x Add 1), \"b\", y.c)", Shape("f\"a{x + 1}b{y.c}\""));
    }

    [Fact]
    public void EveryNode_RecordsItsPlaceInTheText()
    {
        var syntax = ExpressionParser.Parse("  foo.bar(1, x) + [2][0]").Syntax!;
        var sum = Assert.IsType<BinarySyntax>(syntax);
        Assert.Equal((2, 22, 16), (sum.Offset, sum.Length, sum.OperatorOffset));
        var call = Assert.IsType<CallSyntax>(sum.Left);
        Assert.Equal((2, 13, 6), (call.Offset, call.Length, call.MethodOffset));
        Assert.Equal((13, 1), (call.Arguments[1].Offset, call.Arguments[1].Length));
        var subscript = Assert.IsType<SubscriptSyntax>(sum.Right);
        Assert.Equal((18, 6), (subscript.Offset, subscript.Length));
    }

    [Theory]
    // The suite's formats_err expectations: the offset Kaitai reports, 0-based.
    [InlineData("1 *", 2, "after '*'")]
    [InlineData("42/", 2, "after '/'")]
    [InlineData("(1 + 5", 0, "not closed")]
    [InlineData("^AHEM", 0, "'^'")]
    [InlineData("foo == 1 && bar == 2", 9, "did you mean 'and'")]
    [InlineData("a || b", 2, "did you mean 'or'")]
    [InlineData("!a", 0, "did you mean 'not'")]
    [InlineData("a = b", 2, "did you mean '=='")]
    [InlineData("\"hello ", 0, "not closed")]
    [InlineData("'hello", 0, "not closed")]
    [InlineData("a < b < c", 6, "do not chain")]
    [InlineData("a ? b", 2, "':'")]
    [InlineData("a[1", 1, "'[' is not closed")]
    [InlineData("[1, 2", 0, "'[' is not closed")]
    [InlineData("x.f(1, )", 5, "after ','")]
    [InlineData("f(1)", 1, "end of the expression")]
    [InlineData("x.", 1, "after '.'")]
    [InlineData("x.as<", 4, "type")]
    [InlineData("x.as<u4", 4, "'>'")]
    [InlineData("1 2", 2, "end of the expression")]
    [InlineData("", 0, "empty")]
    [InlineData("   ", 0, "empty")]
    [InlineData("a::", 1, "after '::'")]
    [InlineData("f\"{x\"", 2, "not closed")]
    public void ParseErrors_AreResults_AtTheirOffsets(string text, int offset, string message)
    {
        var error = Error(text);
        Assert.Equal(ExpressionProblem.Syntax, error.Problem);
        Assert.Equal(offset, error.Offset);
        Assert.Contains(message, error.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("18446744073709551616", 0)]
    [InlineData("0x1_0000_0000_0000_0000", 0)]
    [InlineData("12abc", 0)]
    [InlineData("1 + 0x", 4)]
    [InlineData("0b12", 0)]
    [InlineData("1_", 0)]
    [InlineData("\"\\q\"", 1)]
    [InlineData("\"\\u12\"", 1)]
    [InlineData("\"\\x41\"", 1)]
    public void MalformedLiterals_AreErrors(string text, int offset)
    {
        var error = Error(text);
        Assert.Equal((ExpressionProblem.InvalidLiteral, offset), (error.Problem, error.Offset));
    }

    [Theory]
    [InlineData("BAD", 0)]
    [InlineData("AHEM", 0)]
    [InlineData("a.Foo", 2)]
    public void UpperCaseNames_AreInvalid(string text, int offset)
    {
        var error = Error(text);
        Assert.Equal((ExpressionProblem.InvalidName, offset), (error.Problem, error.Offset));
    }

    [Theory]
    [InlineData("u4le", new[] { "u4le" }, null)]
    [InlineData("outer::inner", new[] { "outer", "inner" }, null)]
    [InlineData("my_str(2 + 3, true)", new[] { "my_str" }, 2)]
    [InlineData("xor(0xff)", new[] { "xor" }, 1)]
    [InlineData("zlib", new[] { "zlib" }, null)]
    [InlineData("f()", new[] { "f" }, 0)]
    [InlineData("nested.deeply.custom_fx(7)", new[] { "nested", "deeply", "custom_fx" }, 1)]
    [InlineData("true", new[] { "true" }, null)]
    public void References_ParseAPathAndArguments(string text, string[] path, int? argumentCount)
    {
        var reference = ExpressionParser.ParseReference(text);
        Assert.True(reference.Succeeded, string.Join("; ", reference.Diagnostics));
        Assert.Equal(path, reference.Path);
        Assert.Equal(argumentCount, reference.Arguments?.Count);
    }

    [Theory]
    // params_call_malformed.ksy and expr_broken_switch_params_call.ksy.
    [InlineData("my_str(2 + 3, )", 12, "after ','")]
    [InlineData("really(", 6, "not closed")]
    [InlineData("a b", 2, "end of the reference")]
    [InlineData("1", 0, "name")]
    public void MalformedReferences_AreErrors(string text, int offset, string message)
    {
        var reference = ExpressionParser.ParseReference(text);
        var error = Assert.Single(reference.Diagnostics);
        Assert.Equal(offset, error.Offset);
        Assert.Contains(message, error.Message, StringComparison.Ordinal);
    }
}

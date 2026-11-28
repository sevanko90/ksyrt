using Ksyrt.Expressions;
using Ksyrt.Tests.Support;

namespace Ksyrt.Tests.Expressions;

/// <summary>
/// The type checker: the type each expression gets, and its errors - each a diagnostic at the
/// offending part's offset, never an exception. Many are the suite's <c>formats_err</c> cases,
/// with the names they refer to supplied by a test scope (resolving them from the spec is step 4).
/// </summary>
public class ExpressionCheckerTests
{
    private static readonly TestEnum Animal = new("animal", ("cat", 1), ("dog", 2));
    private static readonly TestEnum Colour = new("colour", ("red", 1));
    private static readonly TestUserType Dummy = new TestUserType("dummy").WithMember("a", KsType.Unsigned(1));
    private static readonly TestUserType Other = new("other");

    private static TestExpressionScope Scope() => new TestExpressionScope()
        .WithEnum(Animal)
        .WithEnum(Colour)
        .WithType(Dummy)
        .WithType(Other)
        .WithInteger("foo", 1, KsType.Unsigned(1))
        .WithInteger("bits", 1, KsType.BitField(3))
        .WithString("code", "x")
        .WithBytes("buf", 1, 2, 3)
        .With("pet", KsType.EnumOf(Animal), Animal.ValueOf("cat"))
        .With("hue", KsType.EnumOf(Colour), Colour.ValueOf("red"))
        .With("obj", KsType.UserTypeOf(Dummy), Dummy.NewObject(KsValue.FromInt64(1)))
        .With("other_obj", KsType.UserTypeOf(Other), Other.NewObject())
        .With("anything", KsType.Any, Dummy.NewObject(KsValue.FromInt64(1)))
        .WithExpression("calc", "1.5");

    private static ExpressionDiagnostic Problem(string text)
    {
        var problems = Scope().Problems(text);
        return Assert.Single(problems);
    }

    [Theory]
    [InlineData("1", "integer")]
    [InlineData("foo", "u1")]
    [InlineData("bits", "b3")]
    [InlineData("foo + 1", "integer")]
    [InlineData("1.5", "float")]
    [InlineData("foo * 1.5", "float")]
    [InlineData("true", "bool")]
    [InlineData("foo == 1", "bool")]
    [InlineData("'a'", "str")]
    [InlineData("code + 'a'", "str")]
    [InlineData("[1, 2]", "bytes")]
    [InlineData("[1, 256]", "integer[]")]
    [InlineData("[foo, foo]", "u1[]")]
    [InlineData("[foo, 1]", "integer[]")]
    [InlineData("['a']", "str[]")]
    [InlineData("buf[0]", "u1")]
    [InlineData("buf.first", "u1")]
    [InlineData("pet", "enum animal")]
    [InlineData("animal::dog", "enum animal")]
    [InlineData("obj", "dummy")]
    [InlineData("obj.a", "u1")]
    [InlineData("true ? obj : other_obj", "any")]
    [InlineData("true ? foo : 2", "integer")]
    [InlineData("true ? foo : foo", "u1")]
    [InlineData("anything.as<dummy>", "dummy")]
    [InlineData("foo.as<u2>", "u2")]
    [InlineData("calc", "float")]
    [InlineData("buf._sizeof", "integer")]
    [InlineData("f\"{foo}\"", "str")]
    public void EveryExpression_GetsItsType(string text, string type) => Assert.Equal(type, Scope().Compile(text).ResultType.ToString());

    [Theory]
    [InlineData("not 5", ExpressionProblem.TypeMismatch, 0)] // expr_bad_not.ksy
    [InlineData("foo > animal::cat", ExpressionProblem.TypeMismatch, 4)] // expr_compare_enum.ksy
    [InlineData("pet > animal::cat", ExpressionProblem.TypeMismatch, 4)] // expr_compare_enum.ksy
    [InlineData("pet == 2", ExpressionProblem.TypeMismatch, 4)] // expr_compare_enum2.ksy
    [InlineData("animal::hat", ExpressionProblem.UnknownEnumMember, 0)] // expr_enum_member_unknown.ksy
    [InlineData("foo == unknown_enum::cat", ExpressionProblem.UnknownEnum, 7)] // expr_enum_unknown.ksy
    [InlineData("[1, 2, 3].frobnicate", ExpressionProblem.UnknownMember, 10)] // expr_unknown_method1.ksy
    [InlineData("[1, 2, 3].frobnicate(2, true)", ExpressionProblem.UnknownMember, 10)] // expr_unknown_method2.ksy
    [InlineData("buf.to_s()", ExpressionProblem.WrongArguments, 0)] // expr_bytes_to_s_arg0.ksy
    [InlineData("buf.to_s(\"foo\", \"bar\")", ExpressionProblem.WrongArguments, 0)] // expr_bytes_to_s_arg2.ksy
    [InlineData("buf.to_s(123)", ExpressionProblem.WrongArguments, 0)] // expr_bytes_to_s_type.ksy
    [InlineData("buf.to_s(foo == 0 ? \"SJIS\" : \"UTF-16LE\")", ExpressionProblem.UnknownEncoding, 9)] // expr_bytes_to_s_dynamic_encoding.ksy
    [InlineData("buf.to_s('no-such-encoding')", ExpressionProblem.UnknownEncoding, 9)]
    [InlineData("obj.as<bar>", ExpressionProblem.UnknownType, 7)] // expr_cast_type_unknown.ksy
    [InlineData("buf._io", ExpressionProblem.UnknownMember, 4)] // io_on_bytes.ksy
    [InlineData("foo == \"foo\"", ExpressionProblem.TypeMismatch, 4)] // attr_invalid_switch_eq.ksy
    [InlineData("unknown_name", ExpressionProblem.UnknownName, 0)] // expr_field_unknown_*.ksy
    [InlineData("1 + unknown_name", ExpressionProblem.UnknownName, 4)]
    [InlineData("obj.nope", ExpressionProblem.UnknownMember, 4)]
    [InlineData("anything.a", ExpressionProblem.UnknownMember, 9)]
    [InlineData("code == 1", ExpressionProblem.TypeMismatch, 5)]
    [InlineData("code + 1", ExpressionProblem.TypeMismatch, 5)]
    [InlineData("code - 'a'", ExpressionProblem.TypeMismatch, 5)]
    [InlineData("buf + 'a'", ExpressionProblem.TypeMismatch, 4)]
    [InlineData("1.5 << 2", ExpressionProblem.TypeMismatch, 4)]
    [InlineData("1.5 & 1", ExpressionProblem.TypeMismatch, 4)]
    [InlineData("true and 1", ExpressionProblem.TypeMismatch, 5)]
    [InlineData("true < false", ExpressionProblem.TypeMismatch, 5)]
    [InlineData("pet == hue", ExpressionProblem.TypeMismatch, 4)]
    [InlineData("obj == obj", ExpressionProblem.TypeMismatch, 4)]
    [InlineData("-code", ExpressionProblem.TypeMismatch, 0)]
    [InlineData("~1.5", ExpressionProblem.TypeMismatch, 0)]
    [InlineData("1 ? 2 : 3", ExpressionProblem.TypeMismatch, 0)]
    [InlineData("true ? 1 : 'a'", ExpressionProblem.TypeMismatch, 0)]
    [InlineData("true ? pet : hue", ExpressionProblem.TypeMismatch, 0)]
    [InlineData("[1, 'a']", ExpressionProblem.TypeMismatch, 4)]
    [InlineData("foo[0]", ExpressionProblem.TypeMismatch, 0)]
    [InlineData("buf['a']", ExpressionProblem.TypeMismatch, 4)]
    [InlineData("code.substring(1)", ExpressionProblem.WrongArguments, 0)]
    [InlineData("code.substring('a', 2)", ExpressionProblem.WrongArguments, 0)]
    [InlineData("code.to_i('a')", ExpressionProblem.WrongArguments, 0)]
    [InlineData("code.length(1)", ExpressionProblem.WrongArguments, 0)]
    [InlineData("foo.to_i", ExpressionProblem.UnknownMember, 4)]
    [InlineData("1.5.to_s", ExpressionProblem.UnknownMember, 4)]
    [InlineData("obj.a(1)", ExpressionProblem.UnknownMember, 4)]
    [InlineData("[obj].min", ExpressionProblem.TypeMismatch, 6)]
    [InlineData("code.as<u4>", ExpressionProblem.TypeMismatch, 0)]
    [InlineData("1.5.as<u4>", ExpressionProblem.TypeMismatch, 0)]
    [InlineData("sizeof<str>", ExpressionProblem.NoStaticSize, 7)]
    [InlineData("sizeof<dummy>", ExpressionProblem.NoStaticSize, 7)] // expr_sizeof_value_dynamic*.ksy
    [InlineData("sizeof<nowhere>", ExpressionProblem.UnknownType, 7)]
    [InlineData("sizeof<u1[]>", ExpressionProblem.NoStaticSize, 7)]
    [InlineData("calc._sizeof", ExpressionProblem.NoStaticSize, 0)]
    [InlineData("f\"{1.5}\"", ExpressionProblem.TypeMismatch, 3)]
    public void TypeErrors_AreDiagnostics_AtTheOffendingPart(string text, ExpressionProblem problem, int offset)
    {
        var diagnostic = Problem(text);
        Assert.Equal((problem, offset), (diagnostic.Problem, diagnostic.Offset));
        Assert.False(string.IsNullOrWhiteSpace(diagnostic.Message));
    }

    [Fact]
    public void IndependentErrors_AreAllReported()
    {
        var problems = Scope().Problems("nope1 + nope2.x + (code == 1)");
        Assert.Equal([0, 8, 24], problems.Select(problem => problem.Offset));
    }

    [Fact]
    public void Messages_NameWhatIsWrong()
    {
        Assert.Contains("frobnicate", Problem("[1, 2, 3].frobnicate").Message, StringComparison.Ordinal);
        Assert.Contains("(encoding: a string literal)", Problem("buf.to_s()").Message, StringComparison.Ordinal);
        Assert.Contains("'hat'", Problem("animal::hat").Message, StringComparison.Ordinal);
        Assert.Contains("enums", Problem("pet > animal::cat").Message, StringComparison.Ordinal);
        Assert.Contains("'not'", Problem("not 5").Message, StringComparison.Ordinal);
    }

    [Fact]
    public void AParseError_IsReturnedByCompile()
    {
        var compiled = KsExpression.Compile("1 *", Scope());
        Assert.False(compiled.Succeeded);
        Assert.Equal(ExpressionProblem.Syntax, Assert.Single(compiled.Diagnostics).Problem);
    }
}

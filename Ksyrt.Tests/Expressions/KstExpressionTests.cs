using Ksyrt.Expressions;
using Ksyrt.Input;
using Ksyrt.Specs;
using Ksyrt.Streams;
using Ksyrt.Tests.Support;

namespace Ksyrt.Tests.Expressions;

/// <summary>
/// Expected values from Kaitai's test suite (kaitai_struct_tests, MIT): each case is an assert
/// of a <c>spec/ks/*.kst</c> file, named in the case, ported by hand as an actual and an expected
/// expression. The actual side's names are the value instances of the matching vendored
/// <c>formats/*.ksy</c>, compiled from that file's own text; where an instance reads a parsed
/// field, the field's value is the one the same <c>.kst</c> asserts, bound in a test scope. The
/// parts that need a parsed object graph wait for step 4's conformance runner.
/// </summary>
public class KstExpressionTests
{
    /// <summary>A scope holding every value instance of a vendored spec's top-level type, by its <c>value</c> text.</summary>
    private static TestExpressionScope InstancesOf(string ksy)
    {
        var spec = KsySpec.Load(ConformanceSpecs.Formats.Read(ksy + ".ksy"));
        var scope = new TestExpressionScope();
        foreach (var instance in spec.Root.Instances)
        {
            if (instance.Map.FindScalar("value") is { } value && instance.Map.Find("enum") is null)
            {
                scope.WithExpression(instance.Id!, value.Text);
            }
        }

        return scope;
    }

    /// <summary>The assert <c>actual == expected</c>, both evaluated in <paramref name="scope"/>.</summary>
    private static void Holds(TestExpressionScope scope, string actual, string expected)
    {
        var got = scope.Evaluate(actual);
        var wanted = scope.Evaluate(expected);
        Assert.True(got.IsDone, $"{actual}: {got}");
        Assert.True(wanted.IsDone, $"{expected}: {wanted}");
        Assert.True(got.Result.Equals(wanted.Result), $"{actual} is {got.Result}; expected {expected}, {wanted.Result}.");
    }

    /// <summary>Asserts that depend only on literals: (the .kst and .ksy name, actual, expected).</summary>
    public static TheoryData<string, string, string> LiteralOnly => new()
    {
        { "expr_0", "must_be_f7", "0xf7" },
        { "expr_0", "must_be_abc123", "\"abc123\"" },
        { "expr_int_div", "div_pos_const", "756" },
        { "expr_int_div", "div_neg_const", "-757" },
        { "expr_mod", "mod_pos_const", "9" },
        { "expr_mod", "mod_neg_const", "4" },
        { "expr_str_ops", "two", "\"0123456789\"" },
        { "expr_str_ops", "two_len", "10" },
        { "expr_str_ops", "two_rev", "\"9876543210\"" },
        { "expr_str_ops", "two_substr_0_to_7", "\"0123456\"" },
        { "expr_str_ops", "two_substr_4_to_10", "\"456789\"" },
        { "expr_str_ops", "two_substr_0_to_10", "\"0123456789\"" },
        { "expr_str_ops", "to_i_attr", "9173" },
        { "expr_str_ops", "to_i_r10", "-72" },
        { "expr_str_ops", "to_i_r2", "0b1010110" },
        { "expr_str_ops", "to_i_r8", "0o721" },
        { "expr_str_ops", "to_i_r16", "0x47cf" },
        { "expr_bytes_ops", "two_size", "3" },
        { "expr_bytes_ops", "two_first", "0x41" },
        { "expr_bytes_ops", "two_mid", "0xff" },
        { "expr_bytes_ops", "two_mid.to_s", "\"255\"" },
        { "expr_bytes_ops", "two_last", "0x4b" },
        { "expr_bytes_ops", "two_min", "0x41" },
        { "expr_bytes_ops", "two_max", "0xff" },
        { "expr_bytes_ops", "two_max.to_s", "\"255\"" },
        { "expr_calc_array_ops", "int_array_size", "7" },
        { "expr_calc_array_ops", "int_array_first", "10" },
        { "expr_calc_array_ops", "int_array_mid", "25" },
        { "expr_calc_array_ops", "int_array_last", "1000" },
        { "expr_calc_array_ops", "int_array_min", "10" },
        { "expr_calc_array_ops", "int_array_max", "1000" },
        { "expr_calc_array_ops", "double_array_size", "5" },
        { "expr_calc_array_ops", "double_array_first", "10.0" },
        { "expr_calc_array_ops", "double_array_mid", "25.0" },
        { "expr_calc_array_ops", "double_array_last", "3.14159" },
        { "expr_calc_array_ops", "double_array_min", "3.14159" },
        { "expr_calc_array_ops", "double_array_max", "100.0" },
        { "expr_calc_array_ops", "str_array_size", "4" },
        { "expr_calc_array_ops", "str_array_first", "\"un\"" },
        { "expr_calc_array_ops", "str_array_mid", "\"deux\"" },
        { "expr_calc_array_ops", "str_array_last", "\"quatre\"" },
        { "expr_calc_array_ops", "str_array_min", "\"deux\"" },
        { "expr_calc_array_ops", "str_array_max", "\"un\"" },
        { "str_literals2", "dollar1", "\"$foo\"" },
        { "str_literals2", "dollar2", "\"${foo}\"" },
        { "str_literals2", "hash", "\"#{foo}\"" },
        { "str_literals2", "at_sign", "\"@foo\"" },
        { "float_to_i", "float1_i", "1" },
        { "float_to_i", "float2_i", "1" },
        { "float_to_i", "float3_i", "1" },
        { "float_to_i", "float4_i", "-2" },
        { "float_to_i", "calc_if_i", "13" },
        { "expr_ops_parens", "i_sum_to_str", "\"29\"" },
        { "expr_ops_parens", "f_sum_to_int", "9" },
        { "expr_ops_parens", "str_concat_len", "10" },
        { "expr_ops_parens", "str_concat_rev", "\"9876543210\"" },
        { "expr_ops_parens", "str_concat_substr_2_to_7", "\"23456\"" },
        { "expr_ops_parens", "str_concat_to_i", "123456789" },
        { "expr_ops_parens", "bool_eq", "0" },
        { "expr_ops_parens", "bool_and", "0" },
        { "expr_ops_parens", "bool_or", "1" },
        { "js_signed_right_shift", "should_be_40000000", "0x40000000" },
        { "js_signed_right_shift", "should_be_a00000", "0xa00000" },
        { "expr_to_i_trailing", "to_i_r16", "0x9173abc" },
        { "yaml_ints", "test_u4_dec", "0xffffffff" },
        { "yaml_ints", "test_u4_hex", "0xffffffff" },
        { "yaml_ints", "test_u8_dec", "0xffffffffffffffff" },
        { "yaml_ints", "test_u8_hex", "0xffffffffffffffff" },
        { "expr_fstring_0", "empty", "\"\"" },
        { "expr_fstring_0", "literal", "\"abc\"" },
        { "expr_fstring_0", "literal_with_escapes", "\"abc\\n\\tt\"" },
        { "expr_fstring_0", "head_and_int_literal", "\"abc=123\"" },
        { "expr_fstring_0", "head_and_str_literal", "\"abc=foo\"" },
        { "type_ternary_2nd_falsy", "v_false", "false" },
        { "type_ternary_2nd_falsy", "v_int_zero", "0" },
        { "type_ternary_2nd_falsy", "v_int_neg_zero", "-0" },
        { "type_ternary_2nd_falsy", "v_float_zero", "0.0" },
        { "type_ternary_2nd_falsy", "v_float_neg_zero", "-0.0" },
        { "type_ternary_2nd_falsy", "v_str_w_zero", "\"0\"" },
        { "type_ternary_2nd_falsy", "v_str_w_zero.length", "1" },
        { "type_ternary_2nd_falsy", "v_str_empty", "\"\"" },
        { "type_ternary_2nd_falsy", "v_str_empty.length", "0" },
    };

    [Theory]
    [MemberData(nameof(LiteralOnly))]
    public void LiteralOnlyAsserts_Hold(string kst, string actual, string expected) => Holds(InstancesOf(kst), actual, expected);

    [Theory]
    // expr_to_i_trailing.kst: both expect a ConversionError.
    [InlineData("to_i_r10")]
    [InlineData("to_i_garbage")]
    public void ExprToITrailing_FailsToConvert(string actual)
        => Assert.Equal(ExpressionStatus.Failed, InstancesOf("expr_to_i_trailing").Evaluate(actual).Status);

    [Fact]
    public void ExprIntDiv_AndExprMod_OverParsedFields()
    {
        // expr_int_div.kst and expr_mod.kst: int_u = 1262698832 (u4), int_s = -52947 (s4).
        foreach (var kst in new[] { "expr_int_div", "expr_mod" })
        {
            var scope = InstancesOf(kst).WithInteger("int_u", 1262698832, KsType.Unsigned(4)).WithInteger("int_s", -52947, KsType.Signed(4));
            if (kst == "expr_int_div")
            {
                Holds(scope, "div_pos_seq", "97130679");
                Holds(scope, "div_neg_seq", "-4073");
            }
            else
            {
                Holds(scope, "mod_pos_seq", "5");
                Holds(scope, "mod_neg_seq", "2");
            }
        }
    }

    [Fact]
    public void ExprStrOps_OverAParsedString()
    {
        // expr_str_ops.kst: one = "foo|b".
        var scope = InstancesOf("expr_str_ops").WithString("one", "foo|b");
        Holds(scope, "one_len", "5");
        Holds(scope, "one_rev", "\"b|oof\"");
        Holds(scope, "one_substr_0_to_3", "\"foo\"");
        Holds(scope, "one_substr_2_to_5", "\"o|b\"");
        Holds(scope, "one_substr_3_to_3", "\"\"");
        Holds(scope, "one_substr_0_to_0", "\"\"");
    }

    [Fact]
    public void ExprBytesOps_OverAParsedRange()
    {
        // expr_bytes_ops.kst: one = [0x01, 0x42, 0xff], read in place from an input.
        var input = new MemoryInput(new byte[] { 0x01, 0x42, 0xff });
        var scope = InstancesOf("expr_bytes_ops").With("one", KsType.Bytes, KsValue.FromByteRange(input, new ByteRange(0, 3)));
        Holds(scope, "one_size", "3");
        Holds(scope, "one_first", "0x01");
        Holds(scope, "one_mid", "0x42");
        Holds(scope, "one_last", "0xff");
        Holds(scope, "one_last.to_s", "\"255\"");
        Holds(scope, "one_min", "0x01");
        Holds(scope, "one_max", "0xff");
        Holds(scope, "one_max.to_s", "\"255\"");
    }

    [Fact]
    public void Expr3_StringConcatenationAndOrdering()
    {
        // expr_3.kst: one = 80, two = "ACK".
        var scope = InstancesOf("expr_3").WithInteger("one", 80, KsType.Unsigned(1)).WithString("two", "ACK");
        Holds(scope, "three", "\"@ACK\"");
        Holds(scope, "four", "\"_ACK_\"");
        Holds(scope, "is_str_eq", "true");
        Holds(scope, "is_str_ne", "false");
        Holds(scope, "is_str_lt", "true");
        Holds(scope, "is_str_gt", "false");
        Holds(scope, "is_str_le", "true");
        Holds(scope, "is_str_ge", "false");
        Holds(scope, "is_str_lt2", "true");
        Holds(scope, "test_not", "true");
    }

    [Fact]
    public void Expr1_ArithmeticOnAField_AndStringLength()
    {
        // expr_1.kst: len_of_1 = 10, str1 = "Some ASC".
        var scope = InstancesOf("expr_1").WithInteger("len_of_1", 10, KsType.Unsigned(2)).WithString("str1", "Some ASC");
        Holds(scope, "len_of_1_mod", "8");
        Holds(scope, "str1_len", "8");
    }

    [Fact]
    public void ExprBytesCmp_InPlace()
    {
        // expr_bytes_cmp.kst: one = [0x50], two = [0x41, 0x43, 0x4b].
        var input = new SplitInput(new byte[] { 0x50, 0x41, 0x43, 0x4b }, 2);
        var scope = InstancesOf("expr_bytes_cmp")
            .With("one", KsType.Bytes, KsValue.FromByteRange(input, new ByteRange(0, 1)))
            .With("two", KsType.Bytes, KsValue.FromByteRange(input, new ByteRange(1, 3)));
        Holds(scope, "is_eq", "true");
        Holds(scope, "is_ne", "false");
        Holds(scope, "is_lt", "true");
        Holds(scope, "is_gt", "false");
        Holds(scope, "is_le", "true");
        Holds(scope, "is_ge", "false");
        Holds(scope, "is_lt2", "false");
        Holds(scope, "is_gt2", "true");
    }

    [Fact]
    public void ExprBytesNonLiteral_AnArrayOfFieldsAsBytes()
    {
        // expr_bytes_non_literal.kst: one = 255, two = 1.
        var scope = InstancesOf("expr_bytes_non_literal").WithInteger("one", 255, KsType.Unsigned(1)).WithInteger("two", 1, KsType.Unsigned(1));
        Holds(scope, "calc_bytes.size", "2");
        Holds(scope, "calc_bytes[0]", "255");
        Holds(scope, "calc_bytes[1]", "1");
    }

    [Fact]
    public void Combine_TernariesOverParsedAndCalculatedValues()
    {
        // combine_bool.kst: bool_bit = true.
        var booleans = InstancesOf("combine_bool").With("bool_bit", KsType.Boolean, KsValue.True);
        Holds(booleans, "bool_calc_bit", "false");

        // combine_str.kst: str_term = "foo", str_limit = "bar|", str_eos = "baz@".
        var strings = InstancesOf("combine_str").WithString("str_term", "foo").WithString("str_limit", "bar|").WithString("str_eos", "baz@");
        Holds(strings, "str_calc_bytes", "\"baz\"");
        Holds(strings, "term_or_limit", "\"foo\"");
        Holds(strings, "term_or_eos", "\"baz@\"");
        Holds(strings, "term_or_calc", "\"foo\"");
        Holds(strings, "term_or_calc_bytes", "\"baz\"");
        Holds(strings, "limit_or_eos", "\"bar|\"");
        Holds(strings, "limit_or_calc", "\"bar\"");
        Holds(strings, "limit_or_calc_bytes", "\"bar|\"");
        Holds(strings, "eos_or_calc", "\"bar\"");
        Holds(strings, "eos_or_calc_bytes", "\"baz@\"");
        Holds(strings, "calc_or_calc_bytes", "\"baz\"");

        // combine_bytes.kst: bytes_term = "foo", bytes_limit = "bar|", bytes_eos = "baz@", in one input.
        var input = new MemoryInput("foo|bar|baz@"u8.ToArray());
        var bytes = InstancesOf("combine_bytes")
            .With("bytes_term", KsType.Bytes, KsValue.FromByteRange(input, new ByteRange(0, 3)))
            .With("bytes_limit", KsType.Bytes, KsValue.FromByteRange(input, new ByteRange(4, 4)))
            .With("bytes_eos", KsType.Bytes, KsValue.FromByteRange(input, new ByteRange(8, 4)));
        Holds(bytes, "term_or_limit", "[0x66, 0x6f, 0x6f]");
        Holds(bytes, "term_or_eos", "[0x62, 0x61, 0x7a, 0x40]");
        Holds(bytes, "term_or_calc", "[0x66, 0x6f, 0x6f]");
        Holds(bytes, "limit_or_eos", "[0x62, 0x61, 0x72, 0x7c]");
        Holds(bytes, "limit_or_calc", "[0x52, 0x6e, 0x44]");
        Holds(bytes, "eos_or_calc", "[0x62, 0x61, 0x7a, 0x40]");
    }

    [Fact]
    public void FloatToI_OverParsedFloats()
    {
        // float_to_i.kst: single_value = 0.5 (f4), double_value = 0.25 (f8).
        var scope = InstancesOf("float_to_i")
            .With("single_value", KsType.FloatOf(4), KsValue.FromDouble(0.5))
            .With("double_value", KsType.FloatOf(8), KsValue.FromDouble(0.25))
            .With("single_value_if", KsType.FloatOf(4), KsValue.FromDouble(0.5))
            .With("double_value_if", KsType.FloatOf(8), KsValue.FromDouble(0.25));
        Holds(scope, "single_i", "0");
        Holds(scope, "double_i", "0");
        Holds(scope, "single_if_i", "0");
        Holds(scope, "double_if_i", "0");
    }

    [Fact]
    public void ExprFstring0_OverParsedFields()
    {
        // expr_fstring_0.kst: seq_str = "foo|b", seq_int = 97.
        var scope = InstancesOf("expr_fstring_0").WithString("seq_str", "foo|b").WithInteger("seq_int", 97, KsType.Unsigned(1));
        Holds(scope, "head_and_int", "\"abc=97\"");
        Holds(scope, "head_and_str", "\"abc=foo|b\"");
    }

    [Fact]
    public void ExprStrEncodings_CompareDecodedStrings()
    {
        // expr_str_encodings.kst: each strN equals the literal it is compared with.
        var scope = InstancesOf("expr_str_encodings")
            .WithString("str1", "Some ASCII")
            .WithString("str2", "こんにちは")
            .WithString("str3", "こんにちは")
            .WithString("str4", "░▒▓");
        Holds(scope, "str1_eq", "true");
        Holds(scope, "str2_eq", "true");
        Holds(scope, "str3_eq", "true");
        Holds(scope, "str3_eq_str2", "true");
        Holds(scope, "str4_eq", "true");
        Holds(scope, "str4_gt_str_calc", "true");
        Holds(scope, "str4_gt_str_from_bytes", "true");
    }

    [Fact]
    public void StrLiteralsLatin1_AUnicodeEscape()
    {
        // str_literals_latin1.kst: parsed is the UTF-8 "£".
        Holds(InstancesOf("str_literals_latin1").WithString("parsed", "£"), "parsed_eq_literal", "true");
    }

    [Fact]
    public void TypeIntUnaryOp_NegatesSignedFields()
    {
        // type_int_unary_op.kst: value_s2 = 0x4150, value_s8 = 0x4150ffff312d4b43.
        var scope = InstancesOf("type_int_unary_op")
            .WithInteger("value_s2", 0x4150, KsType.Signed(2))
            .WithInteger("value_s8", 0x4150ffff312d4b43, KsType.Signed(8));
        Holds(scope, "unary_s2", "-0x4150");
        Holds(scope, "unary_s8", "-0x4150ffff312d4b43");
    }

    [Fact]
    public void ExprIfIntEq_ComparesSignedFieldsWithCalculatedIntegers()
    {
        // expr_if_int_eq.kst: seq = seq_if = 0x4141 (s2).
        var scope = InstancesOf("expr_if_int_eq").WithInteger("seq", 0x4141, KsType.Signed(2)).WithInteger("seq_if", 0x4141, KsType.Signed(2));
        foreach (var name in new[] { "seq_eq_lit", "seq_eq_calc", "seq_eq_calc_if", "seq_eq_seq_if", "calc_eq_lit", "calc_eq_calc_if", "calc_eq_seq_if", "calc_if_eq_lit", "calc_if_eq_seq_if", "seq_if_eq_lit" })
        {
            Holds(scope, name, "true");
        }
    }

    [Fact]
    public void EnumToI_AndEnumDeepLiterals()
    {
        // enum_to_i.kst: pet_1 = animal::cat (7), pet_2 = animal::chicken (12).
        var animal = new TestEnum("animal", ("dog", 4), ("cat", 7), ("chicken", 12));
        var scope = InstancesOf("enum_to_i")
            .WithEnum(animal)
            .With("pet_1", KsType.EnumOf(animal), animal.ValueOf("cat"))
            .With("pet_2", KsType.EnumOf(animal), animal.ValueOf("chicken"));
        Holds(scope, "pet_1", "enum_to_i::animal::cat");
        Holds(scope, "pet_1_i", "7");
        Holds(scope, "pet_1_i_to_s", "\"7\"");
        Holds(scope, "pet_1_mod", "0x8007");
        Holds(scope, "one_lt_two", "true");
        Holds(scope, "pet_1_eq_int", "true");
        Holds(scope, "pet_2_eq_int", "false");

        // enum_deep_literals.kst: two enums named animal, told apart by their paths.
        var outer = new TestEnum("animal", ("dog", 4), ("cat", 7), ("chicken", 12));
        var inner = new TestEnum("animal", ("canary", 4), ("turtle", 7), ("hare", 12));
        var deep = InstancesOf("enum_deep_literals")
            .WithEnum(outer, "container1::animal")
            .WithEnum(inner, "container1::container2::animal")
            .With("pet_1", KsType.EnumOf(outer), outer.ValueOf("cat"))
            .With("pet_2", KsType.EnumOf(inner), inner.ValueOf("hare"));
        Holds(deep, "is_pet_1_ok", "true");
        Holds(deep, "is_pet_2_ok", "true");
        Assert.NotEmpty(deep.Problems("pet_1 == container1::container2::animal::hare"));

        // combine_enum.kst: a ternary between a u4 enum and a u2 enum of the same enum.
        var pig = new TestEnum("animal", ("pig", 7), ("horse", 12));
        var combined = InstancesOf("combine_enum")
            .WithEnum(pig)
            .With("enum_u4", KsType.EnumOf(pig), pig.ValueOf("pig"))
            .With("enum_u2", KsType.EnumOf(pig), pig.ValueOf("horse"));
        Holds(combined, "enum_u4_u2", "combine_enum::animal::horse");
    }

    [Fact]
    public void EnumLongRangeU_EnumNumbersCoverU8()
    {
        // enum_long_range_u.kst: members up to 18446744073709551615, read from u8 fields.
        var constants = new WideEnum();
        var scope = new TestExpressionScope()
            .WithEnum(constants)
            .With("f3", KsType.EnumOf(constants), KsValue.FromEnum(constants, KsValue.FromInt64(4294967296)))
            .With("f4", KsType.EnumOf(constants), KsValue.FromEnum(constants, KsValue.FromUInt64(ulong.MaxValue)));
        Assert.Equal(KsType.EnumOf(constants), scope.Compile("f4").ResultType);
        Holds(scope, "f4.to_i", "18446744073709551615");
        Holds(scope, "f3.to_i", "4294967296");
        Holds(scope, "f4", "constants::long_max");
        Holds(scope, "f3", "enum_long_range_u::constants::int_over_max");
        Assert.Empty(scope.Problems("f4 == f3"));
    }

    [Fact]
    public void ExprArray_MethodsOnParsedArrays()
    {
        // expr_array.kst: aint, afloat and astr as the asserts on their first, last, min and max pin them down.
        var scope = InstancesOf("expr_array")
            .With("aint", KsType.ArrayOf(KsType.Unsigned(4)), Array(KsValue.FromInt64(7657765), KsValue.FromInt64(49185), KsValue.FromInt64(1123362332), KsValue.FromInt64(16272640)))
            .With("afloat", KsType.ArrayOf(KsType.FloatOf(8)), Array(KsValue.FromDouble(-2.6839530254859364e-121), KsValue.FromDouble(-8.754689149998834e+288), KsValue.FromDouble(-1.1103359815095273e-175)))
            .With("astr", KsType.ArrayOf(KsType.String), Array(KsValue.FromString("foo"), KsValue.FromString("bar"), KsValue.FromString("baz")));
        Holds(scope, "aint_size", "4");
        Holds(scope, "aint_first", "7657765");
        Holds(scope, "aint_last", "16272640");
        Holds(scope, "aint_min", "49185");
        Holds(scope, "aint_max", "1123362332");
        Holds(scope, "afloat_size", "3");
        Holds(scope, "afloat_first", "-2.6839530254859364e-121");
        Holds(scope, "afloat_last", "-1.1103359815095273e-175");
        Holds(scope, "afloat_min", "-8.754689149998834e+288");
        Holds(scope, "afloat_max", "-1.1103359815095273e-175");
        Holds(scope, "astr_size", "3");
        Holds(scope, "astr_first", "\"foo\"");
        Holds(scope, "astr_last", "\"baz\"");
        Holds(scope, "astr_min", "\"bar\"");
        Holds(scope, "astr_max", "\"foo\"");
    }

    [Fact]
    public void SwitchMultiBoolOps_TheSwitchOnExpression()
    {
        // switch_multi_bool_ops.kst: codes 1, 2, 4 and 8 each select themselves.
        var spec = KsySpec.Load(ConformanceSpecs.Formats.Read("switch_multi_bool_ops.ksy"));
        var switchOn = ((SpecMap)spec.Root.FindType("opcode")!.Seq[1].Find("type")!).FindScalar("switch-on")!.Text;
        foreach (var code in new long[] { 1, 2, 4, 8 })
        {
            Holds(new TestExpressionScope().WithInteger("code", code, KsType.Unsigned(1)), switchOn, code.ToString(System.Globalization.CultureInfo.InvariantCulture));
        }

        Holds(new TestExpressionScope().WithInteger("code", 10, KsType.Unsigned(1)), switchOn, "0");
    }

    [Fact]
    public void TypeTernary_ChoosesBetweenObjects()
    {
        // type_ternary.kst: dif.value is 0x65, from dif_with_hack since is_hack is true.
        var dummy = new TestUserType("dummy").WithMember("value", KsType.Unsigned(1));
        var scope = InstancesOf("type_ternary")
            .WithType(dummy)
            .With("dif_wo_hack", KsType.UserTypeOf(dummy), dummy.NewObject(KsValue.FromInt64(0x66)))
            .With("dif_with_hack", KsType.UserTypeOf(dummy), dummy.NewObject(KsValue.FromInt64(0x65)));
        Holds(scope, "dif.value", "0x65");
        Holds(scope, "dif_value", "0x65");
    }

    [Fact]
    public void ExprSizeofType0_SizeofAStaticType()
    {
        // expr_sizeof_type_0.kst: sizeof<block> is 1 + 4 + 2; the size itself is step 5's static analysis.
        var scope = InstancesOf("expr_sizeof_type_0").WithType(new TestUserType("block", staticBitSize: 56));
        Holds(scope, "sizeof_block", "1 + 4 + 2");
    }

    private static KsValue Array(params KsValue[] elements) => KsValue.FromArray(new KsValueArray(elements));

    /// <summary>enum_long_range_u's <c>constants</c>, whose numbers do not all fit a long.</summary>
    private sealed class WideEnum : IExpressionEnum
    {
        public string Name => "constants";

        public bool TryFindMember(string memberName, out Int128 number)
        {
            number = memberName switch
            {
                "zero" => 0,
                "int_max" => 4294967295,
                "int_over_max" => 4294967296,
                "long_max" => ulong.MaxValue,
                _ => -1,
            };
            return number >= 0;
        }
    }
}

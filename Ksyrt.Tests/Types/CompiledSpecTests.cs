using Ksyrt.Budgets;
using Ksyrt.Specs;
using Ksyrt.Tests.Support;
using Ksyrt.Types;

namespace Ksyrt.Tests.Types;

/// <summary>
/// The expression checker over resolved names, run on the whole suite: every attribute of every
/// vendored spec compiles, so every expression's names, types and members mean something, except
/// where a spec uses what is not supported yet (and then it says so); and the deliberately broken
/// specs of <c>formats_err/</c> whose error is one of names and types are reported.
/// </summary>
public class CompiledSpecTests
{
    /// <summary>
    /// The non-structural <c>formats_err</c> specs that compiling reports an error for. A spec that
    /// starts being reported must be added; one that stops is a regression. The others wait for
    /// checks not made yet - encodings, <c>meta/ks-version</c>, imports, <c>repeat</c> keys alone,
    /// the style checks, a <c>_sizeof</c> of something dynamic.
    /// </summary>
    private static readonly HashSet<string> Reported = new(StringComparer.Ordinal)
    {
        "attr_bad_if.ksy",
        "attr_bad_if2.ksy",
        "attr_bad_pad_right_neg.ksy",
        "attr_bad_pad_right_over_255.ksy",
        "attr_bad_size.ksy",
        "attr_bad_size_str.ksy",
        "attr_bad_terminator_neg.ksy",
        "attr_bad_terminator_over_255.ksy",
        "attr_bad_valid_any_of.ksy",
        "attr_bad_valid_eq_long.ksy",
        "attr_bad_valid_eq_short.ksy",
        "attr_bad_valid_expr.ksy",
        "attr_bad_valid_in_enum_no_enum.ksy",
        "attr_bad_valid_range.ksy",
        "attr_bad_valid_repeat_eq_short.ksy",
        "attr_int_wo_default_endian.ksy",
        "attr_invalid_repeat_expr.ksy",
        "attr_invalid_repeat_until.ksy",
        "attr_invalid_switch_inner.ksy",
        "encoding_str_bad.ksy",
        "encoding_str_missing.ksy",
        "enum_bad_type_seq_bytes.ksy",
        "enum_bad_type_seq_usertype.ksy",
        "enum_unknown_seq.ksy",
        "expr_bad_id_inst_value.ksy",
        "expr_bad_id_size.ksy",
        "expr_bad_not.ksy",
        "expr_broken_inst_value.ksy",
        "expr_broken_kind_str_unclosed.ksy",
        "expr_broken_kind_unbalanced.ksy",
        "expr_broken_kind_wrong_and.ksy",
        "expr_broken_switch_cases.ksy",
        "expr_broken_switch_on.ksy",
        "expr_broken_switch_params_call.ksy",
        "expr_broken_valid_eq_long.ksy",
        "expr_broken_valid_eq_short.ksy",
        "expr_bytes_to_s_arg0.ksy",
        "expr_bytes_to_s_arg2.ksy",
        "expr_bytes_to_s_dynamic_encoding.ksy",
        "expr_bytes_to_s_type.ksy",
        "expr_cast_type_unknown.ksy",
        "expr_compare_enum.ksy",
        "expr_compare_enum2.ksy",
        "expr_enum_member_unknown.ksy",
        "expr_enum_unknown.ksy",
        "expr_field_unknown_if_inst_pos.ksy",
        "expr_field_unknown_if_inst_value.ksy",
        "expr_field_unknown_if_seq.ksy",
        "expr_field_unknown_inst_value_enum.ksy",
        "expr_field_unknown_params_call.ksy",
        "expr_field_unknown_switch_cases.ksy",
        "expr_field_unknown_switch_on.ksy",
        "expr_field_unknown_switch_params_call.ksy",
        "expr_field_unknown_valid_any_of.ksy",
        "expr_field_unknown_valid_eq_long.ksy",
        "expr_field_unknown_valid_eq_short.ksy",
        "expr_field_unknown_valid_expr.ksy",
        "expr_field_unknown_valid_range.ksy",
        "expr_unknown_method1.ksy",
        "expr_unknown_method2.ksy",
        "instance_pos_bad.ksy",
        "instance_value_null.ksy",
        "instance_value_with_size.ksy",
        "instance_value_with_type.ksy",
        "io_on_bytes.ksy",
        "many_type_validator.ksy",
        "nav_parent_multi.ksy",
        "nav_parent_multi_one_unused.ksy",
        "nav_parent_unused.ksy",
        "nav_parent_unused_import.ksy",
        "params_call_bad_type_subtype_import.ksy",
        "params_call_bad_type_top_import.ksy",
        "params_call_malformed.ksy",
        "params_call_too_many_subtype_import.ksy",
        "params_call_too_many_subtype_local.ksy",
        "params_call_too_many_top_import.ksy",
        "params_call_too_many_top_local.ksy",
        "repeat_bad.ksy",
        "repeat_incompatible2.ksy",
        "repeat_wo_expr.ksy",
        "repeat_wo_repeat.ksy",
        "repeat_wo_until.ksy",
        "switch_cases_invalid.ksy",
        "switch_cases_malformed_quoting2.ksy",
        "switch_no_cases.ksy",
        "switch_no_switch_on.ksy",
        "type_invalid.ksy",
        "type_unknown.ksy",
        "type_unknown_many.ksy",
        "type_unknown_switch.ksy",
    };

    [Theory]
    [MemberData(nameof(ConformanceSpecs.FormatNames), MemberType = typeof(ConformanceSpecs))]
    public void EverySpec_Compiles_OrNamesWhatItDoesNotSupport(string name)
    {
        var spec = KsySpec.Load(ConformanceSpecs.Formats.Read(name));
        var errors = CompiledSpec.For(spec).Check();

        // An import, an opaque type, or a type that depends on either, cannot resolve yet; the
        // errors that follow from one are not independent ones.
        var excused = spec.Meta?.Imports.Count > 0 || spec.Meta?.KsOpaqueTypes == true
            || name.StartsWith("for_rel_imports/", StringComparison.Ordinal) || name.StartsWith("ks_path/", StringComparison.Ordinal)
            || name is "enum_to_i_class_border_2.ksy" or "cast_to_imported.ksy" or "cast_to_imported2.ksy" or "str_encodings_escaping_to_s.ksy" or "str_encodings_escaping_enc.ksy"
                or "params_def_array_usertype_imported.ksy" or "params_def_usertype_imported.ksy" or "enum_import_literals.ksy";
        var unexpected = errors
            .Where(found => found.Error.Kind != KsErrorKind.Unsupported && !excused)
            .Select(found => $"{found.Attribute.Owner.Name}.{found.Attribute.Name}: {found.Error.Message}")
            .ToList();

        Assert.True(unexpected.Count == 0, string.Join(Environment.NewLine, unexpected));
    }

    [Theory]
    [MemberData(nameof(ConformanceSpecs.ErrorNames), MemberType = typeof(ConformanceSpecs))]
    public void ABrokenSpec_IsReported_Exactly_WhenItIsListed(string name)
    {
        var spec = KsySpec.Load(ConformanceSpecs.Errors.Read(name));
        if (spec.Diagnostics.Count > 0)
        {
            return;
        }

        var reported = CompiledSpec.For(spec).Check().Count > 0;
        Assert.True(reported == Reported.Contains(name), reported ? $"{name} is now reported: add it to the list." : $"{name} is no longer reported.");
    }

    [Fact]
    public void EveryListedBrokenSpec_Exists() => Assert.All(Reported, name => Assert.Contains(name, ConformanceSpecs.Errors.All));
}

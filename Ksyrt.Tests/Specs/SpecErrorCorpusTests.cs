using Ksyrt.Specs;
using Ksyrt.Tests.Support;

namespace Ksyrt.Tests.Specs;

/// <summary>
/// The suite's deliberately broken specs (<c>formats_err/</c>). Those whose error is in the
/// file's structure give the diagnostic listed here, at the place the compiler's expected error
/// (the comment each file opens with) names. The rest are errors of types, expressions and values
/// - an unknown type, a bad size, a type mismatch - which load clean here and are found by
/// <see cref="Ksyrt.Types.KsSpecChecks.Check"/> (<c>SpecCheckTests</c>, which holds all of the suite's broken specs to the
/// pass list <c>formats_err_passing.txt</c>).
/// </summary>
public class SpecErrorCorpusTests
{
    /// <summary>The files with a structural error, and the diagnostic each gives first.</summary>
    public static TheoryData<string, SpecProblem, int, int> Structural => new()
    {
        { "attr_bad_id.ksy", SpecProblem.InvalidName, 7, 9 },
        { "attr_bad_key.ksy", SpecProblem.UnknownKey, 12, 5 },
        { "enum_member_name_bad.ksy", SpecProblem.InvalidName, 10, 10 },
        { "enum_member_name_dup.ksy", SpecProblem.DuplicateName, 10, 5 },
        { "enum_name_bad.ksy", SpecProblem.InvalidName, 7, 3 },
        { "enum_unquoted_null.ksy", SpecProblem.MissingKey, 8, 5 },
        { "id_clash_params_vs_inst_pos.ksy", SpecProblem.DuplicateName, 14, 3 },
        { "id_clash_params_vs_inst_value.ksy", SpecProblem.DuplicateName, 14, 3 },
        { "id_clash_params_vs_seq.ksy", SpecProblem.DuplicateName, 12, 5 },
        { "id_clash_seq_vs_inst_pos.ksy", SpecProblem.DuplicateName, 14, 3 },
        { "id_clash_seq_vs_inst_value.ksy", SpecProblem.DuplicateName, 14, 3 },
        { "id_dup_params.ksy", SpecProblem.DuplicateName, 11, 5 },
        { "id_dup_seq.ksy", SpecProblem.DuplicateName, 11, 5 },
        { "instance_name_bad.ksy", SpecProblem.InvalidName, 7, 3 },
        { "meta_bad_bit_endian.ksy", SpecProblem.MalformedValue, 6, 15 },
        { "meta_bad_endian_cases.ksy", SpecProblem.MalformedValue, 9, 10 },
        { "meta_bad_endian.ksy", SpecProblem.MalformedValue, 6, 11 },
        { "meta_bad_id.ksy", SpecProblem.InvalidName, 5, 7 },
        { "meta_high_ks_version.ksy", SpecProblem.UnsupportedLanguage, 6, 15 },
        { "meta_bad_id2.ksy", SpecProblem.InvalidName, 5, 7 },
        { "meta_bad_id3.ksy", SpecProblem.InvalidName, 5, 7 },
        { "meta_bad_key.ksy", SpecProblem.UnknownKey, 6, 3 },
        { "meta_low_ks_version.ksy", SpecProblem.MalformedValue, 6, 15 },
        { "meta_bad_ks_version.ksy", SpecProblem.MalformedValue, 6, 15 },
        { "meta_no_id.ksy", SpecProblem.MissingKey, 5, 3 },
        { "meta_not_map.ksy", SpecProblem.WrongNodeKind, 4, 7 },
        { "params_bad_id.ksy", SpecProblem.InvalidName, 7, 9 },
        { "seq_not_array.ksy", SpecProblem.WrongNodeKind, 6, 6 },
        { "switch_cases_array.ksy", SpecProblem.UnsupportedYaml, 11, 9 },
        { "top_empty.ksy", SpecProblem.MissingKey, 1, 1 },
        { "top_num.ksy", SpecProblem.WrongNodeKind, 4, 1 },
        { "top_str.ksy", SpecProblem.WrongNodeKind, 4, 1 },
        { "type_name_bad.ksy", SpecProblem.InvalidName, 7, 3 },
        { "yaml_1.ksy", SpecProblem.YamlSyntax, 6, 8 },
        { "yaml_dup_keys.ksy", SpecProblem.DuplicateKey, 9, 1 },
    };

    [Fact]
    public void TheErrorCorpusIsThere() => Assert.True(ConformanceSpecs.Errors.All.Count > 150, $"Found {ConformanceSpecs.Errors.All.Count} specs.");

    [Theory]
    [MemberData(nameof(Structural))]
    public void AStructuralError_IsTheExpectedDiagnostic(string name, SpecProblem problem, int line, int column)
    {
        var spec = ConformanceSpecs.Errors.Load(name);

        var diagnostic = Assert.Single(spec.Diagnostics);
        Assert.Equal((problem, new SpecPosition(line, column)), (diagnostic.Problem, diagnostic.Position));
    }

    [Theory]
    [MemberData(nameof(ConformanceSpecs.ErrorNames), MemberType = typeof(ConformanceSpecs))]
    public void AnyOtherError_IsNotStructural_AndLoadsClean(string name)
    {
        if (IsStructural(name))
        {
            return;
        }

        var spec = ConformanceSpecs.Errors.Load(name);

        // An import nobody can find is reported now, and is the resolver's to explain (ImportTests).
        var other = spec.Diagnostics.Where(diagnostic => diagnostic.Problem != SpecProblem.ImportNotFound).ToList();
        Assert.True(other.Count == 0, string.Join(Environment.NewLine, other));
    }

    private static bool IsStructural(string name)
    {
        foreach (var row in Structural)
        {
            if ((string)row[0] == name)
            {
                return true;
            }
        }

        return false;
    }
}

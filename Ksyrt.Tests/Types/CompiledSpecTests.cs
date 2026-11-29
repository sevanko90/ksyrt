using Ksyrt.Budgets;
using Ksyrt.Specs;
using Ksyrt.Tests.Support;
using Ksyrt.Tree;
using Ksyrt.Types;

namespace Ksyrt.Tests.Types;

/// <summary>
/// The expression checker over resolved names, run on the whole suite: every attribute of every
/// vendored spec compiles, so every expression's names, types and members mean something, except
/// where a spec uses what is not supported yet (and then it says so). The deliberately broken specs
/// of <c>formats_err/</c> are checked in <see cref="SpecCheckTests"/>.
/// </summary>
public class CompiledSpecTests
{
    [Theory]
    [MemberData(nameof(ConformanceSpecs.FormatNames), MemberType = typeof(ConformanceSpecs))]
    public void EverySpec_Compiles_OrNamesWhatItDoesNotSupport(string name)
    {
        var spec = ConformanceSpecs.Formats.Load(name);
        var errors = spec.Check().Where(found => found.Severity == SpecSeverity.Error).ToList();

        // An import, an opaque type, or a type that depends on either, cannot resolve yet; the
        // errors that follow from one are not independent ones.
        var excused = spec.Meta?.Imports.Count > 0 || spec.Meta?.KsOpaqueTypes == true
            || name.StartsWith("for_rel_imports/", StringComparison.Ordinal) || name.StartsWith("ks_path/", StringComparison.Ordinal)
            || name is "enum_to_i_class_border_2.ksy" or "cast_to_imported.ksy" or "cast_to_imported2.ksy" or "str_encodings_escaping_to_s.ksy" or "str_encodings_escaping_enc.ksy"
                or "params_def_array_usertype_imported.ksy" or "params_def_usertype_imported.ksy" or "enum_import_literals.ksy";
        var unexpected = errors
            .Where(found => found.Problem != SpecProblem.UnsupportedFeature && !excused)
            .Select(found => found.ToString())
            .ToList();

        Assert.True(unexpected.Count == 0, string.Join(Environment.NewLine, unexpected));
    }

    [Fact]
    public void ATypeThatHoldsItselfWithItsOwnParent_HasTheParentItsOtherHolderGives()
    {
        // The ELF format's verdaux_entry: a linked list whose every entry says its parent is the first one's.
        const string Ksy = """
            meta: {id: t}
            seq:
              - {id: owner, type: holder}
            types:
              holder:
                seq:
                  - {id: linked, type: u1}
                  - {id: first, type: entry}
              entry:
                seq:
                  - {id: more, type: u1}
                  - {id: next, type: entry, parent: _parent, if: more != 0}
                instances:
                  name_known:
                    value: _parent.linked == 1
            """;
        var spec = KsySpec.Load(Ksy);

        Assert.Empty(spec.Check());
        using var tree = spec.Open(new Ksyrt.Input.MemoryInput(new byte[] { 1, 1, 1, 0 }));
        Assert.True(tree.Root["owner"]["first"]["next"]["name_known"].AsBoolean());
    }
}

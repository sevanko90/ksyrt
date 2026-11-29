using Ksyrt.Repeats;
using Ksyrt.Tests.Support;
using Ksyrt.Tree;

namespace Ksyrt.Tests.Repeats;

/// <summary>Each repeat's class is worked out from the spec alone, before an input is opened.</summary>
public class RepeatAccessTests
{
    private static RepeatAccess Of(string ksy, string typePath, string name)
        => Assert.Single(OpenedSpec.Load(ksy).AnalyseRepeats(), report => report.TypePath == typePath && report.Name == name).Access;

    [Fact]
    public void ElementsOfAFixedSize_WithACount_AreArithmetic()
    {
        const string Spec = """
            meta: {id: t, endian: le}
            seq:
              - {id: n, type: u1}
              - {id: nums, type: u4, repeat: expr, repeat-expr: n}
              - {id: recs, type: rec, repeat: expr, repeat-expr: n}
            types:
              rec:
                seq:
                  - {id: a, type: u2}
                  - {id: b, type: u1}
            """;

        Assert.Equal(RepeatAccess.Arithmetic, Of(Spec, "t", "nums"));
        Assert.Equal(RepeatAccess.Arithmetic, Of(Spec, "t", "recs"));
    }

    [Fact]
    public void ASwitchWhoseCasesAndDefaultAreOneSize_IsFixed_ButOneWithNoDefaultIsNot()
    {
        const string Spec = """
            meta: {id: t, endian: le}
            seq:
              - {id: kind, type: u1}
              - id: same
                type:
                  switch-on: kind
                  cases:
                    1: u4
                    2: s4
                    _: f4
                repeat: expr
                repeat-expr: 5
              - id: nodefault
                type:
                  switch-on: kind
                  cases:
                    1: u4
                    2: s4
                repeat: expr
                repeat-expr: 5
              - id: differing
                type:
                  switch-on: kind
                  cases:
                    1: u4
                    _: u2
                repeat: expr
                repeat-expr: 5
            """;

        Assert.Equal(RepeatAccess.Arithmetic, Of(Spec, "t", "same"));
        Assert.Equal(RepeatAccess.SizeOnlyWalk, Of(Spec, "t", "nodefault"));
        Assert.Equal(RepeatAccess.SizeOnlyWalk, Of(Spec, "t", "differing"));
    }

    [Fact]
    public void ElementsWhoseEndComesFromSizesAlone_AreASizeOnlyWalk()
    {
        const string Spec = """
            meta: {id: t, endian: le}
            seq:
              - {id: recs, type: rec, repeat: eos}
              - {id: blobs, size: 3, repeat: eos}
              - {id: nested, type: outer, repeat: eos}
            types:
              rec:
                seq:
                  - {id: len, type: u1}
                  - {id: body, size: len}
              outer:
                seq:
                  - {id: n, type: u1}
                  - {id: pair, type: u2, repeat: expr, repeat-expr: 2}
                  - {id: inner, type: rec}
                  - {id: maybe, type: u1, if: n > 0}
            """;

        Assert.Equal(RepeatAccess.SizeOnlyWalk, Of(Spec, "t", "recs"));
        Assert.Equal(RepeatAccess.SizeOnlyWalk, Of(Spec, "t", "blobs"));
        Assert.Equal(RepeatAccess.SizeOnlyWalk, Of(Spec, "t", "nested"));
    }

    [Fact]
    public void ElementsFoundOnlyByParsingThem_AreAFullParseWalk()
    {
        const string Spec = """
            meta: {id: t, endian: le, encoding: ASCII}
            seq:
              - {id: names, type: strz, repeat: eos}
              - {id: until, type: u1, repeat: until, repeat-until: _ == 0}
              - {id: lines, type: line, repeat: eos}
              - {id: groups, type: group, repeat: eos}
              - {id: swallow, type: swallower, repeat: eos}
            types:
              line:
                seq:
                  - {id: text, type: str, terminator: 10}
              group:
                seq:
                  - {id: n, type: u1}
                  - {id: items, type: u1, repeat: until, repeat-until: _ == 0}
              swallower:
                seq:
                  - {id: rest, size-eos: true}
            """;

        Assert.Equal(RepeatAccess.FullParseWalk, Of(Spec, "t", "names"));
        Assert.Equal(RepeatAccess.FullParseWalk, Of(Spec, "t", "until"));
        Assert.Equal(RepeatAccess.FullParseWalk, Of(Spec, "t", "lines"));
        Assert.Equal(RepeatAccess.FullParseWalk, Of(Spec, "t", "groups"));
        Assert.Equal(RepeatAccess.FullParseWalk, Of(Spec, "t", "swallow"));
    }

    [Fact]
    public void TheNodeSaysItToo_AndOnlyAnArrayHasOne()
    {
        using var tree = OpenedSpec.Over("meta: {id: t}\nseq:\n  - {id: a, type: u1}\n  - {id: items, type: u1, repeat: eos}\n", 1, 2);

        Assert.Null(tree.Root["a"].RepeatAccess);
        Assert.Equal(RepeatAccess.SizeOnlyWalk, tree.Root["items"].RepeatAccess);
    }

    [Fact]
    public void NestedTypesAreReportedByTheirPath()
    {
        var reports = OpenedSpec.Load("meta: {id: t}\nseq:\n  - {id: x, type: inner}\ntypes:\n  inner:\n    seq:\n      - {id: ys, type: u1, repeat: expr, repeat-expr: 2}\n").AnalyseRepeats();

        var only = Assert.Single(reports);
        Assert.Equal("t::inner", only.TypePath);
        Assert.Equal("ys", only.Name);
    }
}

using Ksyrt.Specs;

namespace Ksyrt.Tests.Specs;

/// <summary>A malformed spec's problems, each at its line and column, with the rest still loaded.</summary>
public class SpecDiagnosticTests
{
    [Fact]
    public void AnUnknownTopLevelKey_IsADiagnostic_AndTheRestLoads()
    {
        var spec = KsySpec.Load("""
            meta:
              id: typo
            sequence:
              - id: a
            seq:
              - id: b
                type: u1
            """);

        var diagnostic = Assert.Single(spec.Diagnostics);
        Assert.Equal(SpecProblem.UnknownKey, diagnostic.Problem);
        Assert.Equal(new SpecPosition(3, 1), diagnostic.Position);
        Assert.Contains("sequence", diagnostic.Message, StringComparison.Ordinal);
        Assert.Equal("b", Assert.Single(spec.Root.Seq).Id);
        Assert.StartsWith("3:1: ", diagnostic.ToString(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("seq: { a: 1 }", 3, 6)]
    [InlineData("seq: [1]", 3, 7)]
    [InlineData("params: x", 3, 9)]
    [InlineData("instances: [a]", 3, 12)]
    [InlineData("types: x", 3, 8)]
    [InlineData("enums: [a]", 3, 8)]
    [InlineData("meta2: x", 3, 1)]
    [InlineData("doc: [a]", 3, 6)]
    [InlineData("doc-ref: { a: b }", 3, 10)]
    [InlineData("to-string: [a]", 3, 12)]
    [InlineData("instances: { a: 1 }", 3, 17)]
    [InlineData("types: { a: 1 }", 3, 13)]
    [InlineData("enums: { a: 1 }", 3, 13)]
    public void ANodeOfTheWrongKind_IsADiagnosticAtIt(string line, int row, int column)
    {
        var spec = KsySpec.Load($"meta:\n  id: kinds\n{line}\n-after: still read\n");

        var diagnostic = Assert.Single(spec.Diagnostics);
        Assert.Equal(new SpecPosition(row, column), diagnostic.Position);
        Assert.Equal("kinds", spec.Root.Name);
    }

    [Fact]
    public void TheTopLevel_MustBeAMap()
    {
        var spec = KsySpec.Load("- a\n- b\n");

        var diagnostic = Assert.Single(spec.Diagnostics);
        Assert.Equal(SpecProblem.WrongNodeKind, diagnostic.Problem);
        Assert.Equal(new SpecPosition(1, 1), diagnostic.Position);
        Assert.Equal(0, spec.Document.Count);
        Assert.Equal(string.Empty, spec.Root.Name);
    }

    [Theory]
    [InlineData("")]
    [InlineData("# only a comment\n")]
    public void AnEmptyFile_IsADiagnostic(string yaml)
    {
        var spec = KsySpec.Load(yaml);

        Assert.Equal(SpecProblem.MissingKey, Assert.Single(spec.Diagnostics).Problem);
        Assert.Empty(spec.Root.Seq);
    }

    [Fact]
    public void MissingMeta_AndMissingId_AreDiagnostics()
    {
        var noMeta = KsySpec.Load("seq:\n  - id: a\n");
        var noId = KsySpec.Load("meta:\n  endian: le\n");

        Assert.Equal(SpecProblem.MissingKey, Assert.Single(noMeta.Diagnostics).Problem);
        Assert.Equal(new SpecPosition(1, 1), noMeta.Diagnostics[0].Position);
        Assert.Equal("a", noMeta.Root.Seq[0].Id);
        Assert.Equal(SpecProblem.MissingKey, Assert.Single(noId.Diagnostics).Problem);
        Assert.Equal(new SpecPosition(2, 3), noId.Diagnostics[0].Position);
        Assert.Equal(SpecByteOrder.Little, noId.Meta!.Endian!.Fixed);
    }

    [Fact]
    public void ANestedTypeNeedsNoId()
    {
        var spec = KsySpec.Load("meta:\n  id: top\ntypes:\n  inner:\n    meta:\n      endian: be\n");

        Assert.Empty(spec.Diagnostics);
        Assert.Equal(SpecByteOrder.Big, spec.Root.Types[0].Meta!.Endian!.Fixed);
    }

    [Fact]
    public void DuplicateFieldNames_AreDiagnostics_AcrossSeqParamsAndInstances()
    {
        var spec = KsySpec.Load("""
            meta:
              id: dups
            params:
              - id: len
                type: u1
            seq:
              - id: a
                type: u1
              - id: a
                type: u2
              - id: len
                type: u1
            instances:
              a:
                value: 1
            """);

        Assert.Equal(
            [new SpecPosition(9, 5), new SpecPosition(11, 5), new SpecPosition(14, 3)],
            spec.Diagnostics.Select(diagnostic => diagnostic.Position));
        Assert.All(spec.Diagnostics, diagnostic => Assert.Equal(SpecProblem.DuplicateName, diagnostic.Problem));
        Assert.Equal(3, spec.Root.Seq.Count);
    }

    [Fact]
    public void InvalidNames_AreDiagnostics_AndStillLoad()
    {
        var spec = KsySpec.Load("""
            meta:
              id: names
            seq:
              - id: Camel
                type: u1
            instances:
              2nd:
                value: 1
            types:
              Header:
                seq: []
            enums:
              Kind:
                1: one
            """);

        Assert.Equal(
            [new SpecPosition(4, 9), new SpecPosition(7, 3), new SpecPosition(10, 3), new SpecPosition(13, 3)],
            spec.Diagnostics.Select(diagnostic => diagnostic.Position));
        Assert.All(spec.Diagnostics, diagnostic => Assert.Equal(SpecProblem.InvalidName, diagnostic.Problem));
        Assert.NotNull(spec.Root.FindType("Header"));
        Assert.NotNull(spec.Root.FindInstance("2nd"));
        Assert.NotNull(spec.Root.FindEnum("Kind"));
    }

    [Fact]
    public void UnknownAttributeAndParamKeys_AreDiagnostics_DashKeysAreNot()
    {
        var spec = KsySpec.Load("""
            meta:
              id: keys
            params:
              - id: p
                typ: u1
              - type: u1
            seq:
              - id: a
                sise: 4
                -sise: fine
            instances:
              b:
                valu: 1
            """);

        Assert.Equal(
            [
                (SpecProblem.UnknownKey, new SpecPosition(5, 5)),
                (SpecProblem.MissingKey, new SpecPosition(6, 5)),
                (SpecProblem.UnknownKey, new SpecPosition(9, 5)),
                (SpecProblem.UnknownKey, new SpecPosition(13, 5)),
            ],
            spec.Diagnostics.Select(diagnostic => (diagnostic.Problem, diagnostic.Position)));
        Assert.Equal(2, spec.Root.Params.Count);
        Assert.Null(spec.Root.Params[1].Id);
    }

    [Fact]
    public void ManyProblems_AreAllReported_InFileOrder()
    {
        var spec = KsySpec.Load("""
            meta:
              id: many
              endian: sideways
            seq:
              - id: ok
                type: u1
              - not a map
            types:
              Bad:
                seq:
                  - id: inner
                    type: u1
                    bogus: 1
            """);

        Assert.Equal(
            [SpecProblem.MalformedValue, SpecProblem.WrongNodeKind, SpecProblem.InvalidName, SpecProblem.UnknownKey],
            spec.Diagnostics.Select(diagnostic => diagnostic.Problem));
        Assert.Equal("ok", Assert.Single(spec.Root.Seq).Id);
        Assert.Equal("inner", spec.Root.Types[0].Seq[0].Id);
    }
}

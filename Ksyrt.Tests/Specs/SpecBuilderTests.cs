using Ksyrt.Specs;

namespace Ksyrt.Tests.Specs;

/// <summary>Specs built in code: the same model a file loads to, without positions.</summary>
public class SpecBuilderTests
{
    private const string PointYaml = """
        meta:
          id: point
          title: A point
          endian: le
          bit-endian: be
          encoding: ASCII
          imports:
            - common/header
        doc: |-
          A point,
          on two lines.
        doc-ref: https://example.com/point
        params:
          - id: scale
            type: u1
        seq:
          - id: x
            type: s4
          - id: y
            type: s4
          - id: label
            type: str
            size: 8
          - id: magic
            contents: [0x50, 0x4b]
          - id: flags
            type: flags
        instances:
          is_origin:
            value: x == 0 and y == 0
        types:
          flags:
            seq:
              - id: visible
                type: b1
        enums:
          kind:
            1: small
            2:
              id: large
              -orig-id: LARGE
        -host-key: kept
        """;

    private static SpecTypeBuilder Point() => new SpecTypeBuilder()
        .Id("point")
        .Title("A point")
        .Endian(SpecByteOrder.Little)
        .BitEndian(SpecByteOrder.Big)
        .Encoding("ASCII")
        .Import("common/header")
        .Doc("A point,\non two lines.")
        .DocRef("https://example.com/point")
        .Param("scale", "u1")
        .Seq("x", "s4")
        .Seq("y", "s4")
        .Seq("label", "str", label => label.Add("size", 8))
        .Seq("magic", keys: magic => magic.AddList("contents", SpecScalar.Plain("0x50"), SpecScalar.Plain("0x4b")))
        .Seq("flags", "flags")
        .Instance("is_origin", origin => origin.Add("value", "x == 0 and y == 0"))
        .Type("flags", flags => flags.Seq("visible", "b1"))
        .Enum("kind", kind => kind.Member(1, "small").Member(2, "large", large => large.Add("-orig-id", "LARGE")))
        .Add("-host-key", SpecScalar.Plain("kept"));

    [Fact]
    public void ABuiltSpec_HasTheContentOfTheSameFile()
    {
        var built = Point().Build();
        var loaded = KsySpec.Load(PointYaml);

        // The spec imports something and nothing was given to find it with; that is all either says.
        Assert.All(built.Diagnostics, diagnostic => Assert.Equal(SpecProblem.ImportNotFound, diagnostic.Problem));
        Assert.All(loaded.Diagnostics, diagnostic => Assert.Equal(SpecProblem.ImportNotFound, diagnostic.Problem));
        Assert.True(built.SameContent(loaded), built.ToYaml());
    }

    [Fact]
    public void ABuiltSpec_IsStructuredLikeALoadedOne_WithoutPositions()
    {
        var spec = Point().Build();

        Assert.Equal("point", spec.Root.Name);
        Assert.Equal(SpecByteOrder.Little, spec.Meta!.Endian!.Fixed);
        Assert.Equal("common/header", Assert.Single(spec.Meta.Imports).Text);
        Assert.Equal(["x", "y", "label", "magic", "flags"], spec.Root.Seq.Select(attribute => attribute.Id));
        Assert.Equal("8", ((SpecScalar)spec.Root.Seq[2].Find("size")!).Text);
        Assert.Equal("visible", spec.Root.FindType("flags")!.Seq[0].Id);
        Assert.True(spec.Root.Enums[0].TryFindMember(2, out var large));
        Assert.Equal("LARGE", ((SpecScalar)large.ExtensionEntries.Single().Content).Text);
        Assert.False(spec.Root.Seq[0].Position.IsKnown);
        Assert.False(spec.Document.Position.IsKnown);
    }

    [Fact]
    public void ABuiltSpecsProblems_AreDiagnostics_WithUnknownPositions()
    {
        var spec = new SpecTypeBuilder()
            .Id("Bad")
            .Seq("a", "u1", a => a.Add("sizee", 1))
            .Build();

        Assert.Equal([SpecProblem.InvalidName, SpecProblem.UnknownKey], spec.Diagnostics.Select(diagnostic => diagnostic.Problem));
        Assert.All(spec.Diagnostics, diagnostic => Assert.False(diagnostic.Position.IsKnown));
    }

    [Fact]
    public void ANameAddedTwice_IsABugInTheBuildingCode_AndThrows()
    {
        var builder = new SpecTypeBuilder()
            .Id("twice")
            .Type("a", _ => { })
            .Type("a", _ => { });

        Assert.Throws<ArgumentException>(builder.Build);
        Assert.Throws<ArgumentException>(() => new SpecMapBuilder().Add("k", 1).Add("k", 2).Build());
    }

    [Fact]
    public void Prose_StaysAString_HoweverItReads()
    {
        var spec = new SpecTypeBuilder().Id("prose").Doc("123").DocRef("a").DocRef("true").Build();

        Assert.Equal("123", spec.Root.Doc);
        Assert.Equal(["a", "true"], spec.Root.DocRefs);
        var reloaded = KsySpec.Load(spec.ToYaml());
        Assert.Equal(SpecScalarResolution.String, reloaded.Document.FindScalar("doc")!.Resolution);
        Assert.True(spec.SameContent(reloaded));
    }

    [Fact]
    public void AnEmptyBuilder_IsAnEmptyMap_MissingItsMeta()
    {
        var spec = new SpecTypeBuilder().Build();

        Assert.Equal(0, spec.Document.Count);
        Assert.Equal(SpecProblem.MissingKey, Assert.Single(spec.Diagnostics).Problem);
    }

    [Fact]
    public void AMapBuilder_TakesEveryKindOfScalar()
    {
        var map = new SpecMapBuilder()
            .Add("plain", "a + b")
            .Add("number", 42)
            .Add("flag", true)
            .AddQuoted("text", "0x10")
            .AddMap("type", type => type.Add("switch-on", "kind").AddMap("cases", cases => cases.Add("1", "u1")))
            .Build();

        Assert.Equal(SpecScalarResolution.String, map.FindScalar("plain")!.Resolution);
        Assert.Equal(SpecScalarResolution.Integer, map.FindScalar("number")!.Resolution);
        Assert.True(map.FindScalar("flag")!.TryGetBoolean(out var flag) && flag);
        Assert.Equal(SpecScalarResolution.String, map.FindScalar("text")!.Resolution);
        Assert.Equal("u1", ((SpecMap)((SpecMap)map.Find("type")!).Find("cases")!).FindScalar("1")!.Text);
    }
}

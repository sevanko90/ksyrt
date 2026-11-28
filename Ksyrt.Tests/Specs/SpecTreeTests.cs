using Ksyrt.Specs;

namespace Ksyrt.Tests.Specs;

/// <summary>The YAML read into positioned maps, lists and scalars.</summary>
public class SpecTreeTests
{
    [Fact]
    public void Nodes_CarryTheirLineAndColumn()
    {
        var spec = KsySpec.Load("""
            meta:
              id: sample
            seq:
              - id: magic
                type: u4
            """);

        var document = spec.Document;
        Assert.Equal(new SpecPosition(1, 1), document.Position);
        Assert.Equal(new SpecPosition(1, 1), document[0].Key.Position);

        var meta = (SpecMap)document.Find("meta")!;
        Assert.Equal(new SpecPosition(2, 3), meta.Position);
        Assert.Equal(new SpecPosition(2, 3), meta[0].Key.Position);
        Assert.Equal(new SpecPosition(2, 7), meta[0].Content.Position);

        var seq = (SpecList)document.Find("seq")!;
        Assert.Equal(new SpecPosition(4, 3), seq.Position);
        var magic = (SpecMap)seq[0];
        Assert.Equal(new SpecPosition(4, 5), magic.Position);
        Assert.Equal(new SpecPosition(5, 5), magic.FindEntry("type")!.Key.Position);
        Assert.Equal(new SpecPosition(5, 11), magic.Find("type")!.Position);
    }

    [Fact]
    public void Keys_StayInFileOrder()
    {
        var spec = KsySpec.Load("""
            meta:
              id: order
            instances:
              zeta: { value: 1 }
              alpha: { value: 2 }
              mid: { value: 3 }
              b: { value: 4 }
              a: { value: 5 }
              y: { value: 6 }
              x: { value: 7 }
              c: { value: 8 }
              d: { value: 9 }
              e: { value: 10 }
            """);

        var instances = (SpecMap)spec.Document.Find("instances")!;
        Assert.Equal(
            ["zeta", "alpha", "mid", "b", "a", "y", "x", "c", "d", "e"],
            instances.Entries.Select(entry => entry.Key.Text));
        Assert.False(instances.IsFlow);
        Assert.True(((SpecMap)instances.Find("e")!).IsFlow);

        // Past the scan limit a lookup goes through the index; it must find the same entries.
        Assert.Equal("10", ((SpecMap)instances.Find("e")!).FindScalar("value")!.Text);
        Assert.Null(instances.Find("missing"));
    }

    [Fact]
    public void Scalars_KeepTheirTextAndStyle()
    {
        var spec = KsySpec.Load("""
            meta:
              id: styles
            -plain: some text
            -single: 'it''s single'
            -double: "tab\there"
            -literal: |
              line one
              line two
            -folded: >
              folded
              text
            -hex: 0x10
            -hex-quoted: "0x10"
            """);

        var document = spec.Document;
        AssertScalar(document, "-plain", "some text", SpecScalarStyle.Plain, SpecScalarResolution.String);
        AssertScalar(document, "-single", "it's single", SpecScalarStyle.SingleQuoted, SpecScalarResolution.String);
        AssertScalar(document, "-double", "tab\there", SpecScalarStyle.DoubleQuoted, SpecScalarResolution.String);
        AssertScalar(document, "-literal", "line one\nline two\n", SpecScalarStyle.Literal, SpecScalarResolution.String);
        AssertScalar(document, "-folded", "folded text\n", SpecScalarStyle.Folded, SpecScalarResolution.String);
        AssertScalar(document, "-hex", "0x10", SpecScalarStyle.Plain, SpecScalarResolution.Integer);
        AssertScalar(document, "-hex-quoted", "0x10", SpecScalarStyle.DoubleQuoted, SpecScalarResolution.String);
        Assert.Empty(spec.Diagnostics);
    }

    [Fact]
    public void DashKeys_AreKeptAndListed_AtEveryLevel()
    {
        var spec = KsySpec.Load("""
            meta:
              id: dashes
              -host-setting: on
            -webide-representation: '{magic}'
            seq:
              - id: magic
                type: u1
                -orig-id: MAGIC
            enums:
              kind:
                1:
                  id: one
                  -orig-id: ONE
            """);

        Assert.Empty(spec.Diagnostics);
        Assert.Equal(["-webide-representation"], spec.Document.ExtensionEntries.Select(entry => entry.Key.Text));
        Assert.Equal("on", spec.Meta!.Map.ExtensionEntries.Single().Content is SpecScalar s ? s.Text : null);
        var magic = spec.Root.Seq[0];
        Assert.Equal("MAGIC", ((SpecScalar)magic.Map.ExtensionEntries.Single().Content).Text);
        var one = spec.Root.Enums[0].Members[0];
        Assert.Equal("-orig-id", one.ExtensionEntries.Single().Key.Text);
        Assert.True(SpecMap.IsExtensionKey("-x"));
        Assert.False(SpecMap.IsExtensionKey("x-"));
    }

    [Fact]
    public void FlowLists_KeepTheirStyle()
    {
        var spec = KsySpec.Load("""
            meta:
              id: flow
            seq:
              - id: magic
                contents: [0x50, 0x4b, "x"]
            """);

        var contents = (SpecList)spec.Root.Seq[0].Find("contents")!;
        Assert.True(contents.IsFlow);
        Assert.Equal(3, contents.Count);
        Assert.Equal(SpecScalarResolution.Integer, ((SpecScalar)contents[0]).Resolution);
        Assert.Equal(SpecScalarStyle.DoubleQuoted, ((SpecScalar)contents[2]).Style);
    }

    [Fact]
    public void Aliases_ResolveToTheAnchoredNode()
    {
        var spec = KsySpec.Load("""
            meta:
              id: aliases
            seq:
              - id: a
                type: &int u4
              - id: b
                type: *int
            """);

        Assert.Empty(spec.Diagnostics);
        Assert.Equal("u4", ((SpecScalar)spec.Root.Seq[1].Find("type")!).Text);
    }

    [Fact]
    public void AnAliasToNoAnchor_IsADiagnostic_AndReadsAsNull()
    {
        var spec = KsySpec.Load("""
            meta:
              id: aliases
            seq:
              - id: b
                type: *nowhere
            """);

        var diagnostic = Assert.Single(spec.Diagnostics);
        Assert.Equal(SpecProblem.UnsupportedYaml, diagnostic.Problem);
        Assert.Equal(new SpecPosition(5, 11), diagnostic.Position);
        Assert.True(((SpecScalar)spec.Root.Seq[0].Find("type")!).IsNull);
    }

    [Fact]
    public void ADuplicateKey_IsADiagnosticAtTheSecond_AndTheFirstIsKept()
    {
        var spec = KsySpec.Load("""
            meta:
              id: dup
            seq:
              - id: a
                type: u1
                type: u2
            """);

        var diagnostic = Assert.Single(spec.Diagnostics);
        Assert.Equal(SpecProblem.DuplicateKey, diagnostic.Problem);
        Assert.Equal(new SpecPosition(6, 5), diagnostic.Position);
        Assert.Equal("u1", ((SpecScalar)spec.Root.Seq[0].Find("type")!).Text);
        Assert.Equal(2, spec.Root.Seq[0].Map.Count);
    }

    [Fact]
    public void ADuplicateKey_InALargeMap_IsFoundToo()
    {
        var keys = string.Join('\n', Enumerable.Range(0, 20).Select(i => $"  i{i}: {{ value: {i} }}"));
        var spec = KsySpec.Load($"meta:\n  id: big\ninstances:\n{keys}\n  i3: {{ value: 99 }}\n");

        var diagnostic = Assert.Single(spec.Diagnostics);
        Assert.Equal(SpecProblem.DuplicateKey, diagnostic.Problem);
        Assert.Equal(new SpecPosition(24, 3), diagnostic.Position);
        Assert.Equal(20, spec.Root.Instances.Count);
    }

    [Fact]
    public void AKeyThatIsNotAScalar_IsADiagnostic_AndItsEntryIsDropped()
    {
        var spec = KsySpec.Load("""
            meta:
              id: complex
            ? [a, b]
            : value
            doc: kept
            """);

        var diagnostic = Assert.Single(spec.Diagnostics);
        Assert.Equal(SpecProblem.UnsupportedYaml, diagnostic.Problem);
        Assert.Equal(3, diagnostic.Position.Line);
        Assert.Equal("kept", spec.Root.Doc);
    }

    [Fact]
    public void ASecondDocument_IsADiagnostic_AndIgnored()
    {
        var spec = KsySpec.Load("""
            meta:
              id: first
            ---
            meta:
              id: second
            """);

        var diagnostic = Assert.Single(spec.Diagnostics);
        Assert.Equal(SpecProblem.UnsupportedYaml, diagnostic.Problem);
        Assert.Equal(3, diagnostic.Position.Line);
        Assert.Equal("first", spec.Root.Name);
    }

    [Fact]
    public void ASyntaxError_IsADiagnostic_AndWhatCameBeforeItLoads()
    {
        var spec = KsySpec.Load("""
            meta:
              id: broken
            seq:
              - id: a
                type: u1
              - id: b
                type: "unterminated
            """);

        var diagnostic = Assert.Single(spec.Diagnostics);
        Assert.Equal(SpecProblem.YamlSyntax, diagnostic.Problem);
        Assert.Equal(7, diagnostic.Position.Line);
        Assert.DoesNotContain("Line:", diagnostic.Message, StringComparison.Ordinal);
        Assert.Equal("broken", spec.Root.Name);
        Assert.Equal("a", spec.Root.Seq[0].Id);
    }

    [Fact]
    public void BadIndentation_IsASyntaxError_AtItsLine()
    {
        var spec = KsySpec.Load("""
            meta:
              id: indent
            seq:
              - id: a
               type: u1
            """);

        var diagnostic = Assert.Single(spec.Diagnostics);
        Assert.Equal(SpecProblem.YamlSyntax, diagnostic.Problem);
        Assert.Equal(5, diagnostic.Position.Line);
        Assert.Equal("indent", spec.Root.Name);
    }

    [Fact]
    public void AStream_IsReadAsUtf8_OrByItsByteOrderMark()
    {
        const string yaml = "meta:\n  id: streamed\n  title: Résumé\n";

        using var utf8 = new MemoryStream(System.Text.Encoding.UTF8.GetBytes(yaml));
        using var utf16 = new MemoryStream([.. System.Text.Encoding.Unicode.GetPreamble(), .. System.Text.Encoding.Unicode.GetBytes(yaml)]);

        Assert.Equal("Résumé", KsySpec.Load(utf8).Meta!.Title);
        Assert.Equal("Résumé", KsySpec.Load(utf16).Meta!.Title);
        Assert.True(utf8.CanRead);
    }

    private static void AssertScalar(SpecMap map, string key, string text, SpecScalarStyle style, SpecScalarResolution resolution)
    {
        var scalar = map.FindScalar(key);
        Assert.NotNull(scalar);
        Assert.Equal(text, scalar.Text);
        Assert.Equal(style, scalar.Style);
        Assert.Equal(resolution, scalar.Resolution);
    }
}

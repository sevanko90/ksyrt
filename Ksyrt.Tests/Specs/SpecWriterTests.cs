using Ksyrt.Specs;

namespace Ksyrt.Tests.Specs;

/// <summary>Specs written back out as YAML, which loads back to the same content.</summary>
public class SpecWriterTests
{
    [Fact]
    public void TheWriter_KeepsKeyOrderStylesAndDashKeys()
    {
        const string yaml = """
            meta:
              id: styles
              -host: x
            doc: |
              Two
              lines
            seq:
              - id: magic
                contents: [0x50, 0x4b]
              - id: quoted
                size: '0x10'
                valid: "abc"
                -webide-representation: '{magic}'
              - id: plain
                size: 0x10
            enums:
              kind:
                0x1f: hex
            """;

        var written = KsySpec.Load(yaml).ToYaml();

        // Kaitai's own layout, and every style as it was written.
        Assert.Equal(yaml + "\n", written);
    }

    [Fact]
    public void Writing_ThenLoading_GivesTheSameContent()
    {
        var spec = KsySpec.Load("""
            meta:
              id: round
              endian:
                switch-on: kind
                cases:
                  1: le
                  _: be
            doc: >
              Folded
              prose.
            seq:
              - id: kind
                type: u1
              - id: body
                type:
                  switch-on: kind
                  cases:
                    1: u2
                    2: u4
            instances:
              ternary:
                value: 'kind == 1 ? 2 : 3'
              empty_doc:
                value: 1
                doc:
            """);

        var reloaded = KsySpec.Load(spec.ToYaml());

        Assert.Empty(spec.Diagnostics);
        Assert.Empty(reloaded.Diagnostics);
        Assert.True(spec.SameContent(reloaded), spec.ToYaml());
        Assert.Equal(spec.ToYaml(), reloaded.ToYaml());
        Assert.True(reloaded.Root.FindInstance("empty_doc")!.Map.FindScalar("doc")!.IsNull);
    }

    [Fact]
    public void APlainScalarPlainCannotHold_IsQuoted_AndStaysTheSameString()
    {
        var spec = new SpecTypeBuilder()
            .Id("quoting")
            .Instance("pick", pick => pick.Add("value", "a ? b : c"))
            .Instance("hash", hash => hash.Add("value", "x # not a comment"))
            .Build();

        var reloaded = KsySpec.Load(spec.ToYaml());

        Assert.True(spec.SameContent(reloaded), spec.ToYaml());
        Assert.Equal("a ? b : c", ((SpecScalar)reloaded.Root.FindInstance("pick")!.Find("value")!).Text);
        Assert.Equal("x # not a comment", ((SpecScalar)reloaded.Root.FindInstance("hash")!.Find("value")!).Text);
    }

    [Fact]
    public void WriteYaml_WritesToAWriter()
    {
        var spec = new SpecTypeBuilder().Id("w").Seq("a", "u1").Build();
        using var writer = new StringWriter();

        spec.WriteYaml(writer);

        Assert.Equal("meta:\n  id: w\nseq:\n  - id: a\n    type: u1\n", writer.ToString().ReplaceLineEndings("\n"));
    }

    [Fact]
    public void SameContent_SeesADifference()
    {
        var one = KsySpec.Load("meta:\n  id: a\nseq:\n  - id: x\n    size: 0x10\n");
        var quoted = KsySpec.Load("meta:\n  id: a\nseq:\n  - id: x\n    size: '0x10'\n");
        var reordered = KsySpec.Load("meta:\n  id: a\nseq:\n  - size: 0x10\n    id: x\n");

        Assert.False(one.SameContent(quoted));
        Assert.False(one.SameContent(reordered));
        Assert.False(one.SameContent(null));
        Assert.True(one.SameContent(one));
    }
}

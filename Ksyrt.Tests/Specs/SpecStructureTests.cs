using Ksyrt.Specs;

namespace Ksyrt.Tests.Specs;

/// <summary>The document sorted into types, attributes, instances, params and enums.</summary>
public class SpecStructureTests
{
    private const string Archive = """
        meta:
          id: archive
          endian: le
        doc: An archive of entries.
        doc-ref:
          - https://example.com/spec
          - Section 4
        to-string: magic.to_s
        params:
          - id: version
            type: u1
            doc: Which revision.
        seq:
          - id: magic
            contents: AR
          - id: count
            type: u4
          - type: u2
          - id: entries
            type: entry
            repeat: expr
            repeat-expr: count
        instances:
          trailer:
            pos: _io.size - 4
            type: u4
            doc-ref: Trailer section
          is_empty:
            value: count == 0
        types:
          entry:
            seq:
              - id: kind
                type: u1
                enum: entry_kind
              - id: body
                type: body
            types:
              body:
                seq:
                  - id: len
                    type: u2
            enums:
              entry_kind:
                1: file
                2: folder
        enums:
          compression:
            0: none
            8: deflate
        """;

    [Fact]
    public void TheTopLevelType_IsNamedByMetaId()
    {
        var spec = KsySpec.Load(Archive);

        Assert.Empty(spec.Diagnostics);
        Assert.Equal("archive", spec.Root.Name);
        Assert.Null(spec.Root.Parent);
        Assert.Same(spec.Root.Meta, spec.Meta);
        Assert.Same(spec.Document, spec.Root.Map);
        Assert.Equal("An archive of entries.", spec.Root.Doc);
        Assert.Equal(["https://example.com/spec", "Section 4"], spec.Root.DocRefs);
        Assert.Equal("magic.to_s", spec.Root.ToStringExpression!.Text);
    }

    [Fact]
    public void Seq_IsInOrder_WithEachAttributesMap()
    {
        var root = KsySpec.Load(Archive).Root;

        Assert.Equal(["magic", "count", null, "entries"], root.Seq.Select(attribute => attribute.Id));
        Assert.Equal([0, 1, 2, 3], root.Seq.Select(attribute => attribute.Index));
        Assert.All(root.Seq, attribute => Assert.Equal(SpecAttributeRole.Seq, attribute.Role));
        Assert.All(root.Seq, attribute => Assert.Same(root, attribute.DeclaringType));

        var entries = root.Seq[3];
        Assert.Equal("count", ((SpecScalar)entries.Find("repeat-expr")!).Text);
        Assert.Equal(new SpecPosition(19, 5), entries.Position);
        Assert.Equal("(unnamed 2)", root.Seq[2].ToString());
    }

    [Fact]
    public void Instances_AreByNameInFileOrder()
    {
        var root = KsySpec.Load(Archive).Root;

        Assert.Equal(["trailer", "is_empty"], root.Instances.Select(instance => instance.Id));
        var trailer = root.FindInstance("trailer")!;
        Assert.Equal(SpecAttributeRole.Instance, trailer.Role);
        Assert.Equal(new SpecPosition(24, 3), trailer.Position);
        Assert.Equal("_io.size - 4", ((SpecScalar)trailer.Find("pos")!).Text);
        Assert.Equal(["Trailer section"], trailer.DocRefs);
        Assert.Equal(1, root.FindInstance("is_empty")!.Index);
        Assert.Null(root.FindInstance("magic"));
    }

    [Fact]
    public void Params_AreInOrder()
    {
        var param = Assert.Single(KsySpec.Load(Archive).Root.Params);

        Assert.Equal("version", param.Id);
        Assert.Equal("Which revision.", param.Doc);
        Assert.Equal("u1", ((SpecScalar)param.Map.Find("type")!).Text);
    }

    [Fact]
    public void NestedTypes_FormATree()
    {
        var root = KsySpec.Load(Archive).Root;

        var entry = root.FindType("entry")!;
        Assert.Same(root, entry.Parent);
        Assert.Equal(new SpecPosition(31, 3), entry.Position);
        Assert.Null(entry.Meta);
        var body = entry.FindType("body")!;
        Assert.Same(entry, body.Parent);
        Assert.Equal("len", body.Seq[0].Id);
        Assert.Null(root.FindType("body"));
        Assert.Equal(["file", "folder"], entry.FindEnum("entry_kind")!.Members.Select(member => member.Id));
        Assert.Equal("compression", Assert.Single(root.Enums).Name);
    }

    [Fact]
    public void AnEmptySpec_HasEmptyParts()
    {
        var spec = KsySpec.Load("meta:\n  id: empty\n");

        Assert.Empty(spec.Diagnostics);
        Assert.Empty(spec.Root.Seq);
        Assert.Empty(spec.Root.Instances);
        Assert.Empty(spec.Root.Params);
        Assert.Empty(spec.Root.Types);
        Assert.Empty(spec.Root.Enums);
        Assert.Empty(spec.Root.DocRefs);
        Assert.Null(spec.Root.Doc);
    }
}

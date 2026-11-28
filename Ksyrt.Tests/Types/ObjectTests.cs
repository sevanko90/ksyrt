using Ksyrt.Budgets;
using Ksyrt.Streams;
using Ksyrt.Tests.Support;
using Ksyrt.Tree;

namespace Ksyrt.Tests.Types;

/// <summary>User types: parameters, <c>_parent</c>, <c>_root</c>, <c>_io</c>, <c>_index</c>, and what a type nested in another sees.</summary>
public class ObjectTests
{
    [Fact]
    public void AUserTypeAttribute_IsAnObjectWithChildren()
    {
        const string Spec = "meta: {id: t}\nseq:\n  - {id: head, type: header}\n  - {id: tail, type: u1}\ntypes:\n  header:\n    seq:\n      - {id: magic, type: u2be}\n      - {id: flags, type: u1}\n";
        using var tree = OpenedSpec.Over(Spec, 0xCA, 0xFE, 3, 9);

        var head = tree.Root["head"];

        Assert.Equal(KsNodeKind.Object, head.Kind);
        Assert.Equal("header", head.TypeText);
        Assert.Equal(0xCAFE, head["magic"].AsInteger());
        Assert.Equal(["magic", "flags"], head.Children.Select(child => child.Name).ToArray());
        Assert.Equal(new KsRange(0, 3, 0, 24), head.Range);
        Assert.Equal(9, tree.Root["tail"].AsInteger());
        Assert.Equal("/head/magic", head["magic"].Path);
    }

    [Fact]
    public void Parameters_AreGivenByTheAttributeThatUsesTheType()
    {
        const string Spec = """
            meta: {id: t}
            seq:
              - {id: n, type: u1}
              - {id: a, type: 'item(n, 7)'}
              - {id: b, type: 'item(n + 1, 8)'}
            types:
              item:
                params:
                  - {id: len, type: u4}
                  - {id: tag, type: u1}
                seq:
                  - {id: body, size: len}
                instances:
                  tagged: {value: tag * 10}
            """;
        using var tree = OpenedSpec.Over(Spec, 1, 0xAA, 0xBB, 0xCC);

        Assert.Equal(new ByteRange(1, 1), tree.Root["a"]["body"].AsBytes());
        Assert.Equal(70, tree.Root["a"]["tagged"].AsInteger());
        Assert.Equal(new ByteRange(2, 2), tree.Root["b"]["body"].AsBytes());
        Assert.Equal(80, tree.Root["b"]["tagged"].AsInteger());
    }

    [Fact]
    public void ParentAndRoot_AreReadFromInsideAChild()
    {
        const string Spec = """
            meta: {id: t}
            seq:
              - {id: count, type: u1}
              - {id: child, type: part}
            types:
              part:
                seq:
                  - {id: data, size: _parent.count}
                instances:
                  from_root: {value: _root.count + 100}
            """;
        using var tree = OpenedSpec.Over(Spec, 2, 5, 6);

        Assert.Equal(new ByteRange(1, 2), tree.Root["child"]["data"].AsBytes());
        Assert.Equal(102, tree.Root["child"]["from_root"].AsInteger());
    }

    [Fact]
    public void ParentFalse_GivesTheChildNoParent_AndAParentExpressionNamesAnother()
    {
        const string Spec = """
            meta: {id: t}
            seq:
              - {id: n, type: u1}
              - {id: mid, type: middle}
            types:
              middle:
                seq:
                  - {id: kid, type: leaf, parent: _parent}
              leaf:
                seq:
                  - {id: data, size: _parent.n}
            """;
        using var tree = OpenedSpec.Over(Spec, 2, 5, 6);

        Assert.Equal(new ByteRange(1, 2), tree.Root["mid"]["kid"]["data"].AsBytes());
    }

    [Fact]
    public void AnIoOfASizedAttribute_IsItsSubstream()
    {
        const string Spec = """
            meta: {id: t}
            seq:
              - {id: sub, size: 4, type: blob}
            types:
              blob:
                seq:
                  - {id: a, type: u1}
                instances:
                  where: {value: _io.size}
                  eof_now: {value: _io.eof}
            """;
        using var tree = OpenedSpec.Over(Spec, 1, 2, 3, 4, 5, 6);

        Assert.Equal(4, tree.Root["sub"]["where"].AsInteger());
        Assert.False(tree.Root["sub"]["eof_now"].AsBoolean());
    }

    [Fact]
    public void ARecursiveType_IsReadAsFarAsTheBytesGo()
    {
        const string Spec = """
            meta: {id: t}
            seq:
              - {id: more, type: u1}
              - {id: next, type: t, if: more != 0}
            """;
        using var tree = OpenedSpec.Over(Spec, 1, 1, 1, 0);

        Assert.Equal(0, tree.Root["next"]["next"]["next"]["more"].AsInteger());
        Assert.Equal(KsNodeStatus.Absent, tree.Root["next"]["next"]["next"]["next"].Status);
    }

    [Fact]
    public void ATypeThatContainsItselfWithoutEnd_IsAnErrorNotAStackOverflow()
    {
        const string Spec = "meta: {id: t}\nseq:\n  - {id: inner, type: t}\n";
        using var tree = OpenedSpec.Over(Spec, 1, 2, 3);

        var inner = tree.Root["inner"];

        Assert.Equal(KsNodeStatus.Failed, inner.Status);
    }

    [Fact]
    public void ASizeThatDependsOnItself_IsAnErrorNotAStackOverflow()
    {
        using var tree = OpenedSpec.Over("meta: {id: t}\nseq:\n  - {id: a, size: b.length}\n  - {id: b, size: a.length}\n", 1, 2, 3, 4);

        Assert.Equal(KsNodeStatus.Failed, tree.Root["a"].Status);
    }

    [Fact]
    public void ANestedTypeIsFoundFromWhereItIsUsed_AndEnumsFromTheTypesAroundIt()
    {
        const string Spec = """
            meta: {id: t}
            seq:
              - {id: a, type: outer::inner}
              - {id: b, type: outer}
            types:
              outer:
                seq:
                  - {id: x, type: inner}
                types:
                  inner:
                    seq:
                      - {id: v, type: u1, enum: color}
            enums:
              color:
                1: red
                2: green
            """;
        using var tree = OpenedSpec.Over(Spec, 2, 1);

        Assert.Equal("green", tree.Root["a"]["v"].EnumName);
        Assert.Equal("red", tree.Root["b"]["x"]["v"].EnumName);
    }
}

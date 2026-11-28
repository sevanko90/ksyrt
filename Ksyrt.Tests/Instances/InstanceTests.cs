using Ksyrt.Budgets;
using Ksyrt.Streams;
using Ksyrt.Tests.Support;
using Ksyrt.Tree;

namespace Ksyrt.Tests.Instances;

/// <summary>Value instances, and instances read from a position.</summary>
public class InstanceTests
{
    [Fact]
    public void AValueInstance_IsComputedFromTheSeq()
    {
        using var tree = OpenedSpec.Over(
            "meta: {id: t}\nseq:\n  - {id: a, type: u1}\n  - {id: b, type: u1}\ninstances:\n  sum: {value: a + b}\n  doubled: {value: sum * 2}\n  label: {value: '\"n=\" + sum.to_s'}\n",
            3, 4);

        Assert.Equal(7, tree.Root["sum"].AsInteger());
        Assert.Equal(14, tree.Root["doubled"].AsInteger());
        Assert.Equal("n=7", tree.Root["label"].AsString());
        Assert.Equal("sum", tree.Root["sum"].Name);
        Assert.False(tree.Root["sum"].Range.HasPlace);
    }

    [Fact]
    public void ChildrenAreTheSeqThenTheInstances()
    {
        using var tree = OpenedSpec.Over("meta: {id: t}\nseq:\n  - {id: a, type: u1}\n  - {id: b, type: u1}\ninstances:\n  c: {value: a}\n  d: {value: b}\n", 1, 2);

        Assert.Equal(["a", "b", "c", "d"], tree.Root.Children.Select(child => child.Name).ToArray());
        Assert.Equal(4, tree.Root.ChildCount);
        Assert.Equal("c", tree.Root[2].Name);
    }

    [Fact]
    public void AValueInstanceWithAFalseIf_IsAbsent()
    {
        using var tree = OpenedSpec.Over("meta: {id: t}\nseq:\n  - {id: a, type: u1}\ninstances:\n  b: {value: a * 2, if: a > 5}\n", 3);

        Assert.Equal(KsNodeStatus.Absent, tree.Root["b"].Status);
    }

    [Fact]
    public void AValueInstanceThatFails_IsAnErrorOnItsNode()
    {
        using var tree = OpenedSpec.Over("meta: {id: t}\nseq:\n  - {id: a, type: u1}\ninstances:\n  b: {value: 100 / a}\n  c: {value: a}\n", 0);

        Assert.Equal(KsNodeStatus.Failed, tree.Root["b"].Status);
        Assert.Equal(KsErrorKind.Expression, tree.Root["b"].Error!.Kind);
        Assert.Equal(0, tree.Root["c"].AsInteger());
    }

    [Fact]
    public void AValueInstanceThatDependsOnItself_IsAnErrorNotACrash()
    {
        using var tree = OpenedSpec.Over("meta: {id: t}\nseq:\n  - {id: a, type: u1}\ninstances:\n  x: {value: y + 1}\n  y: {value: x + 1}\n", 0);

        Assert.Equal(KsNodeStatus.Failed, tree.Root["x"].Status);
    }

    [Fact]
    public void APositionedInstance_ReadsWhereItsPosSays_WithoutMovingTheSeq()
    {
        using var tree = OpenedSpec.Over(
            "meta: {id: t, endian: be}\nseq:\n  - {id: at, type: u1}\n  - {id: next, type: u1}\ninstances:\n  far: {pos: at, type: u2}\n  blob: {pos: at, size: 2}\n",
            3, 9, 0, 1, 2);

        Assert.Equal(9, tree.Root["next"].AsInteger());
        Assert.Equal(0x0102, tree.Root["far"].AsInteger());
        Assert.Equal(new ByteRange(3, 2), tree.Root["blob"].AsBytes());
        Assert.Equal(new KsRange(3, 2, 0, 16), tree.Root["far"].Range);
    }

    [Fact]
    public void AnInstanceBeyondTheInput_IsAnEndOfStreamErrorOnItsNode()
    {
        using var tree = OpenedSpec.Over("meta: {id: t}\nseq:\n  - {id: a, type: u1}\ninstances:\n  far: {pos: 10, type: u1}\n", 1);

        Assert.Equal("EndOfStreamError", tree.Root["far"].Error!.Code);
        Assert.Equal(1, tree.Root["a"].AsInteger());
    }

    [Fact]
    public void AnInstanceMayReadAnotherStream_WithIo()
    {
        const string Spec = """
            meta: {id: t}
            seq:
              - {id: window, size: 3, type: inner}
              - {id: after, type: u1}
            instances:
              from_inner: {io: window._io, pos: 1, type: u1}
              from_root: {io: _root._io, pos: 4, type: u1}
            types:
              inner:
                seq:
                  - {id: a, type: u1}
            """;
        using var tree = OpenedSpec.Over(Spec, 10, 11, 12, 13, 14);

        Assert.Equal(11, tree.Root["from_inner"].AsInteger());
        Assert.Equal(14, tree.Root["from_root"].AsInteger());
    }

    [Fact]
    public void AnInstancesIoPos_IsTheEndOfTheSeq()
    {
        using var tree = OpenedSpec.Over(
            "meta: {id: t}\nseq:\n  - {id: a, type: u2be}\ninstances:\n  after: {pos: _io.pos, type: u1}\n  size_of_it: {value: _io.size - _io.pos}\n",
            0, 1, 5, 6);

        Assert.Equal(5, tree.Root["after"].AsInteger());
        Assert.Equal(2, tree.Root["size_of_it"].AsInteger());
    }

    [Fact]
    public void AnInstanceTheSeqNeeds_FindsTheStreamWhereThatAttributeStarts()
    {
        const string Spec = """
            meta: {id: t}
            seq:
              - {id: a, type: u1}
              - {id: items, type: u1, repeat: expr, repeat-expr: count}
            instances:
              count: {pos: _io.pos + 2, type: u1}
              tail: {pos: _io.pos + 1, type: u1}
              through: {value: count + 0}
            """;
        using var tree = OpenedSpec.Over(Spec, 9, 5, 6, 2, 7);

        // `count` is asked for by `items`, which starts at 1, so it is at 1 + 2; `tail` is asked for by
        // nothing in the sequence, which ends at 3, so it is at 3 + 1.
        Assert.Equal(2, tree.Root["count"].AsInteger());
        Assert.Equal(2, tree.Root["through"].AsInteger());
        Assert.Equal([5, 6], tree.Root["items"].Children.Select(child => child.AsInteger()).ToArray());
        Assert.Equal(7, tree.Root["tail"].AsInteger());
    }
}

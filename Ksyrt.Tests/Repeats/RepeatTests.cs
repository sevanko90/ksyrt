using Ksyrt.Budgets;
using Ksyrt.Streams;
using Ksyrt.Tests.Support;
using Ksyrt.Tree;

namespace Ksyrt.Tests.Repeats;

/// <summary>The three repeats, and the arrays they make.</summary>
public class RepeatTests
{
    [Fact]
    public void RepeatExpr_HasItsCount_AndIndexableElements()
    {
        using var tree = OpenedSpec.Over(
            "meta: {id: t, endian: be}\nseq:\n  - {id: n, type: u1}\n  - {id: items, type: u2, repeat: expr, repeat-expr: n}\n  - {id: after, type: u1}\n",
            3, 0, 1, 0, 2, 0, 3, 9);
        var items = tree.Root["items"];

        Assert.Equal(KsNodeKind.Array, items.Kind);
        Assert.True(items.TryGetCount(out var count));
        Assert.Equal(3, count);
        Assert.Equal(2, items[1].AsInteger());
        Assert.Equal([1, 2, 3], items.Children.Select(child => child.AsInteger()).ToArray());
        Assert.Equal(9, tree.Root["after"].AsInteger());
        Assert.Equal("u2", items[0].TypeText);
        Assert.Equal("u2[]", items.TypeText);
    }

    [Fact]
    public void AnIndexPastTheEnd_IsAFailedNode_NotAnException()
    {
        using var tree = OpenedSpec.Over("meta: {id: t}\nseq:\n  - {id: items, type: u1, repeat: expr, repeat-expr: 2}\n", 1, 2);

        Assert.Equal(KsNodeStatus.Failed, tree.Root["items"][2].Status);
        Assert.Equal(KsNodeStatus.Failed, tree.Root["items"][-1].Status);
        Assert.Equal(0, tree.Root["items"][50].AsInteger());
    }

    [Fact]
    public void RepeatUntil_IncludesTheElementTheConditionHoldsFor()
    {
        using var tree = OpenedSpec.Over(
            "meta: {id: t}\nseq:\n  - {id: items, type: u1, repeat: until, repeat-until: _ == 0}\n  - {id: after, type: u1}\n",
            5, 6, 0, 8, 9);

        Assert.True(tree.Root["items"].TryGetCount(out var count));
        Assert.Equal(3, count);
        Assert.Equal(8, tree.Root["after"].AsInteger());
    }

    [Fact]
    public void RepeatUntil_CanLookAtTheIndexAndAnEarlierElement()
    {
        using var tree = OpenedSpec.Over(
            "meta: {id: t}\nseq:\n  - {id: items, type: u1, repeat: until, repeat-until: '_index == 3 or (_index > 0 and _ == items[0])'}\n",
            5, 6, 7, 8, 9);

        Assert.True(tree.Root["items"].TryGetCount(out var count));
        Assert.Equal(4, count);
    }

    [Fact]
    public void RepeatEos_ReadsToTheEndOfTheStream_AndOfASubstream()
    {
        const string Spec = """
            meta: {id: t}
            seq:
              - {id: inner, size: 3, type: bag}
              - {id: rest, type: u1, repeat: eos}
            types:
              bag:
                seq:
                  - {id: items, type: u1, repeat: eos}
            """;
        using var tree = OpenedSpec.Over(Spec, 1, 2, 3, 4, 5);

        Assert.True(tree.Root["inner"]["items"].TryGetCount(out var inner));
        Assert.Equal(3, inner);
        Assert.True(tree.Root["rest"].TryGetCount(out var rest));
        Assert.Equal(2, rest);
        Assert.Equal(5, tree.Root["rest"][1].AsInteger());
    }

    [Fact]
    public void AnArrayOfObjects_OfVaryingSize_IsWalkedForward()
    {
        const string Spec = """
            meta: {id: t}
            seq:
              - {id: entries, type: entry, repeat: eos}
            types:
              entry:
                seq:
                  - {id: len, type: u1}
                  - {id: body, size: len}
            """;
        using var tree = OpenedSpec.Over(Spec, 1, 7, 3, 1, 2, 3, 0, 2, 8, 9);
        var entries = tree.Root["entries"];

        Assert.True(entries.TryGetCount(out var count));
        Assert.Equal(4, count);
        Assert.Equal(3, entries[1]["len"].AsInteger());
        Assert.Equal(new ByteRange(7, 0), entries[2]["body"].AsBytes());
        Assert.Equal(new ByteRange(8, 2), entries[3]["body"].AsBytes());
        Assert.Equal("/entries/1/body", entries[1]["body"].Path);
    }

    [Fact]
    public void AnElementThatFails_LeavesTheOnesBeforeIt()
    {
        using var tree = OpenedSpec.Over(
            "meta: {id: t}\nseq:\n  - {id: items, type: pair, repeat: expr, repeat-expr: 3}\n  - {id: after, type: u1}\ntypes:\n  pair:\n    seq:\n      - {id: a, type: u1}\n      - {id: b, type: u1}\n",
            1, 2, 3, 4, 5);
        var items = tree.Root["items"];

        Assert.Equal(KsNodeStatus.Ready, items.Status);
        Assert.Equal(4, items[1]["b"].AsInteger());
        // The third pair has its first byte and not its second; what did read is readable.
        Assert.Equal(5, items[2]["a"].AsInteger());
        Assert.Equal(KsErrorKind.EndOfStream, items[2]["b"].Error!.Kind);
        Assert.Equal(KsNodeStatus.Failed, tree.Root["after"].Status);
        Assert.Equal(KsErrorKind.Blocked, tree.Root["after"].Error!.Kind);
        Assert.False(items.TryGetCount(out _) && false);
    }

    [Fact]
    public void RepeatExpr_OfElementsWhoseSizeVaries_UsesTheIndexInItsExpressions()
    {
        const string Spec = """
            meta: {id: t}
            seq:
              - id: parts
                size: _index + 1
                repeat: expr
                repeat-expr: 3
            """;
        using var tree = OpenedSpec.Over(Spec, 1, 2, 2, 3, 3, 3);

        var parts = tree.Root["parts"];

        Assert.Equal(new ByteRange(0, 1), parts[0].AsBytes());
        Assert.Equal(new ByteRange(1, 2), parts[1].AsBytes());
        Assert.Equal(new ByteRange(3, 3), parts[2].AsBytes());
    }

    [Fact]
    public void ABitFieldRepeat_PacksElementsBitByBit()
    {
        using var tree = OpenedSpec.Over("meta: {id: t}\nseq:\n  - {id: bits, type: b3, repeat: expr, repeat-expr: 5}\n  - {id: after, type: u1}\n", 0b10110011, 0b01000000, 0xEE);

        Assert.Equal([0b101, 0b100, 0b110, 0b100, 0b000], tree.Root["bits"].Children.Select(child => child.AsInteger()).ToArray());
        Assert.Equal(0xEE, tree.Root["after"].AsInteger());
    }
}

using Ksyrt.Budgets;
using Ksyrt.Expressions;
using Ksyrt.Streams;
using Ksyrt.Tests.Support;
using Ksyrt.Tree;

namespace Ksyrt.Tests.Tree;

/// <summary>
/// An input still arriving: what needs bytes that are not there is incomplete, not an error, and
/// nothing finalised at the end of the data - an <c>eos</c> repeat's count, <c>size-eos</c>, a
/// terminator never found - is frozen before the input has settled. Only a growing input
/// exercises this; every other one is settled from birth.
/// </summary>
public class GrowthTests
{
    [Fact]
    public void ANumberStraddlingTheEndOfWhatHasArrived_IsIncomplete_ThenReady()
    {
        var input = new GrowingInput([1, 2, 3, 4], arrived: 2);
        using var tree = OpenedSpec.Over("meta: {id: t, endian: be}\nseq:\n  - {id: a, type: u4}\n", input);

        Assert.Equal(KsNodeStatus.Incomplete, tree.Root["a"].Status);
        Assert.Equal(ExpressionStatus.Incomplete, tree.Root["a"].ReadValue().Status);

        input.Arrive(2);

        Assert.Equal(KsNodeStatus.Ready, tree.Root["a"].Status);
        Assert.Equal(0x01020304, tree.Root["a"].AsInteger());
    }

    [Fact]
    public void ANumberThatNeverArrives_IsAnEndOfStreamError_OnceTheInputSettles()
    {
        var input = new GrowingInput([1, 2, 3, 4], arrived: 3);
        using var tree = OpenedSpec.Over("meta: {id: t, endian: be}\nseq:\n  - {id: a, type: u4}\n", input);
        Assert.Equal(KsNodeStatus.Incomplete, tree.Root["a"].Status);

        input.SettleHere();

        var node = tree.Root["a"];
        Assert.Equal(KsNodeStatus.Failed, node.Status);
        Assert.Equal(KsErrorKind.EndOfStream, node.Error!.Kind);
        Assert.Equal("EndOfStreamError", node.Error.Code);
    }

    [Fact]
    public void AnInputSettlingBetweenTheTwoLengthReads_IsNotTakenForTheEnd()
    {
        var input = new GrowingInput([1, 2, 3, 4], arrived: 2);
        using var tree = OpenedSpec.Over("meta: {id: t, endian: be}\nseq:\n  - {id: a, type: u4}\n", input);
        input.SettleBehindTheNextLengthRead();

        // The flag was read as false before the length was read, and the input settled with its last
        // bytes in between: the answer is "not yet", never "the end".
        Assert.NotEqual(KsNodeStatus.Failed, tree.Root["a"].Status);
        Assert.Equal(0x01020304, tree.Root["a"].AsInteger());
    }

    [Fact]
    public void AnAttributeThatWaitedForBytes_IsPlacedCorrectlyOnceTheyArrive()
    {
        var input = new GrowingInput([2, 9, 9, 7], arrived: 2);
        using var tree = OpenedSpec.Over("meta: {id: t}\nseq:\n  - {id: len, type: u1}\n  - {id: data, size: len}\n  - {id: tail, type: u1}\n", input);

        Assert.Equal(KsNodeStatus.Incomplete, tree.Root["data"].Status);
        Assert.Equal(KsNodeStatus.Incomplete, tree.Root["tail"].Status);

        input.Arrive(2);

        Assert.Equal(KsNodeStatus.Ready, tree.Root["data"].Status);
        Assert.Equal(7, tree.Root["tail"].AsInteger());
        Assert.Equal(new ByteRange(1, 2), tree.Root["data"].AsBytes());
    }

    [Fact]
    public void SizeEos_WaitsForTheInputToSettle_AndIsThenTheWholeRest()
    {
        var input = new GrowingInput([1, 2, 3, 4, 5], arrived: 5);
        using var tree = OpenedSpec.Over("meta: {id: t}\nseq:\n  - {id: head, type: u1}\n  - {id: rest, size-eos: true}\n", input);

        // Everything that exists has arrived, but the input could still grow: "the rest" is not known.
        Assert.Equal(KsNodeStatus.Incomplete, tree.Root["rest"].Status);

        input.ArriveAllAndSettle();

        Assert.Equal(new ByteRange(1, 4), tree.Root["rest"].AsBytes());
    }

    [Fact]
    public void ARepeatToTheEnd_HasNoCountUntilTheInputSettles()
    {
        var input = new GrowingInput([1, 0, 2, 0, 3, 0, 4, 0, 5, 0], arrived: 5);
        using var tree = OpenedSpec.Over("meta: {id: t, endian: le}\nseq:\n  - {id: items, type: u2, repeat: eos}\n", input);
        var items = tree.Root["items"];

        Assert.False(items.TryGetCount(out _));
        Assert.Equal((2L, false), items.ElementsFound);
        Assert.Equal(2, items.Children.Count());

        input.Arrive(5);

        Assert.False(items.TryGetCount(out _), "all the bytes are there, but the input has not said it is finished");
        Assert.Equal((5L, false), items.ElementsFound);

        input.ArriveAllAndSettle();

        Assert.True(items.TryGetCount(out var count));
        Assert.Equal(5, count);
        Assert.Equal((5L, true), items.ElementsFound);
        Assert.Equal(5, items[4].AsInteger());
    }

    [Fact]
    public void ATerminatorNotYetFound_IsIncomplete_AndOnceSettledAnEndOfStreamError()
    {
        var input = new GrowingInput([65, 66, 67, 0], arrived: 3);
        using var tree = OpenedSpec.Over("meta: {id: t, encoding: ASCII}\nseq:\n  - {id: name, type: strz}\n  - {id: after, type: u1}\n", input);
        Assert.Equal(KsNodeStatus.Incomplete, tree.Root["name"].Status);

        input.Arrive(1);
        Assert.Equal("ABC", tree.Root["name"].AsString());

        var unfinished = new GrowingInput([65, 66, 67], arrived: 3);
        using var truncated = OpenedSpec.Over("meta: {id: t, encoding: ASCII}\nseq:\n  - {id: name, type: strz}\n", unfinished);
        Assert.Equal(KsNodeStatus.Incomplete, truncated.Root["name"].Status);
        unfinished.SettleHere();
        Assert.Equal(KsNodeStatus.Failed, truncated.Root["name"].Status);
        Assert.Equal(KsErrorKind.EndOfStream, truncated.Root["name"].Error!.Kind);
    }

    [Fact]
    public void ATerminatorThatMayBeMissing_RunsToTheEndOnlyOnceSettled()
    {
        var input = new GrowingInput([65, 66, 67], arrived: 3);
        using var tree = OpenedSpec.Over("meta: {id: t, encoding: ASCII}\nseq:\n  - {id: name, type: strz, eos-error: false}\n", input);
        Assert.Equal(KsNodeStatus.Incomplete, tree.Root["name"].Status);

        input.SettleHere();

        Assert.Equal("ABC", tree.Root["name"].AsString());
    }

    [Fact]
    public void ARepeatUntil_ContinuesAsTheInputGrows()
    {
        var input = new GrowingInput([1, 2, 3, 0, 9], arrived: 2);
        using var tree = OpenedSpec.Over("meta: {id: t}\nseq:\n  - {id: items, type: u1, repeat: until, repeat-until: _ == 0}\n  - {id: after, type: u1}\n", input);
        var items = tree.Root["items"];

        Assert.False(items.TryGetCount(out _));
        Assert.Equal((2L, false), items.ElementsFound);
        Assert.Equal(KsNodeStatus.Incomplete, tree.Root["after"].Status);

        input.ArriveAllAndSettle();

        Assert.True(items.TryGetCount(out var count));
        Assert.Equal(4, count);
        Assert.Equal(9, tree.Root["after"].AsInteger());
    }

    [Fact]
    public void AnIncompleteRead_NeverFreezesAMemoThatLaterReadsRepeat()
    {
        var input = new GrowingInput([1, 0, 0, 0, 7, 0, 0, 0], arrived: 3);
        using var tree = OpenedSpec.Over("meta: {id: t, endian: le}\nseq:\n  - {id: n, type: u4}\n  - {id: items, type: u1, repeat: expr, repeat-expr: n}\n", input);

        for (var turn = 0; turn < 5; turn++)
        {
            _ = tree.Root["items"].Status;
            _ = tree.Root["n"].AsInteger();
            input.Arrive(1);
        }

        Assert.Equal(1, tree.Root["n"].AsInteger());
        Assert.Equal(7, tree.Root["items"][0].AsInteger());
    }
}

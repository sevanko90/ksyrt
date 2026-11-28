using Ksyrt.Budgets;
using Ksyrt.Expressions;
using Ksyrt.Input;
using Ksyrt.Specs;
using Ksyrt.Streams;
using Ksyrt.Tests.Support;
using Ksyrt.Tree;

namespace Ksyrt.Tests.Tree;

/// <summary>The public tree: what a node says about itself, its identity, and that nothing about it throws.</summary>
public class NodeTests
{
    private const string Spec = """
        meta: {id: demo, endian: be}
        seq:
          - id: version
            type: u1
            doc: The format's version.
            -note: a host's own key
          - id: items
            type: item
            repeat: expr
            repeat-expr: 2
        instances:
          total: {value: 'items[0].n + items[1].n'}
        types:
          item:
            seq:
              - {id: n, type: u2}
        """;

    [Fact]
    public void ANodeSaysWhatItIs()
    {
        using var tree = OpenedSpec.Over(Spec, 3, 0, 5, 0, 6);
        var version = tree.Root["version"];

        Assert.Equal("version", version.Name);
        Assert.Equal(KsNodeKind.Scalar, version.Kind);
        Assert.Equal("u1", version.TypeText);
        Assert.Equal("The format's version.", version.Doc);
        Assert.Equal("-note", Assert.Single(version.ExtensionKeys).Key.Text);
        Assert.Equal(new KsRange(0, 1, 0, 8), version.Range);
        Assert.Equal(KsNodeKind.Object, tree.Root.Kind);
        Assert.Equal("demo", tree.Root.Name);
        Assert.Equal(-1, version.Index);
        Assert.Equal(1, tree.Root["items"][1].Index);
    }

    [Fact]
    public void ANodeHasAnIdentityThatIsItsPath_AndTwoWaysToTheSameNodeAreEqual()
    {
        using var tree = OpenedSpec.Over(Spec, 3, 0, 5, 0, 6);

        var viaName = tree.Root["items"][1]["n"];
        var viaChildren = tree.Root.Children.ElementAt(1).Children.ElementAt(1).Children.First();

        Assert.Equal("/items/1/n", viaName.Path);
        Assert.Equal(viaName, viaChildren);
        Assert.True(viaName == viaChildren);
        Assert.Equal(viaName.GetHashCode(), viaChildren.GetHashCode());
        Assert.NotEqual(viaName, tree.Root["items"][0]["n"]);
        Assert.Equal(string.Empty, tree.Root.Path);
    }

    [Fact]
    public void TwoTreesOverTheSameSpec_AgreeOnPathsButNotOnIdentity()
    {
        var spec = OpenedSpec.Load(Spec);
        using var first = spec.Open(new MemoryInput(new byte[] { 1, 0, 2, 0, 3 }));
        using var second = spec.Open(new MemoryInput(new byte[] { 1, 0, 2, 0, 3 }));

        Assert.Equal(first.Root["items"][1]["n"].Path, second.Root["items"][1]["n"].Path);
        Assert.NotEqual(first.Root["items"][1]["n"], second.Root["items"][1]["n"]);
    }

    [Fact]
    public void AMissingChild_IsAFailedNode_NotAnException()
    {
        using var tree = OpenedSpec.Over(Spec, 3, 0, 5, 0, 6);

        var missing = tree.Root["nothing"];

        Assert.True(missing.IsValid);
        Assert.Equal(KsNodeStatus.Failed, missing.Status);
        Assert.Equal(KsErrorKind.Spec, missing.Error!.Kind);
        Assert.Equal(0, missing.AsInteger());
        Assert.Null(missing.AsString());
        Assert.Equal(KsNodeStatus.Failed, missing["deeper"].Status);
        Assert.Empty(missing.Children);
        Assert.Equal(KsNodeStatus.Failed, tree.Root[99].Status);
        Assert.Equal(KsNodeStatus.Failed, tree.Root["version"]["x"].Status);
    }

    [Fact]
    public void ADefaultNode_IsNotANode_AndEverythingAboutItIsSafe()
    {
        var node = default(KsNode);

        Assert.False(node.IsValid);
        Assert.Equal(KsNodeStatus.Failed, node.Status);
        Assert.Equal(0, node.AsInteger());
        Assert.Equal(KsRange.None, node.Range);
        Assert.Empty(node.Children);
        Assert.False(node["x"].IsValid);
        Assert.Equal(node, default(KsNode));
    }

    [Fact]
    public void ADisposedTree_AnswersThatItWasDisposed()
    {
        var tree = OpenedSpec.Over(Spec, 3, 0, 5, 0, 6);
        var version = tree.Root["version"];
        Assert.Equal(3, version.AsInteger());

        tree.Dispose();
        tree.Dispose();

        Assert.Equal(KsNodeStatus.Failed, version.Status);
        Assert.Equal(KsErrorKind.Disposed, version.Error!.Kind);
        Assert.Equal(0, version.AsInteger());
        Assert.Empty(tree.Root.Children);
        Assert.False(version.Range.HasPlace);
    }

    [Fact]
    public void TheTreeDoesNotReleaseTheInput()
    {
        var input = new ReleaseCountingInput(new MemoryInput(new byte[] { 1, 2, 3 }));
        var tree = OpenedSpec.Load(Spec).Open(input);
        _ = tree.Root["version"].AsInteger();

        tree.Dispose();

        Assert.Equal(0, input.Releases);
    }

    [Fact]
    public void ReadValue_GivesTheObjectOrTheArrayItself()
    {
        using var tree = OpenedSpec.Over(Spec, 3, 0, 5, 0, 6);

        Assert.Equal(KsValueKind.Array, tree.Root["items"].ReadValue().Result.Kind);
        Assert.Equal(KsValueKind.Object, tree.Root["items"][0].ReadValue().Result.Kind);
        Assert.Equal(11, tree.Root["total"].AsInteger());
    }

    [Fact]
    public void AnArraysChildren_StopWhereTheWalkCannotGo()
    {
        using var tree = OpenedSpec.Over("meta: {id: t}\nseq:\n  - {id: n, type: u1, repeat: expr, repeat-expr: 5}\n", 1, 2, 3);

        var children = tree.Root["n"].Children.ToList();

        // Two elements read, and the third the walk fails on is shown as failed, last.
        Assert.Equal(4, children.Count);
        Assert.Equal(KsNodeStatus.Failed, children[3].Status);
        Assert.Equal(KsNodeStatus.Ready, children[2].Status);
    }

    [Fact]
    public void ManyThreadsAskingTheSameThings_GetTheSameAnswers()
    {
        const string Records = """
            meta: {id: t, endian: le}
            seq:
              - {id: items, type: rec, repeat: eos}
            types:
              rec:
                seq:
                  - {id: len, type: u1}
                  - {id: body, size: len}
                  - {id: tag, type: u2}
            """;
        var bytes = new List<byte>();
        for (var i = 0; i < 3000; i++)
        {
            bytes.Add((byte)(i % 7));
            bytes.AddRange(Enumerable.Repeat((byte)i, i % 7));
            bytes.AddRange(BitConverter.GetBytes((ushort)i));
        }

        var spec = OpenedSpec.Load(Records);
        using var tree = spec.Open(new MemoryInput(bytes.ToArray()));
        var counts = new long[8];

        Parallel.For(0, 8, new ParallelOptions { MaxDegreeOfParallelism = 8 }, worker =>
        {
            var items = tree.Root["items"];
            if (worker % 2 == 0)
            {
                items.TryGetCount(out counts[worker]);
            }

            for (var i = 2999 - worker; i >= 0; i -= 97)
            {
                Assert.Equal((ushort)i, (ushort)items[i]["tag"].AsInteger());
            }

            items.TryGetCount(out counts[worker]);
        });

        Assert.All(counts, count => Assert.Equal(3000, count));
        Assert.Equal(3000, tree.Root["items"].Children.Count());
    }

    private sealed class ReleaseCountingInput(IBinaryInput inner) : IBinaryInput
    {
        public int Releases { get; private set; }

        public long AvailableLength => inner.AvailableLength;

        public bool LengthSettled => inner.LengthSettled;

        public ReadOnlySpan<byte> GetContiguousSpan(long offset, int maxLength) => inner.GetContiguousSpan(offset, maxLength);

        public int CopyTo(long offset, Span<byte> destination) => inner.CopyTo(offset, destination);

        public void Release() => this.Releases++;
    }
}

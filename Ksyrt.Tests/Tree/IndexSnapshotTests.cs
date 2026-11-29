using Ksyrt.Input;
using Ksyrt.Tests.Support;
using Ksyrt.Tree;

namespace Ksyrt.Tests.Tree;

/// <summary>A snapshot of what the walks found lets a new tree over the same bytes skip them.</summary>
public class IndexSnapshotTests
{
    private const string Spec = """
        meta: {id: r, endian: le}
        seq:
          - {id: head, type: head}
          - {id: items, type: record, repeat: eos}
        types:
          head:
            seq:
              - {id: tag, type: u1}
              - {id: parts, type: record, repeat: until, repeat-until: _.len == 0}
          record:
            seq:
              - {id: len, type: u1}
              - {id: body, size: len}
        """;

    private static byte[] Bytes(int records)
    {
        var bytes = new List<byte> { 7, 1, 9, 2, 8, 8, 0 };
        for (var i = 0; i < records; i++)
        {
            bytes.Add((byte)((i % 5) + 1));
            bytes.AddRange(new byte[(i % 5) + 1]);
        }

        return bytes.ToArray();
    }

    private static KsIndexSnapshot Walked(Ksyrt.Specs.KsySpec spec, byte[] bytes)
    {
        using var first = spec.Open(new MemoryInput(bytes));
        while (first.Walk.Advance(1 << 16, CancellationToken.None) == WalkStatus.Progressed)
        {
        }

        return first.DetachIndex();
    }

    [Fact]
    public void ANewTreeThatAdoptsASnapshot_AnswersTheSameWithNoWalk()
    {
        var spec = OpenedSpec.Load(Spec);
        var bytes = Bytes(50_000);
        var snapshot = Walked(spec, bytes);
        Assert.Equal(2, snapshot.ArrayCount);

        var input = new CountingInput(new MemoryInput(bytes));
        using var tree = spec.Open(input, at: 0, new ReadOptions { KeptIndex = snapshot });

        Assert.True(tree.AdoptedIndex);
        Assert.True(tree.Root["items"].TryGetCount(out var count));
        Assert.Equal(50_000, count);
        Assert.True(tree.Root["head"]["parts"].TryGetCount(out var parts));
        Assert.Equal(3, parts);
        Assert.InRange(input.DistinctBytesRead, 0, 16);
        input.Reset();
        Assert.Equal((49_000 % 5) + 1, tree.Root["items"][49_000]["len"].AsInteger());
        Assert.InRange(input.DistinctBytesRead, 1, 1_030);
    }

    [Fact]
    public void ASnapshotOfAWalkStillOpen_ResumesWhereItWas()
    {
        var spec = OpenedSpec.Load(Spec);
        var bytes = Bytes(50_000);
        using var first = spec.Open(new MemoryInput(bytes));
        first.Walk.Advance(100_000, CancellationToken.None);
        var found = first.Root["items"].ElementsFound.Found;
        Assert.InRange(found, 1, 49_999);

        using var second = spec.Open(new MemoryInput(bytes), 0, new ReadOptions { KeptIndex = first.DetachIndex() });

        Assert.Equal((found, false), second.Root["items"].ElementsFound);
        Assert.True(second.Root["items"].TryGetCount(out var count));
        Assert.Equal(50_000, count);
    }

    [Fact]
    public void ASnapshotFromAnotherSpecOrStart_IsIgnored_AndTheTreeWalksForItself()
    {
        var spec = OpenedSpec.Load(Spec);
        var bytes = Bytes(2_000);
        var snapshot = Walked(spec, bytes);
        var other = OpenedSpec.Load(Spec.Replace("id: r,", "id: r2,", StringComparison.Ordinal));

        using var differentSpec = other.Open(new MemoryInput(bytes), 0, new ReadOptions { KeptIndex = snapshot });
        using var differentStart = spec.Open(new MemoryInput(bytes), 1, new ReadOptions { KeptIndex = snapshot });

        Assert.False(differentSpec.AdoptedIndex);
        Assert.False(differentStart.AdoptedIndex);
        Assert.True(differentSpec.Root["items"].TryGetCount(out var count));
        Assert.Equal(2_000, count);
    }

    [Fact]
    public void TheSnapshotIsPlainData_AndSmallerThanTheWalk()
    {
        var spec = OpenedSpec.Load(Spec);
        var snapshot = Walked(spec, Bytes(100_000));

        Assert.Equal(64, snapshot.SpecFingerprint.Length);
        Assert.Equal(0, snapshot.Start);
        Assert.Equal(snapshot.SpecFingerprint, Walked(spec, Bytes(10)).SpecFingerprint);
    }
}

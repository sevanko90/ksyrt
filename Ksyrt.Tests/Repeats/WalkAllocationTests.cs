using Ksyrt.Input;
using Ksyrt.Specs;
using Ksyrt.Tests.Support;
using Ksyrt.Tree;

namespace Ksyrt.Tests.Repeats;

/// <summary>
/// A walk's cost is what a host pays for every megabyte of a big input, so what it allocates is
/// measured, not trusted: <see cref="GC.GetAllocatedBytesForCurrentThread"/> around the walk of a
/// million elements.
/// </summary>
public class WalkAllocationTests
{
    private const int Elements = 1_000_000;

    private const long BytesPerElementLimit = 64;

    private const string LengthPrefixed = """
        meta: {id: r, endian: le}
        seq:
          - {id: items, type: record, repeat: eos}
        types:
          record:
            seq:
              - {id: len, type: u1}
              - {id: body, size: len}
        """;

    private static byte[] LengthPrefixedRecords(int count)
    {
        var bytes = new List<byte>(count * 5);
        for (var i = 0; i < count; i++)
        {
            var length = i % 8;
            bytes.Add((byte)length);
            bytes.AddRange(new byte[length]);
        }

        return bytes.ToArray();
    }

    [Fact]
    public void WalkingAMillionLengthPrefixedRecords_AllocatesUnderSixtyFourBytesAnElement()
    {
        var spec = OpenedSpec.Load(LengthPrefixed);
        var input = new MemoryInput(LengthPrefixedRecords(Elements));
        using (var warmUp = spec.Open(new MemoryInput(LengthPrefixedRecords(2_000))))
        {
            Assert.True(warmUp.Root["items"].TryGetCount(out _));
        }

        using var tree = spec.Open(input);
        var items = tree.Root["items"];
        Assert.Equal(KsNodeKind.Array, items.Kind);

        var before = GC.GetAllocatedBytesForCurrentThread();
        var found = items.TryGetCount(out var count);
        var allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.True(found);
        Assert.Equal(Elements, count);
        Assert.True(allocated < BytesPerElementLimit * Elements, $"the walk allocated {allocated / (double)Elements:F1} bytes an element");
    }

    [Fact]
    public void WalkingAMillionTerminatedStrings_AllocatesUnderSixtyFourBytesAnElement()
    {
        var spec = OpenedSpec.Load("meta: {id: t, encoding: ASCII}\nseq:\n  - {id: names, type: strz, repeat: eos}\n");
        var bytes = new byte[Elements * 4];
        for (var i = 0; i < Elements; i++)
        {
            bytes[i * 4] = (byte)'a';
            bytes[(i * 4) + 1] = (byte)'b';
            bytes[(i * 4) + 2] = (byte)'c';
        }

        using var tree = spec.Open(new MemoryInput(bytes));
        var names = tree.Root["names"];
        Assert.Equal(KsNodeKind.Array, names.Kind);

        var before = GC.GetAllocatedBytesForCurrentThread();
        var found = names.TryGetCount(out var count);
        var allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.True(found);
        Assert.Equal(Elements, count);
        Assert.True(allocated < BytesPerElementLimit * Elements, $"the walk allocated {allocated / (double)Elements:F1} bytes an element");
    }
}

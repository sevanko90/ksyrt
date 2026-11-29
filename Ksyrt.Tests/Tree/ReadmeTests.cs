using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Threading;
using Ksyrt.Budgets;
using Ksyrt.Input;
using Ksyrt.Processing;
using Ksyrt.Specs;
using Ksyrt.Storage;
using Ksyrt.Streams;
using Ksyrt.Tests.Support;
using Ksyrt.Tree;
using Xunit;

namespace Ksyrt.Tests.Tree;

/// <summary>The README's examples, as written there, so the README cannot drift from the API.</summary>
public class ReadmeTests
{
    private const string SizedBlob = "meta:\n  id: sized_blob\n  endian: be\nseq:\n  - id: version\n    type: u1\n  - id: data_size\n    type: b24\n  - id: data\n    size: data_size\n";

    [Fact]
    public void TheQuickStart_ReadsTheFormat_AndAShortFileFailsOnlyItsData()
    {
        var folder = Directory.CreateTempSubdirectory("ksyrt-readme").FullName;
        try
        {
            File.WriteAllText(Path.Combine(folder, "sized_blob.ksy"), SizedBlob);
            File.WriteAllBytes(Path.Combine(folder, "big.bin"), [2, 0, 0, 3, 0xAA, 0xBB, 0xCC]);
            File.WriteAllBytes(Path.Combine(folder, "short.bin"), [2, 0, 0, 9, 0xAA]);

            var spec = KsySpec.Load(File.ReadAllText(Path.Combine(folder, "sized_blob.ksy")));
            using (var file = new MappedInputSource(Path.Combine(folder, "big.bin")))
            using (var tree = spec.Open(file))
            {
                long version = tree.Root["version"].AsInteger();
                ByteRange data = tree.Root["data"].AsBytes();

                Assert.Equal(2, version);
                Assert.Equal(new ByteRange(4, 3), data);
                Assert.NotEqual(KsNodeStatus.Failed, tree.Root["data"].Status);
            }

            using (var file = new MappedInputSource(Path.Combine(folder, "short.bin")))
            using (var tree = spec.Open(file))
            {
                var node = tree.Root["data"];
                Assert.Equal(KsNodeStatus.Failed, node.Status);
                Assert.NotNull(node.Error);
                Assert.Equal(2, tree.Root["version"].AsInteger());
            }
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public void TheUsageExample_ReadsTheSameFormatAGigabyteIn_TouchingOnlyTheBytesOfIt()
    {
        const long Gigabyte = 1L << 30;
        var blob = new byte[] { 7, 0, 0, 3, 0xAA, 0xBB, 0xCC };
        var path = Path.Combine(Path.GetTempPath(), "ksyrt-sparse-" + Guid.NewGuid().ToString("N") + ".bin");
        try
        {
            // A sparse file: the gap between the two copies is never written. On Windows NTFS would
            // otherwise write the whole gigabyte as zeros when the second copy goes in.
            using (var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write))
            {
                SparseFiles.Mark(stream);
                stream.Write(blob);
                stream.Position = Gigabyte;
                stream.Write(blob);
            }

            var spec = KsySpec.Load(SizedBlob);
            using var file = new MappedInputSource(path);
            Assert.Equal(Gigabyte + blob.Length, file.AvailableLength);

            var fromTheStart = new CountingInput(file);
            using (var tree = spec.Open(fromTheStart))
            {
                Assert.Equal(7, tree.Root["version"].AsInteger());
                Assert.Equal(3, tree.Root["data_size"].AsInteger());
                Assert.Equal(new ByteRange(4, 3), tree.Root["data"].AsBytes());
            }

            var gigabyteIn = new CountingInput(file);
            using (var tree = spec.Open(gigabyteIn, at: Gigabyte))
            {
                Assert.Equal(7, tree.Root["version"].AsInteger());
                Assert.Equal(3, tree.Root["data_size"].AsInteger());
                Assert.Equal(new ByteRange(Gigabyte + 4, 3), tree.Root["data"].AsBytes());
            }

            Assert.True(gigabyteIn.DistinctBytesRead <= 4, $"Reading the format a gigabyte in read {gigabyteIn.DistinctBytesRead} bytes.");
            Assert.All(gigabyteIn.Reads, read => Assert.True(read.Offset >= Gigabyte, $"A read at {read.Offset} is before the format."));
            Assert.True(fromTheStart.DistinctBytesRead <= 4);
        }
        finally
        {
            File.Delete(path);
        }
    }

    private const string Archive = "meta:\n  id: archive\n  endian: le\n  encoding: UTF-8\nseq:\n  - id: magic\n    contents: ARC1\n  - id: num_files\n    type: u2\n  - id: files\n    type: file_entry\n    repeat: expr\n    repeat-expr: num_files\ntypes:\n  file_entry:\n    seq:\n      - id: name_len\n        type: u1\n      - id: name\n        type: str\n        size: name_len\n      - id: body_size\n        type: u4\n      - id: body\n        size: body_size\n";

    private const int BodySize = 1000;

    /// <summary>An archive of <paramref name="count"/> entries named <c>f0</c>, <c>f1</c>..., each with a body of <see cref="BodySize"/> bytes.</summary>
    private static byte[] ArchiveOf(int count)
    {
        var bytes = new List<byte>(Encoding.ASCII.GetBytes("ARC1")) { (byte)count, (byte)(count >> 8) };
        for (var i = 0; i < count; i++)
        {
            var name = Encoding.UTF8.GetBytes($"f{i}");
            bytes.Add((byte)name.Length);
            bytes.AddRange(name);
            bytes.AddRange(BitConverter.GetBytes(BodySize));
            bytes.AddRange(new byte[BodySize]);
        }

        return bytes.ToArray();
    }

    [Fact]
    public void TheNestedExample_ReadsEveryEntry_AndEntry500WithoutReadingABody()
    {
        var spec = KsySpec.Load(Archive);
        var file = new CountingInput(new MemoryInput(ArchiveOf(600)));
        using var tree = spec.Open(file);

        var lines = new List<string>();
        foreach (var entry in tree.Root["files"].Children)
        {
            lines.Add($"{entry["name"].AsString()}: {entry["body_size"].AsInteger()} bytes");
        }

        Assert.Equal(600, lines.Count);
        Assert.Equal("f599: 1000 bytes", lines[599]);

        using var fresh = spec.Open(file = new CountingInput(new MemoryInput(ArchiveOf(600))));
        string? name = fresh.Root["files"][500]["name"].AsString();

        Assert.Equal("f500", name);
        Assert.True(file.DistinctBytesRead < 600 * 16, $"read {file.DistinctBytesRead} bytes: more than the headers");
    }

    [Fact]
    public void TheBrowsingExample_DrawsEveryNode_PendingUnderASmallBudget_ThenSettled()
    {
        var spec = KsySpec.Load(Archive);
        using var tree = spec.Open(new MemoryInput(ArchiveOf(3)));
        var output = new StringBuilder();

        var budget = new KsBudget(bytesRead: 1 << 20, steps: 50_000);
        var root = tree.Root.Budgeted(budget);

        void Draw(KsNode node, int depth)
        {
            KsRange range = node.Range;
            string shown = node.Status switch
            {
                KsNodeStatus.Ready when node.Kind is KsNodeKind.Object or KsNodeKind.Array => "",
                KsNodeStatus.Ready => node.EnumName ?? node.ReadValue().Result.ToString(),
                KsNodeStatus.Failed => $"error: {node.Error!.Message}",
                var other => other.ToString(),
            };
            output.AppendLine($"{new string(' ', depth * 2)}{node.Name} : {node.TypeText} @{range.Offset} {shown}");

            foreach (var child in node.Children)
            {
                Draw(child, depth + 1);
            }
        }

        budget.Refill();
        Draw(root, 0);

        var drawn = output.ToString();
        Assert.Contains("num_files : u2 @4 3", drawn, StringComparison.Ordinal);
        Assert.Contains("name : str @7 \"f0\"", drawn, StringComparison.Ordinal);
        Assert.Equal("/files/2/name", tree.Root["files"][2]["name"].Path);

        // A budget too small for the walk leaves an element far in pending, and Settle finishes it.
        using var big = spec.Open(new MemoryInput(ArchiveOf(600)));
        var small = new KsBudget(bytesRead: 1 << 20, steps: 10);
        Assert.Equal(KsNodeStatus.Pending, big.Root.Budgeted(small)["files"][500]["name"].Status);
        Assert.Equal(SettleStatus.Done, big.Settle(big.Root["files"], CancellationToken.None));
        small.Refill();
        Assert.Equal("f500", big.Root.Budgeted(small)["files"][500]["name"].AsString());

        // From the caret to a node: byte 10 is in the first entry's body_size.
        Assert.Equal("/files/0/body_size", tree.Locate(10, budget).Deepest.Path);
    }

    [Fact]
    public void ABudgetRefilledEachFrame_CarriesTheSameNodeOn_ToTheUnbudgetedAnswer()
    {
        var spec = KsySpec.Load(Archive);
        using var tree = spec.Open(new MemoryInput(ArchiveOf(600)));
        var budget = new KsBudget(bytesRead: 1 << 20, steps: 50);
        var root = tree.Root.Budgeted(budget);
        var row = root["files"][500]["name"];

        var frames = 0;
        while (row.Status == KsNodeStatus.Pending)
        {
            Assert.True(++frames < 10_000, "the refills never finished the query");
            Assert.Equal(KsNodeStatus.Pending, root["files"][550]["name"].Status);   // spent: the rest of the frame is pending too
            budget.Refill();
        }

        Assert.True(frames > 1, "the budget never stopped the query");
        Assert.Equal("f500", row.AsString());
    }

    [Fact]
    public async System.Threading.Tasks.Task ASettleOnAnotherThread_FinishesWhatTheUiThreadFoundPending()
    {
        var spec = KsySpec.Load(Archive);
        using var tree = spec.Open(new MemoryInput(ArchiveOf(600)));
        var budget = new KsBudget(bytesRead: 1 << 20, steps: 10);
        var row = tree.Root.Budgeted(budget)["files"][599]["name"];
        Assert.Equal(KsNodeStatus.Pending, row.Status);

        var settled = System.Threading.Tasks.Task.Run(() => tree.Settle(row, CancellationToken.None));
        for (var i = 0; i < 100; i++)
        {
            budget.Refill();
            _ = tree.Root.Budgeted(budget)["files"][(i * 7) % 600]["name"].Status;     // the UI keeps reading meanwhile
        }

        Assert.Equal(SettleStatus.Done, await settled);
        budget.Refill();
        Assert.Equal("f599", row.AsString());
    }

    [Fact]
    public void TheCustomProcessor_DecodesWithItsKey_AndAnUnregisteredOneFailsItsNode()
    {
        var spec = KsySpec.Load("meta: {id: t}\nseq:\n  - {id: key, type: u1}\n  - id: body\n    size: 3\n    process: my_cipher(key)\n");
        var file = new MemoryInput(new byte[] { 0x0F, 0x0F ^ 0 ^ 'a', 0x0F ^ 1 ^ 'b', 0x0F ^ 2 ^ 'c' });

        var processors = new KsProcessorRegistry()
            .AddTransform("my_cipher", arguments => new MyCipher((byte)arguments[0].AsInt128()));

        using (var tree = spec.Open(file, new ReadOptions { Processors = processors }))
        {
            var range = tree.Root["body"].AsBytes();
            Assert.Equal(3, range.Length);
            Assert.Equal("abc", DecodedText(tree));
        }

        using (var tree = spec.Open(file))
        {
            Assert.Equal(KsNodeStatus.Failed, tree.Root["body"].Status);
            Assert.Contains("my_cipher", tree.Root["body"].Error!.Message, StringComparison.Ordinal);
            Assert.Equal(0x0F, tree.Root["key"].AsInteger());
        }
    }

    private static string DecodedText(KsTree tree)
    {
        var value = tree.Root["body"].ReadValue().Result;
        Assert.True(value.TryGetByteRange(out var input, out var range));
        Span<byte> bytes = stackalloc byte[(int)range.Length];
        input!.CopyTo(range.Offset, bytes);
        return System.Text.Encoding.ASCII.GetString(bytes);
    }

    private sealed class MyCipher(byte key) : IKsByteTransform
    {
        public void Decode(ReadOnlySpan<byte> encoded, long index, Span<byte> decoded)
        {
            for (var i = 0; i < encoded.Length; i++)
            {
                decoded[i] = (byte)(encoded[i] ^ key ^ (byte)(index + i));
            }
        }
    }
}

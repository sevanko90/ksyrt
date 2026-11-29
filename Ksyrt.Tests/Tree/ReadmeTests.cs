using System;
using System.IO;
using Ksyrt.Input;
using Ksyrt.Processing;
using Ksyrt.Specs;
using Ksyrt.Storage;
using Ksyrt.Streams;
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

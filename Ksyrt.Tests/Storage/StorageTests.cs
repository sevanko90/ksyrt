using Ksyrt.Input;
using Ksyrt.Processing;
using Ksyrt.Specs;
using Ksyrt.Storage;
using Ksyrt.Tests.Support;
using Ksyrt.Tree;

namespace Ksyrt.Tests.Storage;

public sealed class StorageTests : IDisposable
{
    private readonly string folder = Directory.CreateTempSubdirectory("ksyrt-storage-").FullName;

    public void Dispose() => Directory.Delete(this.folder, recursive: true);

    private string Write(string name, byte[] bytes)
    {
        var path = Path.Combine(this.folder, name);
        File.WriteAllBytes(path, bytes);
        return path;
    }

    [Fact]
    public void AMappedInputOverAFileOf4097Bytes_Reports4097_NotThePageRoundedCapacity()
    {
        var bytes = new byte[4097];
        bytes[^1] = 0x7F;
        using var input = new MappedInputSource(this.Write("page.bin", bytes));

        Assert.Equal(4097, input.AvailableLength);
        Assert.True(input.LengthSettled);
        Assert.Equal(0x7F, input.GetContiguousSpan(4096, 100)[0]);
        Assert.Equal(1, input.GetContiguousSpan(4096, 100).Length);
        Assert.True(input.GetContiguousSpan(4097, 1).IsEmpty);
    }

    [Fact]
    public void AMappedInput_ServesWholeSpans_AndCopies()
    {
        var bytes = Enumerable.Range(0, 10_000).Select(i => (byte)i).ToArray();
        using var input = new MappedInputSource(this.Write("many.bin", bytes));

        Assert.Equal(10_000, input.GetContiguousSpan(0, int.MaxValue).Length);
        var copy = new byte[50];
        Assert.Equal(50, input.CopyTo(9_900, copy));
        Assert.Equal(bytes[9_900..9_950], copy);
        Assert.Equal(40, input.CopyTo(9_960, new byte[100]));
    }

    [Fact]
    public void AMappedInputOverAnEmptyFile_IsEmpty()
    {
        using var input = new MappedInputSource(this.Write("empty.bin", []));

        Assert.Equal(0, input.AvailableLength);
        Assert.True(input.GetContiguousSpan(0, 10).IsEmpty);
    }

    [Fact]
    public void AMappedInput_ReadsAFormat()
    {
        using var input = new MappedInputSource(this.Write("fmt.bin", [3, 0, 0, 0, 9]));
        var spec = KsySpec.Load("meta: {id: t, endian: le}\nseq:\n  - {id: n, type: u4}\n  - {id: b, type: u1}\n");
        using var tree = spec.Open(input);

        Assert.Equal(3, tree.Root["n"].AsInteger());
        Assert.Equal(9, tree.Root["b"].AsInteger());
    }

    [Fact]
    public void ASpillStoreThatNeverReceivesASpill_CreatesNoFile()
    {
        using (var store = new TempFileSpillStore(this.folder))
        {
            Assert.Empty(Directory.GetFiles(this.folder));
        }

        Assert.Empty(Directory.GetFiles(this.folder));
    }

    [Fact]
    public void ASpillBuffer_IsUnsettledAndEmptyUntilSealed_ThenReadsWhatWasAppended()
    {
        using var store = new TempFileSpillStore(this.folder);
        var buffer = store.Open(100)!;

        buffer.Append([1, 2, 3]);
        buffer.Append([4, 5]);
        Assert.Equal(0, buffer.AvailableLength);
        Assert.False(buffer.LengthSettled);
        Assert.Single(Directory.GetFiles(this.folder));

        buffer.Seal();

        Assert.True(buffer.LengthSettled);
        Assert.Equal(5, buffer.AvailableLength);
        Assert.Equal(new byte[] { 1, 2, 3, 4, 5 }, buffer.GetContiguousSpan(0, 10).ToArray());
        buffer.Dispose();
        Assert.Empty(Directory.GetFiles(this.folder));
    }

    [Fact]
    public void TheFilesAreGone_OnceTheBuffersAndTheStoreAreDisposed()
    {
        var store = new TempFileSpillStore(this.folder);
        var first = store.Open(1)!;
        var second = store.Open(1)!;
        first.Append([1]);
        second.Append([2]);
        Assert.Equal(2, Directory.GetFiles(this.folder).Length);

        first.Dispose();
        Assert.Single(Directory.GetFiles(this.folder));

        store.Dispose();
        Assert.Empty(Directory.GetFiles(this.folder));
    }

    [Fact]
    public void AnEmptySealedBuffer_IsEmpty()
    {
        using var store = new TempFileSpillStore(this.folder);
        using var buffer = store.Open(0)!;

        buffer.Seal();

        Assert.Equal(0, buffer.AvailableLength);
        Assert.True(buffer.GetContiguousSpan(0, 1).IsEmpty);
    }

    [Fact]
    public void ADecodeThatSpills_UsesTheStoresFile_AndTheTreeDisposesIt()
    {
        var registry = new KsProcessorRegistry().AddDecoder("big", _ => new Repeating(300_000));
        var spec = KsySpec.Load("meta: {id: t}\nseq:\n  - {id: blob, size: 1, process: big}\n");
        using var store = new TempFileSpillStore(this.folder);
        var tree = spec.Open(new MemoryInput(new byte[] { 1 }), new ReadOptions { Processors = registry, SpillStore = store, DecodedMemoryCap = 1000, MaxDecodedRatio = 1_000_000 });

        var value = tree.Root["blob"].ReadValue();
        Assert.True(value.IsDone, value.ToString());
        Assert.True(value.Result.TryGetByteRange(out var decoded, out var range));
        Assert.Equal(300_000, range.Length);
        Assert.Equal(7, decoded!.GetContiguousSpan(299_999, 1)[0]);
        Assert.Single(Directory.GetFiles(this.folder));

        tree.Dispose();

        Assert.Empty(Directory.GetFiles(this.folder));
    }

    private sealed class Repeating(int length) : IKsDecoder
    {
        public void Decode(Stream encoded, IKsDecodedSink decoded, CancellationToken stopping)
        {
            var step = Enumerable.Repeat((byte)7, 1000).ToArray();
            for (var written = 0; written < length; written += step.Length)
            {
                if (!decoded.Write(step))
                {
                    return;
                }
            }
        }
    }

    [Fact]
    public void TheDirectoryResolver_FindsRelativeFromTheImportersFolder_AndAbsoluteFromTheSearchFolders()
    {
        Directory.CreateDirectory(Path.Combine(this.folder, "lib", "deeper"));
        File.WriteAllText(Path.Combine(this.folder, "lib", "a.ksy"), "meta: {id: a}\n");
        File.WriteAllText(Path.Combine(this.folder, "lib", "deeper", "b.ksy"), "meta: {id: b}\n");
        var resolver = new DirectoryImportResolver(Path.Combine(this.folder, "lib"));

        var absolute = resolver.Resolve("/deeper/b", null);
        var relative = resolver.Resolve("../a", absolute!.Identity);
        var fromRoot = resolver.Resolve("a", null);

        Assert.Equal(Path.Combine(this.folder, "lib", "deeper", "b.ksy"), absolute.Identity);
        Assert.Equal(Path.Combine(this.folder, "lib", "a.ksy"), relative!.Identity);
        Assert.Equal(relative.Identity, fromRoot!.Identity);
        Assert.Equal("meta: {id: a}\n", relative.Text);
        Assert.Null(resolver.Resolve("missing", null));
        Assert.Null(resolver.Resolve("/missing", null));
    }
}

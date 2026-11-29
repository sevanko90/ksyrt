using System.IO.Compression;
using BenchmarkDotNet.Attributes;
using Ksyrt.Input;
using Ksyrt.Processing;
using Ksyrt.Specs;
using Ksyrt.Tree;

namespace Ksyrt.Tests.Benchmarks;

/// <summary>
/// What processing costs per megabyte: reading a processed attribute's bytes through a xor view
/// (decoded a 64 KB block at a time, one array a block and nothing per read), and decoding a zlib
/// attribute once into pooled chunks.
/// </summary>
[MemoryDiagnoser]
public class ProcessingBenchmarks
{
    private KsySpec xored = null!;
    private KsySpec inflated = null!;
    private MemoryInput megabyteXored = null!;
    private MemoryInput megabyteDeflated = null!;
    private byte[] sink = null!;

    /// <summary>Builds the specs and the inputs once.</summary>
    [GlobalSetup]
    public void Prepare()
    {
        this.xored = KsySpec.Load("meta: {id: x}\nseq:\n  - {id: blob, size-eos: true, process: xor(0x5a)}\n");
        this.inflated = KsySpec.Load("meta: {id: z}\nseq:\n  - {id: blob, size-eos: true, process: zlib}\n");
        var plain = new byte[1 << 20];
        new Random(1).NextBytes(plain.AsSpan(0, 1 << 16));
        for (var i = 1 << 16; i < plain.Length; i++)
        {
            plain[i] = (byte)(i >> 4);
        }

        this.megabyteXored = new MemoryInput(plain);
        using var output = new MemoryStream();
        using (var zlib = new ZLibStream(output, CompressionLevel.Fastest, leaveOpen: true))
        {
            zlib.Write(plain);
        }

        this.megabyteDeflated = new MemoryInput(output.ToArray());
        this.sink = new byte[1 << 20];
    }

    /// <summary>Reading a megabyte xor'd attribute whole through its view.</summary>
    [Benchmark]
    public int ReadXorMegabyte()
    {
        using var tree = this.xored.Open(this.megabyteXored);
        tree.Root["blob"].ReadValue().Result.TryGetByteRange(out var decoded, out var range);
        return decoded!.CopyTo(range.Offset, this.sink);
    }

    /// <summary>Reading a megabyte through the view's spans, a block at a time.</summary>
    [Benchmark]
    public long ReadXorMegabyteBySpans()
    {
        using var tree = this.xored.Open(this.megabyteXored);
        tree.Root["blob"].ReadValue().Result.TryGetByteRange(out var decoded, out var range);
        long total = 0;
        for (long at = 0; at < range.Length;)
        {
            var span = decoded!.GetContiguousSpan(at, int.MaxValue);
            total += span[0];
            at += span.Length;
        }

        return total;
    }

    /// <summary>Decoding a zlib attribute of a megabyte once, and reading it back.</summary>
    [Benchmark]
    public int InflateMegabyte()
    {
        using var tree = this.inflated.Open(this.megabyteDeflated, new ReadOptions { MaxDecodedRatio = 100_000 });
        tree.Root["blob"].ReadValue().Result.TryGetByteRange(out var decoded, out var range);
        return decoded!.CopyTo(range.Offset, this.sink);
    }
}

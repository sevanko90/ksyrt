using System.Text.Json;
using BenchmarkDotNet.Attributes;
using Ksyrt.Dump;
using Ksyrt.Input;
using Ksyrt.Specs;
using Ksyrt.Storage;
using Ksyrt.Tests.Support;
using Ksyrt.Tree;

namespace Ksyrt.Tests.Benchmarks;

/// <summary>
/// What a host pays for a real format: a full dump of a gallery sample (open, walk everything, write JSON), and opening
/// the format's spec - load, open, first read - which it pays once per file type.
/// </summary>
[MemoryDiagnoser]
public class GalleryBenchmarks
{
    private KsySpec spec = null!;
    private byte[] bytes = null!;
    private string specText = null!;
    private SpecOptions options = null!;
    private MemoryStream output = null!;

    /// <summary>The gallery format to dump.</summary>
    [Params("zip", "png", "elf", "sqlite3", "ico")]
    public string Format { get; set; } = "zip";

    /// <summary>Loads the spec and reads the sample once.</summary>
    [GlobalSetup]
    public void Prepare()
    {
        this.spec = GalleryFormats.Load(this.Format);
        this.bytes = GalleryFormats.Samples.First(sample => sample.Format == this.Format).ReadBytes();
        var folder = Path.Combine(GalleryFormats.Root, "formats");
        var path = Path.Combine(folder, GalleryFormats.Specs[this.Format]);
        this.specText = File.ReadAllText(path);
        this.options = new SpecOptions { ImportResolver = new DirectoryImportResolver(Path.GetDirectoryName(path)!, folder) };
        this.output = new MemoryStream(1 << 20);
    }

    /// <summary>Opens the sample and writes its whole dump.</summary>
    [Benchmark]
    public long DumpTheSample()
    {
        using var tree = this.spec.Open(new MemoryInput(this.bytes));
        this.output.SetLength(0);
        using (var writer = new Utf8JsonWriter(this.output))
        {
            KsDump.Write(tree.Root, writer);
        }

        return this.output.Length;
    }

    /// <summary>Loads the spec from its text with its imports, opens it over the sample and reads the first attribute.</summary>
    [Benchmark]
    public long OpenTheSpecAndReadFirst()
    {
        var loaded = KsySpec.Load(this.specText, this.options);
        using var tree = loaded.Open(new MemoryInput(this.bytes));
        return tree.Root.Children.GetEnumerator().MoveNext() ? 1 : 0;
    }
}

/// <summary>
/// Finding what is at a byte of a 1 GB archive-shaped input: records of 64 KB each, headed by their length, so the walk to the
/// middle reads a header at a time and never a body. The input is made as it is read, so the gigabyte costs nothing.
/// </summary>
[MemoryDiagnoser]
public class LocateBenchmarks
{
    private const long Length = 1L << 30;
    private const int RecordSize = 1 << 16;

    private KsySpec spec = null!;
    private ArchiveShapedInput input = null!;

    /// <summary>Loads the spec and makes the input.</summary>
    [GlobalSetup]
    public void Prepare()
    {
        this.spec = KsySpec.Load("""
            meta: {id: archive, endian: le}
            seq:
              - {id: entries, type: entry, repeat: eos}
            types:
              entry:
                seq:
                  - {id: signature, type: u2}
                  - {id: len_body, type: u2}
                  - {id: name_length, type: u2}
                  - {id: body, size: len_body}
            """);
        this.input = new ArchiveShapedInput();
    }

    /// <summary>Opens the tree and locates the middle of the input: the record holding it, then the field.</summary>
    [Benchmark]
    public int LocateTheMiddleOfAGigabyte()
    {
        using var tree = this.spec.Open(this.input);
        return tree.Locate(Length / 2, null).Nodes.Count;
    }

    /// <summary>Records that each hold a length for their body (the rest of the 64 KB), made as they are read.</summary>
    private sealed class ArchiveShapedInput : IBinaryInput
    {
        private static readonly byte[] Header = [0x50, 0x4B, 0xFA, 0xFF, 0x05, 0x00];
        private static readonly byte[] Filler = new byte[RecordSize];

        public long AvailableLength => Length;

        public bool LengthSettled => true;

        public ReadOnlySpan<byte> GetContiguousSpan(long offset, int maxLength)
        {
            if (offset >= Length)
            {
                return ReadOnlySpan<byte>.Empty;
            }

            var within = (int)(offset % RecordSize);
            return within < Header.Length
                ? Header.AsSpan(within, Math.Min(maxLength, Header.Length - within))
                : Filler.AsSpan(0, Math.Min(maxLength, RecordSize - within));
        }

        public int CopyTo(long offset, Span<byte> destination)
        {
            var copied = 0;
            while (copied < destination.Length)
            {
                var span = this.GetContiguousSpan(offset + copied, destination.Length - copied);
                if (span.IsEmpty)
                {
                    break;
                }

                span.CopyTo(destination[copied..]);
                copied += span.Length;
            }

            return copied;
        }
    }
}

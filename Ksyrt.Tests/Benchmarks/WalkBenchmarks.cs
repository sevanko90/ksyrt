using BenchmarkDotNet.Attributes;
using Ksyrt.Input;
using Ksyrt.Specs;
using Ksyrt.Tree;

namespace Ksyrt.Tests.Benchmarks;

/// <summary>
/// The per-element cost of a walk over user-type elements, which is what a host pays for every
/// megabyte of a big file of small records: a ZIP-central-directory-shaped entry (a dozen small
/// fields and three sized byte runs) and a chunk list (a type, a length and a body of that length).
/// </summary>
[MemoryDiagnoser]
public class WalkBenchmarks
{
    private const int Entries = 100_000;
    private const int Chunks = 100_000;

    private KsySpec directory = null!;
    private KsySpec chunkList = null!;
    private MemoryInput directoryInput = null!;
    private MemoryInput chunkInput = null!;

    /// <summary>Builds the specs and the inputs once.</summary>
    [GlobalSetup]
    public void Prepare()
    {
        this.directory = KsySpec.Load("""
            meta: {id: dir, endian: le}
            seq:
              - {id: entries, type: entry, repeat: eos}
            types:
              entry:
                seq:
                  - {id: signature, type: u4}
                  - {id: version_made_by, type: u2}
                  - {id: version_needed, type: u2}
                  - {id: flags, type: u2}
                  - {id: method, type: u2}
                  - {id: mod_time, type: u2}
                  - {id: mod_date, type: u2}
                  - {id: crc32, type: u4}
                  - {id: compressed_size, type: u4}
                  - {id: uncompressed_size, type: u4}
                  - {id: name_length, type: u2}
                  - {id: extra_length, type: u2}
                  - {id: comment_length, type: u2}
                  - {id: disk_start, type: u2}
                  - {id: internal_attributes, type: u2}
                  - {id: external_attributes, type: u4}
                  - {id: header_offset, type: u4}
                  - {id: name, size: name_length}
                  - {id: extra, size: extra_length}
                  - {id: comment, size: comment_length}
            """);
        var bytes = new List<byte>(Entries * 70);
        for (var i = 0; i < Entries; i++)
        {
            var name = 8 + (i % 9);
            var header = new byte[46];
            BitConverter.GetBytes(0x02014b50u).CopyTo(header, 0);
            BitConverter.GetBytes((ushort)name).CopyTo(header, 28);
            BitConverter.GetBytes((ushort)(i % 5)).CopyTo(header, 30);
            bytes.AddRange(header);
            bytes.AddRange(new byte[name + (i % 5)]);
        }

        this.directoryInput = new MemoryInput(bytes.ToArray());

        this.chunkList = KsySpec.Load("""
            meta: {id: chunks, endian: le}
            seq:
              - {id: chunks, type: chunk, repeat: eos}
            types:
              chunk:
                seq:
                  - {id: kind, type: u4}
                  - {id: length, type: u4}
                  - {id: body, size: length}
            """);
        bytes = new List<byte>(Chunks * 20);
        for (var i = 0; i < Chunks; i++)
        {
            var length = i % 13;
            bytes.AddRange(BitConverter.GetBytes((uint)i));
            bytes.AddRange(BitConverter.GetBytes((uint)length));
            bytes.AddRange(new byte[length]);
        }

        this.chunkInput = new MemoryInput(bytes.ToArray());
    }

    /// <summary>Walking a hundred thousand ZIP-central-directory entries to the end.</summary>
    [Benchmark]
    public long WalkDirectoryEntries()
    {
        using var tree = this.directory.Open(this.directoryInput);
        tree.Root["entries"].TryGetCount(out var count);
        return count;
    }

    /// <summary>Walking a hundred thousand chunks of a chunk list to the end.</summary>
    [Benchmark]
    public long WalkChunkList()
    {
        using var tree = this.chunkList.Open(this.chunkInput);
        tree.Root["chunks"].TryGetCount(out var count);
        return count;
    }
}

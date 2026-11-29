using BenchmarkDotNet.Attributes;
using Ksyrt.Input;
using Ksyrt.Specs;
using Ksyrt.Tree;

namespace Ksyrt.Tests.Benchmarks;

/// <summary>
/// The hot paths of reading: a primitive read through the tree, and a walk over a megabyte of
/// variable-size records (the full-parse case, where every element is placed to find the next).
/// </summary>
[MemoryDiagnoser]
public class ReadBenchmarks
{
    private const int Records = 100_000;

    private KsySpec primitives = null!;
    private KsySpec records = null!;
    private KsySpec sizeOnly = null!;
    private KsySpec fullParse = null!;
    private KsySpec arithmetic = null!;
    private MemoryInput megabyteSizeOnly = null!;
    private MemoryInput megabyteFullParse = null!;
    private MemoryInput megabyteFixed = null!;
    private MemoryInput primitiveInput = null!;
    private MemoryInput recordInput = null!;

    /// <summary>Builds the specs and the inputs once.</summary>
    [GlobalSetup]
    public void Prepare()
    {
        this.primitives = KsySpec.Load("meta: {id: p, endian: le}\nseq:\n  - {id: a, type: u4}\n  - {id: b, type: u2}\n  - {id: c, type: f8}\n");
        this.primitiveInput = new MemoryInput(new byte[14]);
        this.records = KsySpec.Load("""
            meta: {id: r, endian: le}
            seq:
              - {id: items, type: record, repeat: eos}
            types:
              record:
                seq:
                  - {id: len, type: u1}
                  - {id: body, size: len}
                  - {id: tag, type: u2}
            """);
        var bytes = new List<byte>(Records * 10);
        for (var i = 0; i < Records; i++)
        {
            bytes.Add((byte)(i % 11));
            bytes.AddRange(new byte[i % 11]);
            bytes.AddRange(BitConverter.GetBytes((ushort)i));
        }

        this.recordInput = new MemoryInput(bytes.ToArray());

        // A megabyte for each class of repeat.
        this.sizeOnly = KsySpec.Load("meta: {id: s, endian: le}\nseq:\n  - {id: items, type: rec, repeat: eos}\ntypes:\n  rec:\n    seq:\n      - {id: len, type: u1}\n      - {id: body, size: len}\n");
        var sized = new byte[1 << 20];
        for (var at = 0; at < sized.Length;)
        {
            var length = Math.Min(sized.Length - at - 1, at % 13);
            sized[at] = (byte)length;
            at += 1 + length;
        }

        this.megabyteSizeOnly = new MemoryInput(sized);
        this.fullParse = KsySpec.Load("meta: {id: f, encoding: ASCII}\nseq:\n  - {id: names, type: strz, repeat: eos}\n");
        var terminated = new byte[1 << 20];
        for (var i = 0; i < terminated.Length; i++)
        {
            terminated[i] = (byte)(i % 8 == 7 ? 0 : 'a');
        }

        this.megabyteFullParse = new MemoryInput(terminated);
        this.arithmetic = KsySpec.Load("meta: {id: a, endian: le}\nseq:\n  - {id: items, type: u4, repeat: expr, repeat-expr: 262144}\n");
        this.megabyteFixed = new MemoryInput(new byte[1 << 20]);
    }

    /// <summary>Opening a spec over an input and reading three fields: what a host does per document.</summary>
    [Benchmark]
    public double ReadThreePrimitives()
    {
        using var tree = this.primitives.Open(this.primitiveInput);
        return tree.Root["a"].AsInteger() + tree.Root["b"].AsInteger() + tree.Root["c"].AsDouble();
    }

    /// <summary>Walking a repeat of a hundred thousand variable-size records to its end, and reading the last one.</summary>
    [Benchmark]
    public long WalkRecords()
    {
        using var tree = this.records.Open(this.recordInput);
        var items = tree.Root["items"];
        items.TryGetCount(out var count);
        return count + items[count - 1]["tag"].AsInteger();
    }

    /// <summary>Walking a megabyte of records placed by a length field (the size-only class) to its end.</summary>
    [Benchmark]
    public long WalkSizeOnlyMegabyte()
    {
        using var tree = this.sizeOnly.Open(this.megabyteSizeOnly);
        tree.Root["items"].TryGetCount(out var count);
        return count;
    }

    /// <summary>Walking a megabyte of terminated strings (the full-parse class) to its end.</summary>
    [Benchmark]
    public long WalkFullParseMegabyte()
    {
        using var tree = this.fullParse.Open(this.megabyteFullParse);
        tree.Root["names"].TryGetCount(out var count);
        return count;
    }

    /// <summary>Finding the byte holding offset 600000 in a megabyte of fixed-size elements: arithmetic, no walk.</summary>
    [Benchmark]
    public long LocateInFixedSizeElements()
    {
        using var tree = this.arithmetic.Open(this.megabyteFixed);
        return tree.Locate(600_000, null).Nodes.Count;
    }
}

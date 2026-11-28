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
}

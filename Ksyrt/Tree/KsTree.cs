using System;
using System.Threading;
using Ksyrt.Input;
using Ksyrt.Specs;
using Ksyrt.Streams;
using Ksyrt.Types;

namespace Ksyrt.Tree;

/// <summary>
/// A <see cref="KsySpec"/> opened over an input: the root of everything that can be read from the
/// bytes with that spec, found lazily as nodes are asked for. Opening reads nothing.
///
/// <para>The host opened the input and keeps it alive until it has disposed the tree; the tree
/// never releases the input. Disposing the tree is the host's too, and once disposed every node
/// answers that it was disposed rather than throwing. A tree may be read from several threads at
/// once: every result is a pure function of the bytes and the spec, published once.</para>
/// </summary>
public sealed class KsTree : IDisposable
{
    private int disposed;

    internal KsTree(CompiledSpec compiled, IBinaryInput input, long start)
    {
        this.Compiled = compiled;
        this.Input = input;
        this.Start = start;
        var io = new KsStream(input, start);
        this.RootObject = new KsObject(compiled.Root, this, null, io, start * 8, []);
    }

    /// <summary>The input the tree reads; the host's, never released by the tree.</summary>
    public IBinaryInput Input { get; }

    /// <summary>Where in the input the top-level type starts, from the start of the input.</summary>
    public long Start { get; }

    /// <summary>The top-level object: the type named by the spec's <c>meta/id</c> read at <see cref="Start"/>.</summary>
    public KsNode Root => new(this, this, 0);

    internal CompiledSpec Compiled { get; }

    internal KsObject RootObject { get; }

    internal bool IsDisposed => Volatile.Read(ref this.disposed) != 0;

    /// <summary>
    /// Ends the tree: its nodes answer that it was disposed, from here on. Releases nothing of the
    /// input, which is the host's. Safe to call more than once.
    /// </summary>
    public void Dispose() => Interlocked.Exchange(ref this.disposed, 1);
}

/// <summary>Opening a spec over an input.</summary>
public static class KsySpecOpening
{
    /// <summary>
    /// Opens <paramref name="spec"/> over <paramref name="input"/>, reading from its start. Reads
    /// nothing and returns at once: the nodes under <see cref="KsTree.Root"/> read what they need
    /// when asked. The spec is compiled once and kept with it, so opening it over any number of
    /// inputs and starts shares that work. The caller disposes the returned tree, and keeps the
    /// input alive until then.
    /// </summary>
    /// <param name="spec">The spec to read with.</param>
    /// <param name="input">The bytes to read; not released by the tree.</param>
    public static KsTree Open(this KsySpec spec, IBinaryInput input) => spec.Open(input, at: 0);

    /// <summary>
    /// Opens <paramref name="spec"/> over <paramref name="input"/> with the top-level type starting
    /// at <paramref name="at"/> - a format embedded part-way into a larger input. Offsets the tree
    /// reports are still from the start of the input, and <c>_io.pos</c> counts from <paramref name="at"/>.
    /// </summary>
    /// <param name="spec">The spec to read with.</param>
    /// <param name="input">The bytes to read; not released by the tree.</param>
    /// <param name="at">Where the format starts, from the start of the input; never negative.</param>
    public static KsTree Open(this KsySpec spec, IBinaryInput input, long at)
    {
        ArgumentNullException.ThrowIfNull(spec);
        ArgumentNullException.ThrowIfNull(input);
        ArgumentOutOfRangeException.ThrowIfNegative(at);
        return new KsTree(CompiledSpec.For(spec), input, at);
    }
}

using System;
using System.Collections.Generic;
using System.Threading;
using Ksyrt.Budgets;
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
    /// <summary>The spill buffers this tree's decodes published, newest first, as one immutable list replaced by compare-and-swap; <see cref="SpillList.Closed"/> once the tree is disposed. Null until something spills, so a tree that never spills allocates nothing for it.</summary>
    private SpillList? spills;
    private StructureWalk? walk;
    private readonly KsIndexSnapshot? adopted;

    internal KsTree(CompiledSpec compiled, IBinaryInput input, long start, ReadOptions options)
    {
        this.Compiled = compiled;
        this.Options = options;
        var kept = options.KeptIndex;
        if (kept is not null && kept.Start == start && kept.SpecFingerprint == compiled.Fingerprint)
        {
            this.adopted = kept;
        }

        this.Input = input;
        this.Start = start;
        var io = new KsStream(input, start);
        this.RootObject = new KsObject(compiled.Root, this, null, io, start * 8, [], isRoot: true);
    }

    /// <summary>The input the tree reads; the host's, never released by the tree.</summary>
    public IBinaryInput Input { get; }

    /// <summary>Where in the input the top-level type starts, from the start of the input.</summary>
    public long Start { get; }

    /// <summary>The top-level object: the type named by the spec's <c>meta/id</c> read at <see cref="Start"/>.</summary>
    public KsNode Root => new(this, this, 0);

    /// <summary>
    /// Does <paramref name="node"/>'s pending work with no budget, on the calling thread, checking
    /// <paramref name="stopping"/> at every step: its value for a scalar, its end for an object, its
    /// count and end for an array - not its descendants. For a background thread; what it works out
    /// is kept in the tree's memos, so a later budgeted query finds it done. It never blocks: an
    /// input that has not arrived is <see cref="SettleStatus.Incomplete"/>, and the host decides
    /// whether to wait. A node of another tree, or <c>default</c>, has nothing to settle.
    /// </summary>
    /// <param name="node">The node to finish.</param>
    /// <param name="stopping">Fires when the host wants the work to end; checked at every step.</param>
    public SettleStatus Settle(KsNode node, CancellationToken stopping)
    {
        if (node.Tree != this || this.IsDisposed)
        {
            return SettleStatus.Done;
        }

        var meter = KsBudget.Stoppable(stopping);
        return node.Metered(meter).SettleWork();
    }

    /// <summary>
    /// The resumable walk of every repeat on the tree's kept spine, in input order; see
    /// <see cref="StructureWalk"/>. One per tree: the same object every time.
    /// </summary>
    public StructureWalk Walk => LazyInitializer.EnsureInitialized(ref this.walk, () => new StructureWalk(this))!;

    /// <summary>
    /// Which node holds the byte at <paramref name="offset"/>, found top down: the root attribute
    /// containing it (a few header reads), then the element of a repeat containing it (arithmetic,
    /// or the walk's checkpoints and a block of steps), then down into that element. Past where the
    /// walk has reached it walks under <paramref name="budget"/> and comes back
    /// <see cref="KsLocationStatus.Pending"/> when that runs out, with what it walked kept. A
    /// positioned instance is somewhere else by definition and is not searched. Never throws.
    /// </summary>
    /// <param name="offset">The byte, from the start of the input.</param>
    /// <param name="budget">What the query may spend; every node of the path carries it. <c>null</c> for no limit.</param>
    public KsLocation Locate(long offset, KsBudget? budget) => Locator.Locate(this, offset, budget);

    /// <summary>Whether the index snapshot this tree was opened with was taken up: it was made by the same spec and started at the same place. False when none was given or it did not match - the tree then walks for itself.</summary>
    public bool AdoptedIndex => this.adopted is not null;

    /// <summary>
    /// What this tree's walks have found so far, as plain immutable data a host may keep as long as
    /// it likes and hand to <see cref="KsySpecOpening.Open(Specs.KsySpec, IBinaryInput, long, ReadOptions)"/> as <see cref="ReadOptions.KeptIndex"/> over the same bytes:
    /// the checkpoints of every array on the kept spine that has been walked, and how each walk
    /// ended. Reads nothing and does no work; call it after the walk has run (or part way: a walk
    /// still open resumes where it was). Nothing to dispose.
    /// </summary>
    public KsIndexSnapshot DetachIndex()
    {
        var arrays = new Dictionary<string, KsIndexSnapshot.WalkRecord>(StringComparer.Ordinal);
        if (!this.IsDisposed)
        {
            Gather(this.RootObject, arrays);
        }

        return new KsIndexSnapshot(this.Compiled.Fingerprint, this.Start, arrays);
    }

    internal KsIndexSnapshot.WalkRecord? AdoptedWalk(string path) => this.adopted is not null && this.adopted.Arrays.TryGetValue(path, out var record) ? record : null;

    private static void Gather(KsObject owner, Dictionary<string, KsIndexSnapshot.WalkRecord> into)
    {
        var path = owner.KeptPath;
        if (path is null)
        {
            return;
        }

        for (var i = 0; i < owner.Definition.Seq.Count; i++)
        {
            if (owner.MemoIfMade(i) is not { } memo)
            {
                continue;
            }

            if (memo.Array is { IsArithmetic: false } array)
            {
                if (array.DetachWalk() is { } record)
                {
                    into[path + "/" + owner.Definition.Seq[i].Name] = record;
                }
            }
            else if (memo.FindChild(0) is { } child)
            {
                Gather(child, into);
            }
        }
    }

    internal CompiledSpec Compiled { get; }

    /// <summary>What this read was opened with.</summary>
    internal ReadOptions Options { get; }

    internal KsObject RootObject { get; }

    internal bool IsDisposed => Volatile.Read(ref this.disposed) != 0;

    /// <summary>
    /// Ends the tree: its nodes answer that it was disposed, from here on. Releases nothing of the
    /// input, which is the host's, and disposes the spill buffers it opened. Safe to call more than once.
    /// </summary>
    public void Dispose()
    {
        if (Interlocked.Exchange(ref this.disposed, 1) == 0)
        {
            this.DisposeSpills();
        }
    }

    /// <summary>The buffers the store opened for this tree's decoded attributes are Ksyrt's, so they go with it. The list is taken whole and replaced by the closed marker, so each buffer is disposed once.</summary>
    private void DisposeSpills()
    {
        for (var kept = Interlocked.Exchange(ref this.spills, SpillList.Closed); kept is not null && kept != SpillList.Closed; kept = kept.Next)
        {
            kept.Buffer!.Dispose();
        }
    }

    /// <summary>Takes a spill buffer a decode made and published: the tree disposes it when it is, or at once if it already has been.</summary>
    internal void KeepSpill(Processing.ISpillBuffer buffer)
    {
        while (true)
        {
            var before = Volatile.Read(ref this.spills);
            if (before == SpillList.Closed)
            {
                // A decode on another thread published after the tree was disposed: nobody else will dispose this.
                buffer.Dispose();
                return;
            }

            if (Interlocked.CompareExchange(ref this.spills, new SpillList(buffer, before), before) == before)
            {
                return;
            }
        }
    }

    /// <summary>One spill buffer the tree keeps, and the ones kept before it.</summary>
    private sealed class SpillList(Processing.ISpillBuffer? buffer, SpillList? next)
    {
        /// <summary>What the list is once the tree is disposed: anything kept after that is disposed at once.</summary>
        public static readonly SpillList Closed = new(null, null);

        public Processing.ISpillBuffer? Buffer { get; } = buffer;

        public SpillList? Next { get; } = next;
    }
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
    public static KsTree Open(this KsySpec spec, IBinaryInput input) => spec.Open(input, at: 0, DefaultOptions);

    /// <summary>
    /// Opens <paramref name="spec"/> over <paramref name="input"/> with the top-level type starting
    /// at <paramref name="at"/> - a format embedded part-way into a larger input. Offsets the tree
    /// reports are still from the start of the input, and <c>_io.pos</c> counts from <paramref name="at"/>.
    /// </summary>
    /// <param name="spec">The spec to read with.</param>
    /// <param name="input">The bytes to read; not released by the tree.</param>
    /// <param name="at">Where the format starts, from the start of the input; never negative.</param>
    public static KsTree Open(this KsySpec spec, IBinaryInput input, long at) => spec.Open(input, at, DefaultOptions);

    /// <summary>
    /// Opens <paramref name="spec"/> over <paramref name="input"/> from its start with
    /// <paramref name="options"/>: the cap and store for decoded bytes, the custom processors, and
    /// the walks an earlier tree kept (<see cref="ReadOptions.KeptIndex"/>).
    /// </summary>
    /// <param name="spec">The spec to read with.</param>
    /// <param name="input">The bytes to read; not released by the tree.</param>
    /// <param name="options">What belongs to this read; shared by any number of opens.</param>
    public static KsTree Open(this KsySpec spec, IBinaryInput input, ReadOptions options) => spec.Open(input, at: 0, options);

    /// <summary>
    /// As <see cref="Open(KsySpec, IBinaryInput, long)"/> with <paramref name="options"/>. A
    /// <see cref="ReadOptions.KeptIndex"/> made by another spec, or for a format that started
    /// elsewhere, is ignored - <see cref="KsTree.AdoptedIndex"/> says which - and one for the same spec
    /// is trusted: that the bytes are the same is the host's to know (Argonaut keys it by origin and
    /// checks the origin's version). Reads nothing.
    /// </summary>
    /// <param name="spec">The spec to read with.</param>
    /// <param name="input">The bytes to read; not released by the tree.</param>
    /// <param name="at">Where the format starts, from the start of the input; never negative.</param>
    /// <param name="options">What belongs to this read; shared by any number of opens.</param>
    public static KsTree Open(this KsySpec spec, IBinaryInput input, long at, ReadOptions options)
    {
        ArgumentNullException.ThrowIfNull(spec);
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentOutOfRangeException.ThrowIfNegative(at);
        return new KsTree(CompiledSpec.For(spec), input, at, options);
    }

    private static ReadOptions DefaultOptions { get; } = new();
}

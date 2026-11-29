using System;
using System.Collections.Generic;
using System.Threading;
using Ksyrt.Attributes;
using Ksyrt.Budgets;
using Ksyrt.Repeats;
using Ksyrt.Types;

namespace Ksyrt.Tree;

/// <summary>How a <see cref="StructureWalk.Advance"/> slice ended.</summary>
public enum WalkStatus
{
    /// <summary>There is more to walk: call again.</summary>
    Progressed,

    /// <summary>Every repeat on the spine has been walked to its end (or to where it fails): nothing more to do.</summary>
    Complete,

    /// <summary>
    /// The walk reached what has arrived of an input that is still arriving. Nothing was waited
    /// for: the host waits (that is its decision, and it may block) and calls again.
    /// </summary>
    Incomplete,
}

/// <summary>
/// A walk of every repeat on the tree's <i>kept spine</i> - the root, and the objects of its
/// <c>seq</c> attributes that are not repeated, recursively - in input order, in slices a host
/// runs on whatever thread it likes. It records checkpoints into the same arrays that element
/// lookups read, so a long walk makes the array usable a part at a time, and a lookup past
/// the walk's reach is pending rather than wrong. Arrays inside an element are not walked
/// (elements are transient; <see cref="KsTree.Locate"/> walks inside the one element it needs).
///
/// <para>It has no thread, holds nothing of its own - everything it learns is in the tree's memos -
/// and is not disposed: the host stops driving it before it disposes the tree. A walk is driven by
/// one thread at a time.</para>
/// </summary>
public sealed class StructureWalk
{
    private readonly KsTree tree;
    private readonly List<Frame> frames = [];
    private long reachedBits;

    internal StructureWalk(KsTree tree)
    {
        this.tree = tree;
        this.reachedBits = tree.Start * 8;
        this.frames.Add(new Frame(tree.RootObject));
    }

    /// <summary>
    /// The absolute byte the checkpoints cover so far, for progress: how far through the input the
    /// walk has got. Never goes backwards.
    /// </summary>
    public long ReachedOffset => this.reachedBits >> 3;

    /// <summary>
    /// Walks one bounded slice on the calling thread. <paramref name="byteBudget"/> is the distance
    /// to cover <i>in the input</i>, not the bytes read: a walk of elements placed by their sizes
    /// covers megabytes reading a few kilobytes, and progress is reported in the input's terms.
    /// The slice may cover a little more than asked, to the end of the element that crosses it.
    /// <paramref name="stopping"/> is checked at every step.
    /// </summary>
    /// <param name="byteBudget">How far to walk in the input, at least; never negative.</param>
    /// <param name="stopping">Fires when the host wants the slice to end early.</param>
    public WalkStatus Advance(long byteBudget, CancellationToken stopping)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(byteBudget);
        if (this.tree.IsDisposed)
        {
            return WalkStatus.Complete;
        }

        using var metered = KsBudget.Install(KsBudget.Stoppable(stopping));
        var distanceBits = byteBudget > long.MaxValue / 16 ? long.MaxValue / 2 : byteBudget * 8;
        while (this.frames.Count > 0)
        {
            if (stopping.IsCancellationRequested)
            {
                return WalkStatus.Progressed;
            }

            var frame = this.frames[^1];
            var owner = frame.Owner;
            if (frame.Next >= owner.Definition.Seq.Count)
            {
                this.frames.RemoveAt(this.frames.Count - 1);
                continue;
            }

            var attribute = owner.Definition.Seq[frame.Next];
            var plan = attribute.GetPlan();
            if (plan.Problem is not null || plan.Unsupported is not null || plan.Element is null)
            {
                frame.Next = owner.Definition.Seq.Count;
                continue;
            }

            var start = owner.StartOfSeq(frame.Next);
            switch (start.State)
            {
                case PlacementState.Incomplete:
                    return WalkStatus.Incomplete;
                case PlacementState.Pending:
                    return WalkStatus.Progressed;
                case PlacementState.Failed:
                    frame.Next = owner.Definition.Seq.Count;
                    continue;
                case PlacementState.Absent:
                    frame.Next++;
                    continue;
            }

            this.reachedBits = Math.Max(this.reachedBits, start.StartBits);
            if (plan.Repeat != RepeatKind.None)
            {
                var array = owner.GetArray(attribute, plan, owner.MemoOf(attribute), owner.Io, start.StartBits);
                if (array.IsArithmetic)
                {
                    frame.Next++;
                    continue;
                }

                var before = array.CurrentWalk();
                var stopBits = distanceBits >= long.MaxValue - before.NextStart ? long.MaxValue : before.NextStart + distanceBits;
                var status = array.Advance(long.MaxValue, stopBits, out var walked);
                this.reachedBits = Math.Max(this.reachedBits, walked.NextStart);
                distanceBits = Math.Max(0, distanceBits - (walked.NextStart - before.NextStart));
                if (status == ArrayStatus.Incomplete)
                {
                    return WalkStatus.Incomplete;
                }

                if (status == ArrayStatus.Pending || walked.End == KsArray.ArrayWalkEnd.Open)
                {
                    return WalkStatus.Progressed;
                }

                frame.Next++;
                if (distanceBits == 0)
                {
                    return this.frames.Count == 1 && frame.Next >= owner.Definition.Seq.Count ? this.Finish() : WalkStatus.Progressed;
                }

                continue;
            }

            if (plan.Process is null && plan.Element.Switch is null && plan.Element.Shape is { Kind: ShapeKind.User })
            {
                switch (owner.ReadAttribute(attribute, out var value, out _))
                {
                    case ValueState.Incomplete:
                        return WalkStatus.Incomplete;
                    case ValueState.Pending:
                        return WalkStatus.Progressed;
                    case ValueState.Done when value.AsObject() is KsObject child:
                        frame.Next++;
                        this.frames.Add(new Frame(child));
                        continue;
                }
            }

            frame.Next++;
        }

        return this.Finish();
    }

    private WalkStatus Finish()
    {
        this.frames.Clear();
        return WalkStatus.Complete;
    }

    private sealed class Frame(KsObject owner)
    {
        public KsObject Owner { get; } = owner;

        public int Next { get; set; }
    }
}

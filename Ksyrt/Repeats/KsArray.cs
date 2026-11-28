using System;
using System.Collections.Concurrent;
using System.Threading;
using Ksyrt.Attributes;
using Ksyrt.Budgets;
using Ksyrt.Expressions;
using Ksyrt.Streams;
using Ksyrt.Types;

namespace Ksyrt.Repeats;

/// <summary>What asking an array for something gave.</summary>
internal enum ArrayStatus : byte
{
    /// <summary>There is an answer.</summary>
    Done,

    /// <summary>The element asked for is past the end of the array.</summary>
    PastEnd,

    /// <summary>The array cannot be walked that far, and never will: there is an error.</summary>
    Failed,

    /// <summary>It needs bytes that have not arrived yet.</summary>
    Incomplete,
}

/// <summary>
/// The elements of a repeated attribute: where each one starts, found by walking forward from the
/// first (<c>repeat: until</c> and <c>eos</c>, and <c>expr</c> of elements of no fixed size) or by
/// arithmetic (<c>expr</c> of elements whose size the spec fixes - element <i>i</i> is at
/// <c>start + i × size</c>, with nothing stored).
///
/// <para>A walk's progress is kept as an immutable snapshot of the start of every element reached so
/// far, published by compare-and-swap and only ever replaced by one that reached further; two
/// threads walking at once can only do the same work twice, and write the same starts into
/// the same places. This is the simple forward resolution: memory is eight bytes per element
/// walked. The checkpointed and look-back forms of the plan replace the snapshot, not its callers.</para>
/// </summary>
internal sealed class KsArray : IExpressionArray, IChildCache
{
    /// <summary>The walk this thread is in the middle of, so an expression the walk evaluates can ask about the elements it has already placed.</summary>
    [ThreadStatic]
    private static InProgress? walking;

    private readonly KsObject owner;
    private readonly AttributePlan plan;
    private readonly ElementPlan element;
    private readonly KsStream io;
    private readonly long startBits;
    private readonly bool isArithmetic;
    private readonly ConcurrentDictionary<long, KsObject> children = new();
    private readonly TransientChildren walkChildren;
    private CountMemo? count;
    private Walk? walk;
    private Placement? whole;

    public KsArray(KsObject owner, AttributeDefinition attribute, AttributePlan plan, KsStream io, long startBits)
    {
        this.owner = owner;
        this.Attribute = attribute;
        this.plan = plan;
        this.element = plan.Element!;
        this.io = io;
        this.startBits = startBits;
        this.isArithmetic = plan.Repeat == RepeatKind.Count && this.element.FixedBits >= 0;
        this.walkChildren = new TransientChildren(attribute);
    }

    /// <summary>The attribute this is the array of.</summary>
    public AttributeDefinition Attribute { get; }

    /// <summary>The object the attribute belongs to.</summary>
    public KsObject Owner => this.owner;

    /// <summary>Whether element <i>i</i> is found by arithmetic: the elements are all one size the spec fixes.</summary>
    public bool IsArithmetic => this.isArithmetic;

    /// <summary>The elements known so far: how many the walk has reached, and whether that is all of them.</summary>
    public (long Reached, bool IsComplete) Progress
    {
        get
        {
            if (this.isArithmetic && Volatile.Read(ref this.count) is { Error: null } known)
            {
                return (known.Number, true);
            }

            var snapshot = Volatile.Read(ref this.walk);
            return snapshot is null ? (0, false) : (snapshot.Count, snapshot.End == WalkEnd.Complete);
        }
    }

    /// <inheritdoc/>
    AttributeDefinition IChildCache.Attribute => this.Attribute;

    /// <inheritdoc/>
    public KsObject? FindChild(long index) => this.children.TryGetValue(index, out var child) ? child : null;

    /// <inheritdoc/>
    public KsObject AddChild(long index, KsObject child) => this.children.GetOrAdd(index, child);

    /// <inheritdoc/>
    public KsEvaluation Count()
    {
        var status = this.TryGetCount(out var number, out var error);
        return status switch
        {
            ArrayStatus.Done => KsEvaluation.Done(KsValue.FromInt64(number)),
            ArrayStatus.Incomplete => KsEvaluation.Incomplete,
            _ => KsEvaluation.Failed(error?.Message ?? "The array could not be walked."),
        };
    }

    /// <inheritdoc/>
    public KsEvaluation ElementAt(long index)
    {
        var state = this.ReadElement(index, out var value, out var error);
        return KsObject.ToEvaluation(state, value, error);
    }

    /// <summary>
    /// How many elements there are, which an array whose count is not given finds only by walking
    /// to its end.
    /// </summary>
    public ArrayStatus TryGetCount(out long number, out KsError? error)
    {
        number = 0;
        error = null;
        if (plan.Repeat == RepeatKind.Count)
        {
            var known = this.EvaluateCount();
            if (known is null)
            {
                return ArrayStatus.Incomplete;
            }

            number = known.Number;
            error = known.Error;
            return known.Error is null ? ArrayStatus.Done : ArrayStatus.Failed;
        }

        var status = this.Advance(long.MaxValue, out var snapshot);
        if (status == ArrayStatus.Incomplete || snapshot.End == WalkEnd.Open)
        {
            return ArrayStatus.Incomplete;
        }

        number = snapshot.Count;
        error = snapshot.Error;
        return snapshot.End == WalkEnd.Complete ? ArrayStatus.Done : ArrayStatus.Failed;
    }

    /// <summary>Places the whole array: from where it starts to the end of its last element.</summary>
    public Placement PlaceAll()
    {
        if (Volatile.Read(ref this.whole) is { } known)
        {
            return known;
        }

        Placement made;
        if (this.isArithmetic)
        {
            made = this.PlaceArithmetic();
        }
        else
        {
            var status = this.Advance(long.MaxValue, out var snapshot);
            if (status == ArrayStatus.Incomplete || snapshot.End == WalkEnd.Open)
            {
                return Placement.NotArrived;
            }

            made = snapshot.End == WalkEnd.Complete
                ? Placement.Placed(this.startBits, snapshot.Starts[snapshot.Count], -1, null)
                : Placement.Failed(this.startBits, snapshot.Error!);
        }

        if (made.State == PlacementState.Incomplete)
        {
            return made;
        }

        return Interlocked.CompareExchange(ref this.whole, made, null) ?? made;
    }

    /// <summary>Where element <paramref name="index"/> lies, found by walking to it or, for elements of a fixed size, by arithmetic.</summary>
    public ArrayStatus GetElementPlacement(long index, out Placement placement, out KsError? error)
    {
        placement = Placement.NotArrived;
        error = null;
        long start;
        if (this.isArithmetic)
        {
            var known = this.EvaluateCount();
            if (known is null)
            {
                return ArrayStatus.Incomplete;
            }

            if (known.Error is not null)
            {
                error = known.Error;
                return ArrayStatus.Failed;
            }

            if (index >= known.Number)
            {
                return ArrayStatus.PastEnd;
            }

            start = this.FirstStart() + (index * this.element.FixedBits);
        }
        else
        {
            var status = this.Advance(index, out var snapshot);
            if (index < snapshot.Count)
            {
                start = snapshot.Starts[index];
            }
            else if (status == ArrayStatus.Incomplete)
            {
                return ArrayStatus.Incomplete;
            }
            else if (snapshot.End == WalkEnd.Failed && index == snapshot.Count)
            {
                // The walk got as far as this element's start and could not place it.
                error = snapshot.Error;
                placement = snapshot.FailedInside
                    ? Placement.FailedWithin(snapshot.Starts[index], snapshot.Error!)
                    : Placement.Failed(snapshot.Starts[index], snapshot.Error!);
                return ArrayStatus.Failed;
            }
            else
            {
                error = snapshot.Error;
                return snapshot.End == WalkEnd.Failed ? ArrayStatus.Failed : ArrayStatus.PastEnd;
            }
        }

        var context = new EvaluationContext(this.owner, start) { Index = index };
        placement = ElementReader.Place(this.owner, this.plan, this.element, this.io, start, context, this, index);
        switch (placement.State)
        {
            case PlacementState.Incomplete:
                return ArrayStatus.Incomplete;
            case PlacementState.Failed:
                error = placement.Error;
                return ArrayStatus.Failed;
            default:
                return ArrayStatus.Done;
        }
    }

    /// <summary>Reads the value of element <paramref name="index"/>.</summary>
    public ValueState ReadElement(long index, out KsValue value, out KsError? error)
    {
        value = default;
        if (index < 0)
        {
            error = KsError.Expression($"The index {index} is before the start of the array.");
            return ValueState.Failed;
        }

        switch (this.GetElementPlacement(index, out var placement, out error))
        {
            case ArrayStatus.Incomplete:
                return ValueState.Incomplete;
            case ArrayStatus.Failed:
                if (!ElementReader.IsPartiallyReadable(this.element, placement))
                {
                    return ValueState.Failed;
                }

                // An object whose end cannot be found is still an object: its first attributes read.
                placement = Placement.Placed(placement.StartBits, placement.StartBits, -1, this.element.Shape);
                error = null;
                break;
            case ArrayStatus.PastEnd:
                error = KsError.Expression($"The index {index} is past the end of the array.");
                return ValueState.Failed;
        }

        var context = new EvaluationContext(this.owner, placement.StartBits) { Index = index };
        return placement.State == PlacementState.Absent
            ? ValueState.Absent
            : ElementReader.ReadValidated(this.owner, this.plan, this.element, this.io, placement, context, this, index, out value, out error);
    }

    /// <summary>Where the first element starts: the attribute's start, moved to the next byte for elements that begin on one.</summary>
    private long FirstStart()
    {
        var keepsBitPosition = this.element.Shape is { Kind: ShapeKind.Bits }
            || this.element.Shape is { Kind: ShapeKind.User } && this.element.SizeMode == SizeMode.None;
        return keepsBitPosition ? this.startBits : ElementReader.AlignUp(this.startBits);
    }

    private CountMemo? EvaluateCount()
    {
        if (Volatile.Read(ref this.count) is { } known)
        {
            return known;
        }

        var context = new EvaluationContext(this.owner, this.startBits);
        var evaluation = context.Evaluate(this.plan.RepeatCount!);
        CountMemo made;
        switch (evaluation.Status)
        {
            case ExpressionStatus.Done:
                made = evaluation.Result.TryGetInt64(out var number) && number >= 0
                    ? new CountMemo(number, null)
                    : new CountMemo(0, KsError.Expression($"The 'repeat-expr' ({evaluation.Result}) is not a count."));
                break;
            case ExpressionStatus.Incomplete or ExpressionStatus.Pending:
                return null;
            default:
                made = new CountMemo(0, KsObject.ErrorOf(evaluation, "The 'repeat-expr' could not be evaluated."));
                break;
        }

        return KsObject.IsTransient(made.Error) ? made : Interlocked.CompareExchange(ref this.count, made, null) ?? made;
    }

    private Placement PlaceArithmetic()
    {
        var known = this.EvaluateCount();
        if (known is null)
        {
            return Placement.NotArrived;
        }

        if (known.Error is not null)
        {
            return Placement.Failed(this.startBits, known.Error);
        }

        var first = this.FirstStart();
        var bits = this.element.FixedBits;
        if (known.Number > (long.MaxValue >> 4) / Math.Max(bits, 1))
        {
            return Placement.Failed(this.startBits, KsError.Expression($"The count {known.Number} is more elements than there is room for."));
        }

        var end = first + (known.Number * bits);
        if (known.Number == 0)
        {
            return Placement.Placed(this.startBits, this.startBits, -1, null);
        }

        var firstByte = first >> 3;
        var bytes = ((end + 7) >> 3) - firstByte;
        switch (this.io.CanRead(firstByte, bytes))
        {
            case ReadStatus.Done:
                return Placement.Placed(first, end, -1, null);
            case ReadStatus.Incomplete:
                return Placement.NotArrived;
            default:
                var limit = this.io.Size(out var size) == ReadStatus.Done ? this.io.Start + size : this.io.Input.AvailableLength;
                var available = Math.Max(0, Math.Min(limit, this.io.Input.AvailableLength) - firstByte);
                return Placement.Failed(first, KsError.EndOfStream($"requested {bytes} bytes, but only {available} bytes available"));
        }
    }

    /// <summary>
    /// Walks forward until element <paramref name="wanted"/> has been placed (<see cref="long.MaxValue"/>:
    /// until the array ends), publishing what it reached. <paramref name="snapshot"/> is the furthest
    /// walk known afterwards; the status is <see cref="ArrayStatus.Incomplete"/> when it stopped for bytes
    /// that have not arrived.
    /// </summary>
    private ArrayStatus Advance(long wanted, out Walk snapshot)
    {
        var running = walking;
        if (running is not null && ReferenceEquals(running.Array, this))
        {
            // Asked from inside this array's own walk, by an expression of one of its elements
            // (a repeat-until comparing with an earlier element): the elements placed so far are
            // the same ones any walk places, so they can be answered; the current one and the
            // ones after it depend on the answer being asked for.
            snapshot = wanted < running.Reached
                ? new Walk(running.Starts, running.Reached, WalkEnd.Open, null)
                : new Walk(running.Starts, running.Reached, WalkEnd.Failed, KsError.Expression("An element of an array cannot depend on itself or on a later element."));
            return ArrayStatus.Done;
        }

        var current = Volatile.Read(ref this.walk) ?? new Walk([this.startBits, 0], 0, WalkEnd.Open, null);
        snapshot = current;
        if (current.End != WalkEnd.Open || current.Count > wanted)
        {
            return ArrayStatus.Done;
        }

        if (!KsObject.Enter())
        {
            snapshot = new Walk(current.Starts, current.Count, WalkEnd.Failed, KsObject.Limit());
            return ArrayStatus.Done;
        }

        var progress = new InProgress(this, current.Starts, current.Count);
        var outer = walking;
        walking = progress;
        try
        {
            return this.WalkForward(wanted, current, progress, out snapshot);
        }
        finally
        {
            walking = outer;
            KsObject.Leave();
        }
    }

    private ArrayStatus WalkForward(long wanted, Walk current, InProgress progress, out Walk snapshot)
    {
        snapshot = current;
        var starts = current.Starts;
        var reached = current.Count;
        var end = WalkEnd.Open;
        KsError? failure = null;
        var stoppedForBytes = false;
        var failedInside = false;

        long total = long.MaxValue;
        if (this.plan.Repeat == RepeatKind.Count)
        {
            var known = this.EvaluateCount();
            if (known is null)
            {
                return ArrayStatus.Incomplete;
            }

            if (known.Error is not null)
            {
                end = WalkEnd.Failed;
                failure = known.Error;
            }

            total = known.Number;
        }

        var context = new EvaluationContext(this.owner, this.startBits);
        while (end == WalkEnd.Open && reached <= wanted)
        {
            var start = starts[reached];
            context.CursorBits = start;
            context.Index = reached;
            context.Current = null;

            if (reached >= total)
            {
                end = WalkEnd.Complete;
                break;
            }

            if (this.plan.Repeat == RepeatKind.ToEnd)
            {
                var stream = this.owner.StreamAt(this.io, start);
                var status = stream.IsEof(out var atEnd);
                if (status == ReadStatus.Incomplete)
                {
                    stoppedForBytes = true;
                    break;
                }

                if (atEnd)
                {
                    end = WalkEnd.Complete;
                    break;
                }
            }

            var placement = ElementReader.Place(this.owner, this.plan, this.element, this.io, start, context, this.walkChildren, reached);
            if (placement.State == PlacementState.Incomplete)
            {
                stoppedForBytes = true;
                break;
            }

            if (placement.State == PlacementState.Failed)
            {
                end = WalkEnd.Failed;
                failure = placement.Error;
                failedInside = placement.FailedInside;
                break;
            }

            if (placement.EndBits <= start && this.plan.Repeat == RepeatKind.ToEnd)
            {
                end = WalkEnd.Failed;
                failure = KsError.Expression("An element with no size repeats to the end of the stream, which it never reaches.");
                break;
            }

            var finished = false;
            if (this.plan.Repeat == RepeatKind.Until)
            {
                var read = ElementReader.ReadValidated(this.owner, this.plan, this.element, this.io, placement, context, this.walkChildren, reached, out var value, out var readError);
                if (read == ValueState.Incomplete)
                {
                    stoppedForBytes = true;
                    break;
                }

                if (read != ValueState.Done)
                {
                    end = WalkEnd.Failed;
                    failure = readError ?? KsError.Expression("An element of the array could not be read to test its 'repeat-until'.");
                    break;
                }

                context.Current = value;
                context.CursorBits = placement.EndBits;
                var condition = context.Evaluate(this.plan.RepeatUntil!);
                context.Current = null;
                if (condition.Status is ExpressionStatus.Incomplete or ExpressionStatus.Pending)
                {
                    stoppedForBytes = true;
                    break;
                }

                if (!condition.IsDone)
                {
                    end = WalkEnd.Failed;
                    failure = KsObject.ErrorOf(condition, "The 'repeat-until' could not be evaluated.");
                    break;
                }

                finished = condition.Result.AsBoolean();
            }

            if (starts.Length < reached + 2)
            {
                var larger = new long[Math.Max(16, starts.Length * 2)];
                Array.Copy(starts, larger, reached + 1);
                starts = larger;
            }

            starts[reached + 1] = placement.EndBits;
            reached++;
            progress.Starts = starts;
            progress.Reached = reached;
            if (finished)
            {
                end = WalkEnd.Complete;
            }
        }

        var reachedWalk = new Walk(starts, reached, end, failure, failedInside);
        snapshot = end == WalkEnd.Failed && KsObject.IsTransient(failure) ? reachedWalk : this.Publish(reachedWalk);
        return stoppedForBytes && snapshot.End == WalkEnd.Open ? ArrayStatus.Incomplete : ArrayStatus.Done;
    }

    /// <summary>Keeps <paramref name="reached"/> unless another thread kept a walk that reached as far or further; returns the one kept.</summary>
    private Walk Publish(Walk reached)
    {
        while (true)
        {
            var current = Volatile.Read(ref this.walk);
            if (current is not null && (current.End != WalkEnd.Open || (reached.End == WalkEnd.Open && current.Count >= reached.Count)))
            {
                return current;
            }

            if (Interlocked.CompareExchange(ref this.walk, reached, current) == current)
            {
                return reached;
            }
        }
    }

    /// <summary>A walk under way on this thread: how far it has placed, for a nested question about its own array.</summary>
    private sealed class InProgress(KsArray array, long[] starts, long reached)
    {
        public KsArray Array { get; } = array;

        public long[] Starts { get; set; } = starts;

        public long Reached { get; set; } = reached;
    }

    private sealed class CountMemo(long number, KsError? error)
    {
        public long Number { get; } = number;

        public KsError? Error { get; } = error;
    }

    /// <summary>
    /// How far a walk has got: <c>Starts[i]</c> is the bit element <c>i</c> starts at, for <c>i</c>
    /// up to <see cref="Count"/> (the start of the element after the last reached). Slots past that
    /// may hold the same values another walk wrote, which is harmless: every walk computes the same.
    /// </summary>
    private sealed class Walk(long[] starts, long count, WalkEnd end, KsError? error, bool failedInside = false)
    {
        public bool FailedInside { get; } = failedInside;

        public long[] Starts { get; } = starts;

        public long Count { get; } = count;

        public WalkEnd End { get; } = end;

        public KsError? Error { get; } = error;
    }

    private enum WalkEnd : byte
    {
        Open,
        Complete,
        Failed,
    }
}

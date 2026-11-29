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

    /// <summary>It needs more work than the budget allows. Progress made is kept; asking again carries on.</summary>
    Pending,
}

/// <summary>
/// The elements of a repeated attribute: where each one starts, found by walking forward from the
/// first (<c>repeat: until</c> and <c>eos</c>, and <c>expr</c> of elements of no fixed size) or by
/// arithmetic (<c>expr</c> of elements whose size the spec fixes - element <i>i</i> is at
/// <c>start + i × size</c>, with nothing stored).
///
/// <para>A walk's progress is an immutable snapshot, published by compare-and-swap and only ever
/// replaced by one that reached further; two threads walking at once can only do the same work
/// twice, and write the same values into the same places. It keeps a <i>checkpoint</i> every
/// <see cref="BlockSize"/> elements (the element's start) and the starts of the block it is in, so
/// memory is eight bytes per thousand elements, and the starts of the few blocks last stepped
/// through are kept as well (<see cref="RecentBlockLimit"/>), so drawing consecutive rows costs one
/// walk of a block per <see cref="BlockSize"/> rows. Element <i>i</i> is found from checkpoint
/// <c>i / BlockSize</c> and at most <c>BlockSize - 1</c> placements forward.</para>
/// </summary>
internal sealed partial class KsArray : IExpressionArray, IChildCache
{
    /// <summary>How many elements a checkpoint covers: the walk records where every <c>BlockSize</c>th element starts.</summary>
    public const int BlockSize = 1024;

    /// <summary>How many blocks of element starts an array keeps beyond the one its walk is in.</summary>
    public const int RecentBlockLimit = 4;

    /// <summary>The walk this thread is in the middle of, so an expression the walk evaluates can ask about the elements it has already placed.</summary>
    [ThreadStatic]
    private static InProgress? walking;

    private readonly KsObject owner;
    private readonly AttributePlan plan;
    private readonly ElementPlan element;
    private readonly KsStream io;
    private readonly long startBits;
    private readonly bool isArithmetic;
    private readonly LookBackInfo lookBack;
    private long forwardMark;
    private ConcurrentDictionary<long, KsObject>? children;
    private ConcurrentDictionary<long, Processing.ProcessedStream>? processed;
    private CountMemo? count;
    private Walk? walk;
    private Block[] recent = [];
    private Block? stepping;
    private PlacementBox? whole;

    public KsArray(KsObject owner, AttributeDefinition attribute, AttributePlan plan, KsStream io, long startBits)
    {
        this.owner = owner;
        this.Attribute = attribute;
        this.plan = plan;
        this.element = plan.Element!;
        this.io = io;
        this.startBits = startBits;
        this.isArithmetic = plan.Repeat == RepeatKind.Count && this.element.FixedBits >= 0;
        this.lookBack = attribute.GetLookBack();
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
            return snapshot is null ? (0, false) : (snapshot.Count, snapshot.End == ArrayWalkEnd.Complete);
        }
    }

    /// <summary>What the walk keeps: how many checkpoints it has recorded and how many recent blocks it holds.</summary>
    public (long Checkpoints, int RecentBlocks) MemoryKept()
        => (Volatile.Read(ref this.walk) is { } kept ? (kept.Count >> 10) + 1 : 0, Volatile.Read(ref this.recent).Length);

    /// <inheritdoc/>
    AttributeDefinition IChildCache.Attribute => this.Attribute;

    /// <inheritdoc/>
    public KsObject? FindChild(long index) => Volatile.Read(ref this.children) is { } kept && kept.TryGetValue(index, out var child) ? child : null;

    /// <inheritdoc/>
    public KsObject AddChild(long index, KsObject child)
    {
        var kept = Volatile.Read(ref this.children) ?? Interlocked.CompareExchange(ref this.children, new ConcurrentDictionary<long, KsObject>(), null) ?? this.children!;
        return kept.GetOrAdd(index, child);
    }

    /// <inheritdoc/>
    public Processing.ProcessedStream? FindProcessed(long index) => Volatile.Read(ref this.processed) is { } kept && kept.TryGetValue(index, out var found) ? found : null;

    /// <inheritdoc/>
    public Processing.ProcessedStream KeepProcessed(long index, Processing.ProcessedStream made)
    {
        var kept = Volatile.Read(ref this.processed) ?? Interlocked.CompareExchange(ref this.processed, new ConcurrentDictionary<long, Processing.ProcessedStream>(), null) ?? this.processed!;
        return kept.GetOrAdd(index, made);
    }

    /// <summary>The stream the elements are read from.</summary>
    public KsStream Io => this.io;

    /// <inheritdoc/>
    public KsEvaluation Count()
    {
        var status = this.TryGetCount(out var number, out var error);
        return status switch
        {
            ArrayStatus.Done => KsEvaluation.Done(KsValue.FromInt64(number)),
            ArrayStatus.Incomplete => KsEvaluation.Incomplete,
            ArrayStatus.Pending => KsEvaluation.Pending,
            _ => KsEvaluation.Failed(error?.Message ?? "The array could not be walked."),
        };
    }

    /// <inheritdoc/>
    public KsEvaluation ElementAt(long index)
    {
        if (this.lookBack.Kind != LookBackKind.None && !this.isArithmetic)
        {
            return this.LookBackElement(index);
        }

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
            if (!known.IsFinal)
            {
                return known.Unfinished;
            }

            number = known.Number;
            error = known.Error;
            return known.Error is null ? ArrayStatus.Done : ArrayStatus.Failed;
        }

        var status = this.Advance(long.MaxValue, long.MaxValue, out var snapshot);
        if (status != ArrayStatus.Done || snapshot.End == ArrayWalkEnd.Open)
        {
            return status == ArrayStatus.Done ? ArrayStatus.Incomplete : status;
        }

        number = snapshot.Count;
        error = snapshot.Error;
        return snapshot.End == ArrayWalkEnd.Complete ? ArrayStatus.Done : ArrayStatus.Failed;
    }

    /// <summary>Places the whole array: from where it starts to the end of its last element.</summary>
    public Placement PlaceAll()
    {
        if (Volatile.Read(ref this.whole) is { } known)
        {
            return known.Kept;
        }

        Placement made;
        if (this.isArithmetic)
        {
            made = this.PlaceArithmetic();
        }
        else
        {
            var status = this.Advance(long.MaxValue, long.MaxValue, out var snapshot);
            if (status != ArrayStatus.Done || snapshot.End == ArrayWalkEnd.Open)
            {
                return status == ArrayStatus.Pending ? Placement.Deferred : Placement.NotArrived;
            }

            made = snapshot.End == ArrayWalkEnd.Complete
                ? Placement.Placed(this.startBits, snapshot.NextStart, -1, null)
                : Placement.Failed(this.startBits, snapshot.Error!);
        }

        if (!made.CanBeKept)
        {
            return made;
        }

        return (Interlocked.CompareExchange(ref this.whole, new PlacementBox(made), null) ?? this.whole!).Kept;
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
            if (!known.IsFinal)
            {
                return known.Unfinished;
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
            if (walking is { StepStarts: { } stepStarts } stepping && ReferenceEquals(stepping.Array, this)
                && index >= stepping.StepBase && index <= stepping.StepBase + stepping.StepFilled)
            {
                // Asked from inside the block this thread is stepping through, about an element it has placed.
                start = stepStarts[index - stepping.StepBase];
                goto Placed;
            }

            var status = this.Advance(index, long.MaxValue, out var snapshot);
            if (index < snapshot.Count)
            {
                var found = this.StartOf(snapshot, index, out start);
                if (found != ArrayStatus.Done)
                {
                    return found;
                }
            }
            else if (status is ArrayStatus.Incomplete or ArrayStatus.Pending)
            {
                return status;
            }
            else if (snapshot.End == ArrayWalkEnd.Failed && index == snapshot.Count)
            {
                // The walk got as far as this element's start and could not place it.
                error = snapshot.Error;
                placement = snapshot.FailedInside
                    ? Placement.FailedWithin(snapshot.NextStart, snapshot.Error!)
                    : Placement.Failed(snapshot.NextStart, snapshot.Error!);
                return ArrayStatus.Failed;
            }
            else
            {
                error = snapshot.Error;
                return snapshot.End == ArrayWalkEnd.Failed ? ArrayStatus.Failed : ArrayStatus.PastEnd;
            }
        }

    Placed:
        var context = new EvaluationContext(this.owner, start) { Index = index };
        placement = ElementReader.Place(this.owner, this.plan, this.element, this.io, start, context, this, index);
        switch (placement.State)
        {
            case PlacementState.Incomplete:
                return ArrayStatus.Incomplete;
            case PlacementState.Pending:
                return ArrayStatus.Pending;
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
            case ArrayStatus.Pending:
                return ValueState.Pending;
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

    private CountMemo EvaluateCount()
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
            case ExpressionStatus.Incomplete:
                return CountMemo.NotArrived;
            case ExpressionStatus.Pending:
                return CountMemo.Deferred;
            default:
                made = new CountMemo(0, KsObject.ErrorOf(evaluation, "The 'repeat-expr' could not be evaluated."));
                break;
        }

        return KsObject.IsTransient(made.Error) ? made : Interlocked.CompareExchange(ref this.count, made, null) ?? made;
    }

    private Placement PlaceArithmetic()
    {
        var known = this.EvaluateCount();
        if (!known.IsFinal)
        {
            return known.Unfinished == ArrayStatus.Pending ? Placement.Deferred : Placement.NotArrived;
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
    /// until the array ends) or the next element would start at or after <paramref name="stopBits"/>,
    /// publishing what it reached. <paramref name="snapshot"/> is the furthest walk known afterwards;
    /// the status is <see cref="ArrayStatus.Incomplete"/> when it stopped for bytes that have not arrived yet.
    /// </summary>
    internal ArrayStatus Advance(long wanted, long stopBits, out Walk snapshot)
    {
        var running = walking;
        if (running is not null && ReferenceEquals(running.Array, this))
        {
            // Asked from inside this array's own walk, by an expression of one of its elements
            // (a repeat-until comparing with an earlier element): the elements placed so far are
            // the same ones any walk places, so they can be answered; the current one and the
            // ones after it depend on the answer being asked for.
            snapshot = wanted < running.Reached
                ? new Walk(running.Checkpoints, running.Reached, running.NextStart, running.Tail, ArrayWalkEnd.Open, null)
                : new Walk(running.Checkpoints, running.Reached, running.NextStart, running.Tail, ArrayWalkEnd.Failed, KsError.Expression("An element of an array cannot depend on itself or on a later element."));
            return ArrayStatus.Done;
        }

        var current = Volatile.Read(ref this.walk) ?? this.FirstWalk();
        snapshot = current;
        if (current.End != ArrayWalkEnd.Open || current.Count > wanted || current.NextStart >= stopBits)
        {
            return ArrayStatus.Done;
        }

        if (!KsObject.Enter())
        {
            snapshot = new Walk(current.Checkpoints, current.Count, current.NextStart, current.Tail, ArrayWalkEnd.Failed, KsObject.Limit());
            return ArrayStatus.Done;
        }

        var progress = new InProgress(this, current);
        var outer = walking;
        walking = progress;
        try
        {
            return this.WalkForward(wanted, stopBits, current, progress, out snapshot);
        }
        finally
        {
            walking = outer;
            KsObject.Leave();
        }
    }

    /// <summary>
    /// Which element holds the bit <paramref name="bit"/> (from the start of the input), at or after
    /// where the array starts: by arithmetic, or by the checkpoints and one block of steps, walking
    /// further under the thread's budget when the walk has not reached the bit. <see cref="ArrayStatus.PastEnd"/>
    /// when the array ends before it.
    /// </summary>
    public ArrayStatus FindElementAt(long bit, out long index)
    {
        index = 0;
        if (this.isArithmetic)
        {
            var known = this.EvaluateCount();
            if (!known.IsFinal)
            {
                return known.Unfinished;
            }

            if (known.Error is not null)
            {
                return ArrayStatus.Failed;
            }

            var first = this.FirstStart();
            if (bit < first)
            {
                return ArrayStatus.PastEnd;
            }

            index = (bit - first) / this.element.FixedBits;
            return index < known.Number ? ArrayStatus.Done : ArrayStatus.PastEnd;
        }

        var status = this.Advance(long.MaxValue, bit + 1, out var walked);
        if (status != ArrayStatus.Done)
        {
            return status;
        }

        if (walked.NextStart <= bit)
        {
            return walked.End switch
            {
                ArrayWalkEnd.Complete => ArrayStatus.PastEnd,
                ArrayWalkEnd.Failed => ArrayStatus.Failed,
                _ => ArrayStatus.Incomplete,
            };
        }

        // The last checkpoint at or before the bit, then the last start in its block that is.
        long low = 0;
        long high = walked.Count >> 10;
        while (low < high)
        {
            var middle = (low + high + 1) >> 1;
            if (walked.Checkpoints[middle] <= bit)
            {
                low = middle;
            }
            else
            {
                high = middle - 1;
            }
        }

        {
            var found = this.BlockStarts(walked, low, out var valid, out var blockStatus);
            if (blockStatus != ArrayStatus.Done || found is not { } starts)
            {
                return blockStatus == ArrayStatus.Done ? ArrayStatus.Failed : blockStatus;
            }

            var from = 0;
            var to = Math.Min(valid, BlockSize) - 1;
            while (from < to)
            {
                var middle = (from + to + 1) >> 1;
                if (starts[middle] <= bit)
                {
                    from = middle;
                }
                else
                {
                    to = middle - 1;
                }
            }

            index = (low << 10) + from;
            return ArrayStatus.Done;
        }
    }

    /// <summary>
    /// The starts of the elements of block <paramref name="blockIndex"/> of the walk <paramref name="walked"/>,
    /// <paramref name="valid"/> of them (the last being where the next element starts): from the block
    /// the walk is in, a recent one, or stepped through now.
    /// </summary>
    private long[]? BlockStarts(Walk walked, long blockIndex, out int valid, out ArrayStatus status)
    {
        status = ArrayStatus.Done;
        var tailBlock = walked.Count >> 10;
        if (blockIndex == tailBlock)
        {
            valid = (int)(walked.Count & (BlockSize - 1)) + 1;
            return walked.Tail;
        }

        foreach (var block in Volatile.Read(ref this.recent))
        {
            if (block.Index == blockIndex)
            {
                valid = BlockSize + 1;
                return block.Starts;
            }
        }

        status = this.StepBlock(walked, blockIndex, out var made);
        valid = BlockSize + 1;
        return made;
    }

    /// <summary>The walk so far copied out as data, or null when it has found nothing worth keeping (no element, and not ended).</summary>
    internal Tree.KsIndexSnapshot.WalkRecord? DetachWalk()
    {
        var kept = Volatile.Read(ref this.walk);
        if (kept is null || (kept.Count == 0 && kept.End == ArrayWalkEnd.Open))
        {
            return null;
        }

        var checkpoints = new long[(kept.Count >> 10) + 1];
        Array.Copy(kept.Checkpoints, checkpoints, checkpoints.Length);
        var tail = new long[(kept.Count & (BlockSize - 1)) + 1];
        Array.Copy(kept.Tail, tail, tail.Length);
        return new Tree.KsIndexSnapshot.WalkRecord(checkpoints, tail, kept.Count, kept.NextStart, kept.End, kept.Error, kept.FailedInside);
    }

    /// <summary>
    /// Takes up a walk an earlier tree kept, when it is of an array that starts where this one does;
    /// otherwise ignores it. Only ever replaces nothing: a walk already made here is not discarded.
    /// </summary>
    internal void AdoptWalk(Tree.KsIndexSnapshot.WalkRecord record)
    {
        if (record.Checkpoints.Length == 0 || record.Checkpoints[0] != this.startBits || record.Tail.Length == 0)
        {
            return;
        }

        var checkpoints = new long[Math.Max(16, record.Checkpoints.Length)];
        Array.Copy(record.Checkpoints, checkpoints, record.Checkpoints.Length);
        var tail = new long[BlockSize + 1];
        Array.Copy(record.Tail, tail, record.Tail.Length);
        _ = this.Publish(new Walk(checkpoints, record.Count, record.NextStart, tail, record.End, record.Error, record.FailedInside));
    }

    /// <summary>How far the walk has got, without walking: the published snapshot, or the empty walk at the array's start.</summary>
    internal Walk CurrentWalk() => Volatile.Read(ref this.walk) ?? this.FirstWalk();

    private Walk FirstWalk()
    {
        var tail = new long[BlockSize + 1];
        tail[0] = this.startBits;
        return new Walk([this.startBits], 0, this.startBits, tail, ArrayWalkEnd.Open, null);
    }

    private ArrayStatus WalkForward(long wanted, long stopBits, Walk current, InProgress progress, out Walk snapshot)
    {
        snapshot = current;
        var checkpoints = current.Checkpoints;
        var tail = current.Tail;
        var states = current.States ?? (this.lookBack.IsAccelerated ? new LookBackState?[Math.Max(16, checkpoints.Length)] : null);
        var reached = current.Count;
        var next = current.NextStart;
        var end = ArrayWalkEnd.Open;
        KsError? failure = null;
        var stoppedForBytes = false;
        var stoppedForBudget = false;
        var failedInside = false;

        long total = long.MaxValue;
        if (this.plan.Repeat == RepeatKind.Count)
        {
            var known = this.EvaluateCount();
            if (!known.IsFinal)
            {
                return known.Unfinished;
            }

            if (known.Error is not null)
            {
                end = ArrayWalkEnd.Failed;
                failure = known.Error;
            }

            total = known.Number;
        }

        var context = new EvaluationContext(this.owner, this.startBits);
        IChildCache walkChildren = this.lookBack.IsAccelerated ? new FreshChildren(this.Attribute) : new TransientChildren(this.Attribute);
        LookBackWindow? window = null;
        if (this.lookBack.IsAccelerated)
        {
            var seeded = this.SeedWindow(current.Window, out window);
            if (seeded != ArrayStatus.Done)
            {
                return seeded;
            }

            progress.Window = window;
        }

        while (end == ArrayWalkEnd.Open && reached <= wanted && next < stopBits)
        {
            var start = next;
            context.CursorBits = start;
            context.Index = reached;
            context.Current = null;

            if (reached >= total)
            {
                end = ArrayWalkEnd.Complete;
                break;
            }

            if (!KsBudget.TrySpendStep())
            {
                stoppedForBudget = true;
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
                    end = ArrayWalkEnd.Complete;
                    break;
                }
            }

            var placement = ElementReader.Place(this.owner, this.plan, this.element, this.io, start, context, walkChildren, reached);
            if (placement.State is PlacementState.Incomplete or PlacementState.Pending)
            {
                stoppedForBytes = placement.State == PlacementState.Incomplete;
                stoppedForBudget = placement.State == PlacementState.Pending;
                break;
            }

            if (placement.State == PlacementState.Failed)
            {
                end = ArrayWalkEnd.Failed;
                failure = placement.Error;
                failedInside = placement.FailedInside;
                break;
            }

            if (placement.EndBits <= start && this.plan.Repeat == RepeatKind.ToEnd)
            {
                end = ArrayWalkEnd.Failed;
                failure = KsError.Expression("An element with no size repeats to the end of the stream, which it never reaches.");
                break;
            }

            var finished = false;
            if (this.plan.Repeat == RepeatKind.Until)
            {
                var read = ElementReader.ReadValidated(this.owner, this.plan, this.element, this.io, placement, context, walkChildren, reached, out var value, out var readError);
                if (read is ValueState.Incomplete or ValueState.Pending)
                {
                    stoppedForBytes = read == ValueState.Incomplete;
                    stoppedForBudget = read == ValueState.Pending;
                    break;
                }

                if (read != ValueState.Done)
                {
                    end = ArrayWalkEnd.Failed;
                    failure = readError ?? KsError.Expression("An element of the array could not be read to test its 'repeat-until'.");
                    break;
                }

                context.Current = value;
                context.CursorBits = placement.EndBits;
                var condition = context.Evaluate(this.plan.RepeatUntil!);
                context.Current = null;
                if (condition.Status is ExpressionStatus.Incomplete or ExpressionStatus.Pending)
                {
                    stoppedForBytes = condition.Status == ExpressionStatus.Incomplete;
                    stoppedForBudget = condition.Status == ExpressionStatus.Pending;
                    break;
                }

                if (!condition.IsDone)
                {
                    end = ArrayWalkEnd.Failed;
                    failure = KsObject.ErrorOf(condition, "The 'repeat-until' could not be evaluated.");
                    break;
                }

                finished = condition.Result.AsBoolean();
            }

            if (window is not null)
            {
                var stepped = this.StepWindow(window, reached, placement, context, walkChildren, out var windowError);
                if (stepped is ArrayStatus.Incomplete or ArrayStatus.Pending)
                {
                    stoppedForBytes = stepped == ArrayStatus.Incomplete;
                    stoppedForBudget = stepped == ArrayStatus.Pending;
                    break;
                }

                if (stepped == ArrayStatus.Failed)
                {
                    end = ArrayWalkEnd.Failed;
                    failure = windowError;
                    break;
                }
            }

            next = placement.EndBits;
            reached++;
            var slot = (int)(reached & (BlockSize - 1));
            tail[slot == 0 ? BlockSize : slot] = next;
            if (slot == 0)
            {
                // A block is done: its starts are kept as a recent block, and the next one begins here.
                this.Remember(new Block((reached >> 10) - 1, tail));
                var block = (int)(reached >> 10);
                if (block >= checkpoints.Length)
                {
                    var larger = new long[Math.Max(16, checkpoints.Length * 2)];
                    Array.Copy(checkpoints, larger, checkpoints.Length);
                    checkpoints = larger;
                }

                checkpoints[block] = next;
                if (states is not null)
                {
                    if (block >= states.Length)
                    {
                        Array.Resize(ref states, Math.Max(16, states.Length * 2));
                    }

                    states[block] = window!.Capture(reached, next, this.lookBack.ValueSlots.Length);
                }

                tail = new long[BlockSize + 1];
                tail[0] = next;
            }

            progress.Checkpoints = checkpoints;
            progress.Tail = tail;
            progress.Reached = reached;
            progress.NextStart = next;
            if (finished)
            {
                end = ArrayWalkEnd.Complete;
            }
        }

        var reachedWalk = new Walk(checkpoints, reached, next, tail, end, failure, failedInside)
        {
            States = states,
            Window = window?.Capture(reached, next, this.lookBack.ValueSlots.Length),
        };
        snapshot = end == ArrayWalkEnd.Failed && KsObject.IsTransient(failure) ? reachedWalk : this.Publish(reachedWalk);
        if (snapshot.End != ArrayWalkEnd.Open)
        {
            return ArrayStatus.Done;
        }

        return stoppedForBudget ? ArrayStatus.Pending : stoppedForBytes ? ArrayStatus.Incomplete : ArrayStatus.Done;
    }

    /// <summary>Where element <paramref name="index"/>, which the walk <paramref name="walked"/> has reached, starts: from the block it is in, or one stepped through for it.</summary>
    private ArrayStatus StartOf(Walk walked, long index, out long start)
    {
        var tailBase = (walked.Count >> 10) << 10;
        if (index >= tailBase)
        {
            start = walked.Tail[index - tailBase];
            return ArrayStatus.Done;
        }

        var wanted = index >> 10;
        foreach (var block in Volatile.Read(ref this.recent))
        {
            if (block.Index == wanted)
            {
                start = block.Starts[index & (BlockSize - 1)];
                return ArrayStatus.Done;
            }
        }

        if (Volatile.Read(ref this.stepping) is { } partial && partial.Index == wanted && (index & (BlockSize - 1)) <= partial.Filled)
        {
            start = partial.Starts[index & (BlockSize - 1)];
            return ArrayStatus.Done;
        }

        var stepped = this.StepBlock(walked, wanted, out var made);
        start = stepped == ArrayStatus.Done ? made![index & (BlockSize - 1)] : 0;
        return stepped;
    }

    /// <summary>
    /// Places the elements of block <paramref name="blockIndex"/> one after the other from its
    /// checkpoint, keeping where each starts as a recent block. Under a budget that runs out part
    /// way, the starts found so far are kept (<see cref="stepping"/>) and the next call carries on from them.
    /// </summary>
    private ArrayStatus StepBlock(Walk walked, long blockIndex, out long[]? starts)
    {
        starts = null;
        if (!KsObject.Enter())
        {
            return ArrayStatus.Failed;
        }

        var first = blockIndex << 10;
        var partial = Volatile.Read(ref this.stepping);
        var made = partial is not null && partial.Index == blockIndex ? partial.Starts : new long[BlockSize + 1];
        var done = partial is not null && partial.Index == blockIndex ? partial.Filled : 0;
        // A question an element's own expression asks about an element of this block this thread has placed is answered from here.
        var progress = new InProgress(this, walked) { StepBase = first, StepStarts = made, StepFilled = done };
        var outer = walking;
        walking = progress;
        try
        {
            if (done == 0)
            {
                made[0] = walked.Checkpoints[blockIndex];
            }

            var at = made[done];
            var context = new EvaluationContext(this.owner, at);
            var stepChildren = new TransientChildren(this.Attribute);
            var result = ArrayStatus.Done;
            for (var j = done; j < BlockSize; j++)
            {
                if (!KsBudget.TrySpendStep())
                {
                    result = ArrayStatus.Pending;
                    break;
                }

                context.CursorBits = at;
                context.Index = first + j;
                context.Current = null;
                var placement = ElementReader.Place(this.owner, this.plan, this.element, this.io, at, context, stepChildren, first + j);
                if (placement.State is PlacementState.Incomplete or PlacementState.Pending)
                {
                    result = placement.State == PlacementState.Incomplete ? ArrayStatus.Incomplete : ArrayStatus.Pending;
                    break;
                }

                if (placement.State != PlacementState.Placed && placement.State != PlacementState.Absent)
                {
                    return ArrayStatus.Failed;
                }

                at = placement.EndBits;
                made[j + 1] = at;
                done = j + 1;
                progress.StepFilled = done;
            }

            if (result != ArrayStatus.Done)
            {
                Volatile.Write(ref this.stepping, new Block(blockIndex, made, done));
                return result;
            }

            this.Remember(new Block(blockIndex, made, BlockSize));
            starts = made;
            return ArrayStatus.Done;
        }
        finally
        {
            walking = outer;
            KsObject.Leave();
        }
    }

    /// <summary>Keeps <paramref name="block"/> among the recent ones, dropping the oldest beyond <see cref="RecentBlockLimit"/>.</summary>
    private void Remember(Block block)
    {
        while (true)
        {
            var current = Volatile.Read(ref this.recent);
            foreach (var kept in current)
            {
                if (kept.Index == block.Index)
                {
                    return;
                }
            }

            var made = new Block[Math.Min(current.Length + 1, RecentBlockLimit)];
            made[0] = block;
            Array.Copy(current, 0, made, 1, made.Length - 1);
            if (Interlocked.CompareExchange(ref this.recent, made, current) == current)
            {
                return;
            }
        }
    }

    /// <summary>Keeps <paramref name="reached"/> unless another thread kept a walk that reached as far or further; returns the one kept.</summary>
    private Walk Publish(Walk reached)
    {
        while (true)
        {
            var current = Volatile.Read(ref this.walk);
            if (current is not null && (current.End != ArrayWalkEnd.Open || (reached.End == ArrayWalkEnd.Open && current.Count >= reached.Count)))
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
    private sealed class InProgress(KsArray array, Walk from)
    {
        public KsArray Array { get; } = array;

        public long[] Checkpoints { get; set; } = from.Checkpoints;

        public long[] Tail { get; set; } = from.Tail;

        public long Reached { get; set; } = from.Count;

        public long NextStart { get; set; } = from.NextStart;

        /// <summary>The look-back window of the walk, for a question about an element it has just placed.</summary>
        public LookBackWindow? Window { get; set; }

        /// <summary>For stepping through a block: where its first element is, the starts found, and how many elements have been placed.</summary>
        public long StepBase { get; set; }

        public long[]? StepStarts { get; set; }

        public int StepFilled { get; set; }
    }

    private sealed class CountMemo(long number, KsError? error)
    {
        /// <summary>What a count that has not arrived is: never kept.</summary>
        public static readonly CountMemo NotArrived = new(0, null) { Unfinished = ArrayStatus.Incomplete };

        /// <summary>What a count the budget did not reach is: never kept.</summary>
        public static readonly CountMemo Deferred = new(0, null) { Unfinished = ArrayStatus.Pending };

        public long Number { get; } = number;

        public KsError? Error { get; } = error;

        /// <summary>Why there is no answer yet, for the two that are not final; <see cref="ArrayStatus.Done"/> for a final one.</summary>
        public ArrayStatus Unfinished { get; private init; } = ArrayStatus.Done;

        public bool IsFinal => this.Unfinished == ArrayStatus.Done;
    }

    /// <summary>The starts of the <see cref="BlockSize"/> elements of one block, and where the next block starts.</summary>
    private sealed class Block(long index, long[] starts, int filled = BlockSize)
    {
        /// <summary>For an array with a constant look-back: what each element's looked-back value instances held, <c>ValueSlots.Length</c> to an element; null otherwise.</summary>
        public ValueMemo[]? Values { get; init; }

        public long Index { get; } = index;

        public long[] Starts { get; } = starts;

        /// <summary>How many elements of the block have their start in <see cref="Starts"/> and are followed by the next one's: all of them for a finished block.</summary>
        public int Filled { get; } = filled;
    }

    /// <summary>
    /// How far a walk has got, immutable: <c>Count</c> elements have been placed and element
    /// <c>Count</c> starts at <c>NextStart</c>. <c>Checkpoints[k]</c> is where element
    /// <c>k * BlockSize</c> starts, for every <c>k</c> up to <c>Count / BlockSize</c>; <c>Tail</c>
    /// holds the starts of the elements of the block the walk is in, from its first to element
    /// <c>Count</c>. Slots past those may hold what another walk wrote, which is harmless: every
    /// walk computes the same.
    /// </summary>
    internal sealed class Walk(long[] checkpoints, long count, long nextStart, long[] tail, ArrayWalkEnd end, KsError? error, bool failedInside = false)
    {
        /// <summary>For an array with a constant look-back: what the elements before <c>Count</c> that later ones read held, so a walk can resume.</summary>
        public LookBackState? Window { get; init; }

        /// <summary>For an array with a constant look-back: that, at each checkpoint (the entry for checkpoint <c>k</c> is at <c>k</c>).</summary>
        public LookBackState?[]? States { get; init; }

        public bool FailedInside { get; } = failedInside;

        public long[] Checkpoints { get; } = checkpoints;

        public long Count { get; } = count;

        public long NextStart { get; } = nextStart;

        public long[] Tail { get; } = tail;

        public ArrayWalkEnd End { get; } = end;

        public KsError? Error { get; } = error;
    }

    /// <summary>How a walk ended, or that it has not.</summary>
    internal enum ArrayWalkEnd : byte
    {
        Open,
        Complete,
        Failed,
    }
}

using System;
using System.Threading;
using Ksyrt.Attributes;
using Ksyrt.Budgets;
using Ksyrt.Expressions;
using Ksyrt.Streams;
using Ksyrt.Types;

namespace Ksyrt.Repeats;

/// <summary>
/// The look-back half of <see cref="KsArray"/>: elements that read earlier elements of their own
/// array. A constant look-back (<c>items[_index - 1].delta</c>) is carried by the checkpoints: each
/// keeps the last few elements' looked-back value instances, so a block is stepped through from its
/// checkpoint with a sliding window of the last elements' objects and no read ever recurses back to
/// the start of the array. Anything else the elements read of the array is forwards only.
/// </summary>
internal sealed partial class KsArray
{
    /// <summary>
    /// What an expression reading <c>array[index]</c> gets: for a constant look-back the element's
    /// object with its looked-back value instances already known - from the window of the walk this
    /// thread is stepping, else from the block stepped through for it; for an arbitrary one, the
    /// element after a forward pass has evaluated what the elements before it hold.
    /// </summary>
    private KsEvaluation LookBackElement(long index)
    {
        if (walking is { Window: { } window } running && ReferenceEquals(running.Array, this) && window.TryGet(index, out var inWindow))
        {
            return KsEvaluation.Done(KsValue.FromObject(inWindow));
        }

        if (!this.lookBack.IsAccelerated)
        {
            var forwarded = this.ForwardTo(index);
            if (forwarded != ValueState.Done)
            {
                return KsObject.ToEvaluation(forwarded, default, null);
            }

            var state = this.ReadElement(index, out var value, out var error);
            return KsObject.ToEvaluation(state, value, error);
        }

        if (index < 0)
        {
            return KsEvaluation.Failed($"The index {index} is before the start of the array.");
        }

        var status = this.Advance(index, long.MaxValue, out var walked);
        if (status != ArrayStatus.Done)
        {
            return status == ArrayStatus.Pending ? KsEvaluation.Pending : KsEvaluation.Incomplete;
        }

        if (index >= walked.Count)
        {
            return walked.End == ArrayWalkEnd.Failed && walked.Error is not null
                ? KsEvaluation.Failed(KsObject.IsTransient(walked.Error) ? KsObject.LimitFailure : new ExpressionFailure(walked.Error.Message, 0, 0))
                : KsEvaluation.Failed($"The index {index} is past the end of the array.");
        }

        var block = this.FindWindowedBlock(index);
        if (block is null)
        {
            var stepped = this.StepBlockWithWindow(walked, index >> 10, out block);
            if (stepped != ArrayStatus.Done)
            {
                return stepped switch
                {
                    ArrayStatus.Pending => KsEvaluation.Pending,
                    ArrayStatus.Incomplete => KsEvaluation.Incomplete,
                    _ => KsEvaluation.Failed(KsObject.LimitFailure),
                };
            }
        }

        var within = (int)(index & (BlockSize - 1));
        var count = this.lookBack.ValueSlots.Length;
        var stub = this.MakeStub(index, block!.Starts[within], block.Starts[within + 1], block.Values.AsSpan(within * count, count), out var made);
        return stub is null
            ? made == ArrayStatus.Pending ? KsEvaluation.Pending : KsEvaluation.Incomplete
            : KsEvaluation.Done(KsValue.FromObject(stub));
    }

    private Block? FindWindowedBlock(long index)
    {
        var wanted = index >> 10;
        foreach (var block in Volatile.Read(ref this.recent))
        {
            if (block.Index == wanted && block.Values is not null && block.Filled > (int)(index & (BlockSize - 1)))
            {
                return block;
            }
        }

        return null;
    }

    /// <summary>
    /// Makes sure the value instances the elements before <paramref name="index"/> are read for
    /// are evaluated, in order, each reading the ones before it from their memos: a forward pass over
    /// the array, kept in the objects it makes, so a read of element <i>n</i> that reads element
    /// <i>m &lt; n</i> finds it done. Under a budget it stops pending and the next call carries on.
    /// </summary>
    private ValueState ForwardTo(long index)
    {
        var next = Volatile.Read(ref this.forwardMark);
        for (var i = next; i < index; i++)
        {
            var state = this.ReadElement(i, out var value, out _);
            if (state is ValueState.Incomplete or ValueState.Pending)
            {
                return state;
            }

            if (state != ValueState.Done)
            {
                return ValueState.Done;
            }

            if (value.Kind == KsValueKind.Object && value.AsObject() is KsObject element)
            {
                foreach (var slot in this.lookBack.ValueSlots)
                {
                    var inner = element.ReadAttribute(element.Definition.Instances[Slots.IndexOf(slot)], out _, out _);
                    if (inner is ValueState.Incomplete or ValueState.Pending)
                    {
                        return inner;
                    }
                }
            }

            long seen;
            do
            {
                seen = Volatile.Read(ref this.forwardMark);
            }
            while (seen < i + 1 && Interlocked.CompareExchange(ref this.forwardMark, i + 1, seen) != seen);
        }

        return ValueState.Done;
    }

    /// <summary>A window with the objects of the elements a walk or a block step has just passed, seeded from <paramref name="state"/> when it resumes part way.</summary>
    private ArrayStatus SeedWindow(LookBackState? state, out LookBackWindow window)
    {
        window = new LookBackWindow(Math.Max(1, this.lookBack.Reach));
        if (state is null)
        {
            return ArrayStatus.Done;
        }

        var count = this.lookBack.ValueSlots.Length;
        for (var e = 0; e < state.Entries; e++)
        {
            var index = state.FirstIndex + e;
            var values = state.Values.AsSpan(e * count, count);
            var stub = this.MakeStub(index, state.Starts[e], state.Starts[e + 1], values, out var status);
            if (stub is null)
            {
                return status;
            }

            window.Push(new WindowEntry(index, state.Starts[e], state.Starts[e + 1], stub, values.ToArray()));
        }

        return ArrayStatus.Done;
    }

    /// <summary>
    /// An object for element <paramref name="index"/> from where and how long it is, with the value
    /// instances the look-back reads already published in its memos: it answers a read of them with
    /// no work, which is what stops the recursion.
    /// </summary>
    private KsObject? MakeStub(long index, long start, long end, ReadOnlySpan<ValueMemo> values, out ArrayStatus status)
    {
        status = ArrayStatus.Done;
        var placement = Placement.Placed(start, end, this.element.SizeMode == SizeMode.Expression ? (end - start) >> 3 : -1, this.element.Shape);
        var context = new EvaluationContext(this.owner, start) { Index = index };
        var made = ElementReader.GetChild(this.owner, this.element, this.element.Shape!, this.io, placement, context, new FreshChildren(this.Attribute), index, out var stopped);
        if (made is null)
        {
            status = stopped?.State == PlacementState.Pending ? ArrayStatus.Pending : stopped?.State == PlacementState.Incomplete ? ArrayStatus.Incomplete : ArrayStatus.Failed;
            return null;
        }

        for (var v = 0; v < values.Length; v++)
        {
            made.MemoOf(made.Definition.Instances[Slots.IndexOf(this.lookBack.ValueSlots[v])]).PublishValue(values[v]);
        }

        return made;
    }

    /// <summary>
    /// Takes element <paramref name="index"/>, just placed, into the window: makes its object and
    /// evaluates the value instances later elements read, each reading the elements before it
    /// from the window.
    /// </summary>
    private ArrayStatus StepWindow(LookBackWindow window, long index, in Placement placement, EvaluationContext context, IChildCache children, out KsError? error)
    {
        error = null;
        var obj = ElementReader.GetChild(this.owner, this.element, this.element.Shape!, this.io, placement, context, children, index, out var stopped);
        if (obj is null)
        {
            error = stopped?.Error;
            return stopped?.State switch
            {
                PlacementState.Pending => ArrayStatus.Pending,
                PlacementState.Incomplete => ArrayStatus.Incomplete,
                _ => ArrayStatus.Failed,
            };
        }

        var slots = this.lookBack.ValueSlots;
        var values = new ValueMemo[slots.Length];
        for (var v = 0; v < slots.Length; v++)
        {
            var attribute = obj.Definition.Instances[Slots.IndexOf(slots[v])];
            var state = obj.ReadAttribute(attribute, out _, out var readError);
            switch (state)
            {
                case ValueState.Incomplete:
                    return ArrayStatus.Incomplete;
                case ValueState.Pending:
                    return ArrayStatus.Pending;
            }

            if (obj.MemoOf(attribute).InstanceResult is not { } kept)
            {
                error = readError;
                return ArrayStatus.Failed;
            }

            values[v] = kept;
        }

        window.Push(new WindowEntry(index, placement.StartBits, placement.EndBits, obj, values));
        return ArrayStatus.Done;
    }

    /// <summary>
    /// Steps through block <paramref name="blockIndex"/> from its checkpoint with a window, keeping
    /// the starts and the looked-back values of its elements as a recent block. A budget that runs
    /// out part way loses the block's progress: a budget smaller than a block's worth of steps never
    /// finishes one, which is what a settle is for.
    /// </summary>
    private ArrayStatus StepBlockWithWindow(Walk walked, long blockIndex, out Block? block)
    {
        block = null;
        if (!KsObject.Enter())
        {
            return ArrayStatus.Failed;
        }

        var first = blockIndex << 10;
        var limit = (int)Math.Min(BlockSize, walked.Count - first);
        var made = new long[BlockSize + 1];
        var count = this.lookBack.ValueSlots.Length;
        var values = new ValueMemo[BlockSize * count];
        var progress = new InProgress(this, walked) { StepBase = first, StepStarts = made };
        var outer = walking;
        walking = progress;
        try
        {
            var seeded = this.SeedWindow(walked.States?[blockIndex], out var window);
            if (seeded != ArrayStatus.Done)
            {
                return seeded;
            }

            progress.Window = window;
            var at = walked.Checkpoints[blockIndex];
            made[0] = at;
            var context = new EvaluationContext(this.owner, at);
            var children = new FreshChildren(this.Attribute);
            for (var j = 0; j < limit; j++)
            {
                if (!KsBudget.TrySpendStep())
                {
                    return ArrayStatus.Pending;
                }

                context.CursorBits = at;
                context.Index = first + j;
                context.Current = null;
                var placement = ElementReader.Place(this.owner, this.plan, this.element, this.io, at, context, children, first + j);
                if (placement.State is PlacementState.Incomplete or PlacementState.Pending)
                {
                    return placement.State == PlacementState.Incomplete ? ArrayStatus.Incomplete : ArrayStatus.Pending;
                }

                if (placement.State != PlacementState.Placed)
                {
                    return ArrayStatus.Failed;
                }

                var stepped = this.StepWindow(window, first + j, placement, context, children, out _);
                if (stepped != ArrayStatus.Done)
                {
                    return stepped;
                }

                window.TryGetEntry(first + j, out var entry);
                entry!.Values.CopyTo(values, j * count);
                at = placement.EndBits;
                made[j + 1] = at;
                progress.StepFilled = j + 1;
            }

            block = new Block(blockIndex, made, limit) { Values = values };
            if (limit == BlockSize || walked.End != ArrayWalkEnd.Open)
            {
                this.Remember(block);
            }

            return ArrayStatus.Done;
        }
        finally
        {
            walking = outer;
            KsObject.Leave();
        }
    }

    /// <summary>One element in a window: where it lies, its object and what its looked-back value instances hold.</summary>
    internal sealed class WindowEntry(long index, long start, long end, KsObject obj, ValueMemo[] values)
    {
        public long Index { get; } = index;

        public long Start { get; } = start;

        public long End { get; } = end;

        public KsObject Obj { get; } = obj;

        public ValueMemo[] Values { get; } = values;
    }

    /// <summary>The last few elements a walk has passed, by index; one thread's, so it needs no care.</summary>
    internal sealed class LookBackWindow
    {
        private readonly int capacity;
        private readonly WindowEntry?[] ring;

        public LookBackWindow(int capacity)
        {
            this.capacity = capacity;
            this.ring = new WindowEntry?[capacity];
        }

        public void Push(WindowEntry entry) => this.ring[(int)(entry.Index % this.capacity)] = entry;

        public bool TryGetEntry(long index, out WindowEntry? entry)
        {
            entry = index >= 0 ? this.ring[(int)(index % this.capacity)] : null;
            if (entry is not null && entry.Index == index)
            {
                return true;
            }

            entry = null;
            return false;
        }

        public bool TryGet(long index, out KsObject obj)
        {
            if (this.TryGetEntry(index, out var entry))
            {
                obj = entry!.Obj;
                return true;
            }

            obj = null!;
            return false;
        }

        /// <summary>The window as data, for the checkpoint before element <paramref name="nextIndex"/>, which starts at <paramref name="nextStart"/>.</summary>
        public LookBackState Capture(long nextIndex, long nextStart, int valuesPerEntry)
        {
            var first = Math.Max(0, nextIndex - this.capacity);
            var entries = new System.Collections.Generic.List<WindowEntry>();
            for (var i = first; i < nextIndex; i++)
            {
                if (this.TryGetEntry(i, out var entry))
                {
                    entries.Add(entry!);
                }
                else
                {
                    entries.Clear();
                    first = i + 1;
                }
            }

            var starts = new long[entries.Count + 1];
            var values = new ValueMemo[entries.Count * valuesPerEntry];
            for (var e = 0; e < entries.Count; e++)
            {
                starts[e] = entries[e].Start;
                entries[e].Values.CopyTo(values, e * valuesPerEntry);
            }

            starts[entries.Count] = nextStart;
            return new LookBackState(nextIndex - entries.Count, starts, values);
        }
    }
}

/// <summary>
/// The last few elements before a place in an array, as data: where each starts, and what the value
/// instances later elements read held. Immutable; what a checkpoint keeps so a block can be stepped
/// through from it.
/// </summary>
/// <param name="firstIndex">The number of the first element described.</param>
/// <param name="starts">Where each starts, and then where the element after the last starts.</param>
/// <param name="values">The value instances' results, in the order the array's look-back lists them, a row to an element.</param>
internal sealed class LookBackState(long firstIndex, long[] starts, ValueMemo[] values)
{
    /// <summary>The number of the first element described.</summary>
    public long FirstIndex { get; } = firstIndex;

    /// <summary>Where each element starts, then where the one after the last does.</summary>
    public long[] Starts { get; } = starts;

    /// <summary>The value instances' results, a row to an element.</summary>
    public ValueMemo[] Values { get; } = values;

    /// <summary>How many elements are described.</summary>
    public int Entries => this.Starts.Length - 1;
}

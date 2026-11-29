using System;
using System.Threading;
using Ksyrt.Attributes;
using Ksyrt.Budgets;
using Ksyrt.Expressions;
using Ksyrt.Repeats;
using Ksyrt.Streams;
using Ksyrt.Tree;

namespace Ksyrt.Types;

/// <summary>
/// An instance of a user type at a place in a stream: its parameters and parent, and a memo per
/// attribute of what has been worked out about it - where it starts and ends, the object or
/// array it holds. Everything is filled in when asked for, and each memo is written once from a
/// pure function of the bytes and the spec, so objects are shared between threads with no locks
/// and two threads can only do the same work twice.
///
/// <para>An attribute is placed from the end of the one before it (the one place a <c>seq</c>
/// forces order), and that needs the previous attribute's <i>size</i>, not its contents. An
/// object is also what expressions read: it answers every slot of its type's scope
/// (<see cref="IExpressionRuntime"/>), and is what <c>obj.member</c> reads
/// (<see cref="IExpressionObject"/>).</para>
/// </summary>
internal sealed class KsObject : IExpressionObject, IExpressionRuntime
{
    /// <summary>
    /// How deeply reads may nest: an attribute whose size names another whose size names the
    /// first, a type that contains itself with no end. Each level is a handful of stack frames, so
    /// the limit keeps a spec's mistake - or a hostile input's recursion - from being a stack overflow.
    /// </summary>
    internal const int MaxNesting = 96;

    [ThreadStatic]
    private static int nesting;

    private const int UndecidedEndian = 3;

    private readonly MemberMemo?[] memos;
    private KsValue[] arguments;
    private KsStream io;
    private int endianState;
    private EvaluationContext? spareContext;

    /// <summary>Makes the object of <paramref name="definition"/> whose attributes start at <paramref name="startBits"/> of <paramref name="io"/>.</summary>
    /// <param name="definition">The type.</param>
    /// <param name="tree">The tree it is part of.</param>
    /// <param name="parent">The object it is an attribute of; null for the root, and for <c>parent: false</c>.</param>
    /// <param name="io">The stream it reads: its parent's, or a window of it when the attribute has a size.</param>
    /// <param name="startBits">Where its first attribute starts, in bits from the start of the input.</param>
    /// <param name="arguments">The values of its parameters, in order.</param>
    /// <param name="container">The object whose attribute this is, for the node's path; null for the root.</param>
    /// <param name="member">The attribute of <paramref name="container"/> it is the value of; null for the root.</param>
    /// <param name="elementIndex">Its place in the attribute's array; -1 when the attribute does not repeat.</param>
    /// <param name="isWalkScratch">Whether a walk recycles it: see <see cref="IsWalkScratch"/>.</param>
    /// <param name="root">What <c>_root</c> is for it; null for none (a type used from another spec that is not its spec's top-level one).</param>
    /// <param name="isRoot">Whether it is its own <c>_root</c>: the tree's root, or a top-level type used from another spec.</param>
    public KsObject(TypeDefinition definition, KsTree tree, KsObject? parent, KsStream io, long startBits, KsValue[] arguments, KsObject? container = null, AttributeDefinition? member = null, long elementIndex = -1, bool isWalkScratch = false, KsObject? root = null, bool isRoot = false)
    {
        this.Root = isRoot ? this : root;
        this.IsWalkScratch = isWalkScratch;
        this.Container = container;
        this.Member = member;
        this.ElementIndex = elementIndex;
        this.Definition = definition;
        this.Tree = tree;
        this.Parent = parent;
        this.io = io;
        this.StartBits = startBits;
        this.arguments = arguments;
        this.memos = new MemberMemo?[definition.Seq.Count + definition.Instances.Count];
    }

    /// <summary>
    /// Whether this object belongs to a walk, which moves it from element to element
    /// (<see cref="ResetTo"/>) instead of making an object for each, so walking a million elements
    /// allocates nothing per element. Such an object is reachable only from the one thread's walk
    /// that made it - nothing outside the walk can hold it - and so its memos need no
    /// compare-and-swap. Objects it makes while placed are scratch the same way.
    /// </summary>
    public bool IsWalkScratch { get; }

    /// <summary>
    /// What <c>_root</c> is: the object the whole read of its spec began with. Null - Kaitai's null - for a type
    /// used from another spec that is not that spec's top-level type: <c>_parent</c> and <c>_root</c> are
    /// passed between the types of one spec, never across specs.
    /// </summary>
    public KsObject? Root { get; }

    /// <summary>The object whose attribute this object is the value of; null for the root. Not always the <see cref="Parent"/>: <c>parent:</c> can name another.</summary>
    public KsObject? Container { get; }

    /// <summary>The attribute of <see cref="Container"/> this object is the value of; null for the root.</summary>
    public AttributeDefinition? Member { get; }

    /// <summary>Which element of the attribute's array this object is; -1 when the attribute does not repeat.</summary>
    public long ElementIndex { get; private set; }

    /// <summary>The type of the object.</summary>
    public TypeDefinition Definition { get; }

    /// <summary>The tree the object is part of.</summary>
    public KsTree Tree { get; }

    /// <summary>The object it is an attribute of; null for the root.</summary>
    public KsObject? Parent { get; private set; }

    /// <summary>Where its first attribute starts, in bits from the start of the input.</summary>
    public long StartBits { get; private set; }

    /// <summary>The stream the object reads (a copy: a stream is a value, and this one is never moved).</summary>
    public KsStream Io => this.io;

    /// <inheritdoc/>
    IExpressionUserType IExpressionObject.Type => this.Definition;

    /// <inheritdoc/>
    public KsEvaluation ReadMember(int slot) => this.ReadSlot(slot);

    /// <inheritdoc/>
    public KsEvaluation ReadName(int slot) => this.ReadSlot(slot);

    /// <summary>
    /// Moves a scratch object to the next element a walk reaches: every memo forgotten, the stream,
    /// start, parent and arguments the new element's. Only the walk that owns the object may call it.
    /// </summary>
    public void ResetTo(KsObject? parent, KsStream io, long startBits, KsValue[] arguments, long elementIndex)
    {
        this.Parent = parent;
        this.io = io;
        this.StartBits = startBits;
        this.arguments = arguments;
        this.ElementIndex = elementIndex;
        this.endianState = 0;
        foreach (var memo in this.memos)
        {
            (memo as ScratchMemo)?.Reset();
        }
    }

    /// <summary>
    /// An evaluation context at <paramref name="cursorBits"/> for this object: the one this object
    /// kept from last time when it is a scratch object (nothing else can be using it), otherwise a
    /// new one. Give it back with <see cref="ReturnContext"/>; forgetting only costs an allocation.
    /// </summary>
    public EvaluationContext RentContext(long cursorBits)
    {
        if (this.IsWalkScratch && this.spareContext is { } spare)
        {
            this.spareContext = null;
            spare.Reconfigure(cursorBits);
            return spare;
        }

        return new EvaluationContext(this, cursorBits);
    }

    /// <summary>Gives back a context from <see cref="RentContext"/>, to be used again by a scratch object.</summary>
    public void ReturnContext(EvaluationContext? context)
    {
        if (this.IsWalkScratch && context is not null)
        {
            this.spareContext = context;
        }
    }

    /// <summary>The memo of the attribute or instance <paramref name="attribute"/>, made on first use.</summary>
    public MemberMemo MemoOf(AttributeDefinition attribute) => this.MemoAt(attribute.IsInstance ? this.Definition.Seq.Count + attribute.Index : attribute.Index);

    /// <summary>
    /// The stream <paramref name="from"/> as a reader sees it with the cursor at <paramref name="bits"/>
    /// (from the start of the input): the byte holding that bit, with the bits of it before it
    /// already consumed, so a bit-sized read continues where the one before ended.
    /// </summary>
    public KsStream StreamAt(KsStream from, long bits) => this.StreamAt(from, bits, this.Definition.BitsAreLittleEndian);

    /// <summary>As <see cref="StreamAt(KsStream, long)"/>, consuming the leading bits in the bit order <paramref name="littleBits"/> says.</summary>
    public KsStream StreamAt(KsStream from, long bits, bool littleBits)
    {
        var stream = from;
        stream.Seek(Math.Max(0, (bits >> 3) - from.Start));
        var leading = (int)(bits & 7);
        if (leading != 0)
        {
            _ = littleBits ? stream.ReadBitsIntLe(leading, out _) : stream.ReadBitsIntBe(leading, out _);
        }

        return stream;
    }

    /// <summary>Places the <c>seq</c> attribute at <paramref name="index"/>, placing the ones before it first. Never reads what they hold.</summary>
    public Placement PlaceSeq(int index)
    {
        var memo = this.MemoAt(index);
        if (memo.TryGetPlacement(out var known))
        {
            return known;
        }

        if (!Enter())
        {
            return Placement.Failed(this.StartBits, Limit());
        }

        try
        {
            var first = index;
            while (first > 0 && !this.MemoAt(first - 1).TryGetPlacement(out _))
            {
                first--;
            }

            var previous = first == 0 ? null : this.MemoAt(first - 1).Placement;
            for (var k = first; k <= index; k++)
            {
                var attribute = this.Definition.Seq[k];
                var current = this.MemoAt(k);
                Placement placed;
                if (previous is { State: PlacementState.Failed } blocker)
                {
                    placed = Placement.Failed(blocker.EndBits, KsError.Blocked(attribute.Name, blocker.Error!));
                }
                else
                {
                    if (!KsBudget.TrySpendStep())
                    {
                        return Placement.Deferred;
                    }

                    placed = this.PlaceAttribute(attribute, current, this.io, previous?.EndBits ?? this.StartBits);
                    if (!placed.CanBeKept)
                    {
                        return placed;
                    }
                }

                previous = current.PublishPlacement(placed);
            }

            return previous!.Value;
        }
        finally
        {
            Leave();
        }
    }

    /// <summary>
    /// Where the <c>seq</c> attribute at <paramref name="index"/> starts, and whether it is there at
    /// all: placed with no length for an attribute that has one, absent when its <c>if</c> is false.
    /// What reading a repeated attribute needs - its elements are found from where it starts - without
    /// waiting for the walk to its end, which would make a failing last element hide all the others.
    /// </summary>
    public Placement StartOfSeq(int index)
    {
        var start = this.StartBits;
        if (index > 0)
        {
            var previous = this.PlaceSeq(index - 1);
            switch (previous.State)
            {
                case PlacementState.Incomplete or PlacementState.Pending:
                    return previous;
                case PlacementState.Failed:
                    return Placement.Failed(previous.EndBits, KsError.Blocked(this.Definition.Seq[index].Name, previous.Error!));
            }

            start = previous.EndBits;
        }

        var plan = this.Definition.Seq[index].GetPlan();
        if (plan.If is not null)
        {
            var stopped = ElementReader.CheckCondition(plan.If, new EvaluationContext(this, start), start, out var holds);
            if (stopped is { } stoppedStart)
            {
                return stoppedStart;
            }

            if (!holds)
            {
                return Placement.Absent(start);
            }
        }

        return Placement.Placed(start, start, -1, null);
    }

    /// <summary>Where the <c>seq</c> attribute at <paramref name="index"/> starts, as a placement whose start is that place; not placed when the attributes before it could not be.</summary>
    public Placement StartOfSeqAttribute(int index)
    {
        if (index == 0)
        {
            return Placement.Placed(this.StartBits, this.StartBits, -1, null);
        }

        var previous = this.PlaceSeq(index - 1);
        return previous.State == PlacementState.Placed || previous.State == PlacementState.Absent
            ? Placement.Placed(previous.EndBits, previous.EndBits, -1, null)
            : previous;
    }

    /// <summary>Places the whole <c>seq</c>: where the object ends, which an object that is not sized finds only by placing every attribute.</summary>
    public Placement PlaceAll()
        => this.Definition.Seq.Count == 0 ? Placement.Placed(this.StartBits, this.StartBits, -1, null) : this.PlaceSeq(this.Definition.Seq.Count - 1);

    /// <summary>
    /// Places a positioned instance, wherever its <c>pos</c> says in the stream its <c>io</c>
    /// names (the object's own by default). Independent of the <c>seq</c>.
    /// </summary>
    public Placement PlaceInstance(AttributeDefinition instance)
    {
        var memo = this.MemoOf(instance);
        if (memo.Placement is { } known)
        {
            return known;
        }

        if (!Enter())
        {
            return Placement.Failed(this.StartBits, Limit());
        }

        try
        {
            var plan = instance.GetPlan();
            var context = new EvaluationContext(this, this.StartBits) { SequenceCursor = this.CursorOf(instance) };
            Placement placed;
            if (plan.Problem is not null)
            {
                placed = Placement.Failed(this.StartBits, plan.Problem);
            }
            else
            {
                var holds = true;
                var stopped = plan.If is null ? null : ElementReader.CheckCondition(plan.If, context, this.StartBits, out holds);
                placed = stopped ?? (holds
                    ? this.PlaceInstanceAtItsPosition(instance, plan, memo, context)
                    : Placement.Absent(this.StartBits));
            }

            return placed.CanBeKept ? memo.PublishPlacement(placed) : placed;
        }
        finally
        {
            Leave();
        }
    }

    /// <summary>
    /// Reads the value of an attribute or instance of this object. Never throws and never
    /// blocks: a value that cannot be read is <see cref="ValueState.Failed"/> with its error, and
    /// one that needs bytes still to arrive is <see cref="ValueState.Incomplete"/>.
    /// </summary>
    public ValueState ReadAttribute(AttributeDefinition attribute, out KsValue value, out KsError? error)
    {
        value = default;
        error = null;
        var plan = attribute.GetPlan();
        if (plan.Problem is not null)
        {
            error = plan.Problem;
            return ValueState.Failed;
        }

        if (plan.Unsupported is not null)
        {
            error = plan.Unsupported;
            return ValueState.Failed;
        }

        if (attribute.IsValueInstance)
        {
            return this.ReadValueInstance(attribute, plan, out value, out error);
        }

        var placement = attribute.IsInstance
            ? this.PlaceInstance(attribute)
            : plan.Repeat != RepeatKind.None ? this.StartOfSeq(attribute.Index) : this.PlaceSeq(attribute.Index);
        switch (placement.State)
        {
            case PlacementState.Incomplete:
                return ValueState.Incomplete;
            case PlacementState.Pending:
                return ValueState.Pending;
            case PlacementState.Failed:
                if (plan.Repeat != RepeatKind.None || !ElementReader.IsPartiallyReadable(plan.Element!, placement))
                {
                    error = placement.Error;
                    return ValueState.Failed;
                }

                // An object whose end cannot be found is still an object: its first attributes read.
                placement = Placement.Placed(placement.StartBits, placement.StartBits, -1, plan.Element!.Shape);
                break;
            case PlacementState.Absent:
                return ValueState.Absent;
        }

        var memo = this.MemoOf(attribute);
        var stream = memo.Site?.Stream ?? this.io;
        if (plan.Repeat != RepeatKind.None)
        {
            value = KsValue.FromArray(this.GetArray(attribute, plan, memo, stream, placement.StartBits));
            return ValueState.Done;
        }

        var context = plan.NeedsContext ? new EvaluationContext(this, placement.StartBits) : null;
        return ElementReader.ReadValidated(this, plan, plan.Element!, stream, placement, context, memo, 0, out value, out error);
    }

    /// <summary>The array of a repeated attribute, made on first use.</summary>
    public KsArray GetArray(AttributeDefinition attribute, AttributePlan plan, MemberMemo memo, KsStream stream, long startBits)
    {
        if (memo.Array is { } known)
        {
            return known;
        }

        var made = new KsArray(this, attribute, plan, stream, startBits);
        if (!attribute.IsInstance && this.KeptPath is { } path && this.Tree.AdoptedWalk(path + "/" + attribute.Name) is { } record)
        {
            made.AdoptWalk(record);
        }

        return memo.PublishArray(made);
    }

    /// <summary>
    /// The path of this object when it is on the tree's kept spine - the root, or the object of a
    /// non-repeated <c>seq</c> attribute of one that is - which is what an index snapshot keys by;
    /// null for anything else (an element, an instance, a processed attribute's object - its offsets count in decoded bytes - or a scratch object).
    /// </summary>
    public string? KeptPath
    {
        get
        {
            if (this.IsWalkScratch || this.ElementIndex >= 0)
            {
                return null;
            }

            if (this.Container is null || this.Member is null)
            {
                return this.Parent is null && ReferenceEquals(this, this.Tree.RootObject) ? string.Empty : null;
            }

            return this.Member.IsInstance || this.Member.GetPlan().Process is not null || this.Container.KeptPath is not { } above ? null : above + "/" + this.Member.Name;
        }
    }

    /// <summary>The memo of the <c>seq</c> attribute <paramref name="index"/> if one has been made; never makes one.</summary>
    public MemberMemo? MemoIfMade(int index) => Volatile.Read(ref this.memos[index]);

    /// <summary>The value of the slot <paramref name="slot"/> as an expression sees it.</summary>
    public KsEvaluation ReadSlot(int slot)
    {
        var index = Slots.IndexOf(slot);
        switch (Slots.KindOf(slot))
        {
            case Slots.Seq when index < this.Definition.Seq.Count:
                return this.Evaluation(this.Definition.Seq[index]);
            case Slots.Instance when index < this.Definition.Instances.Count:
                return this.Evaluation(this.Definition.Instances[index]);
            case Slots.SeqSize when index < this.Definition.Seq.Count:
                return SizeEvaluation(this.PlaceSeq(index));
            case Slots.InstanceSize when index < this.Definition.Instances.Count:
                return SizeEvaluation(this.PlaceInstance(this.Definition.Instances[index]));
            case Slots.Param when index < this.arguments.Length:
                return KsEvaluation.Done(this.arguments[index]);
            case Slots.Param:
                return KsEvaluation.Failed($"The parameter '{this.Definition.Params[index].Name}' was not given a value.");
        }

        if (slot == Slots.Io)
        {
            return KsEvaluation.Done(KsValue.FromStream(new KsStreamValue(this.StreamAt(this.io, this.StartBits))));
        }

        if (slot == Slots.Root)
        {
            return this.Root is { } root ? KsEvaluation.Done(KsValue.FromObject(root)) : Absence.Evaluation;
        }

        if (slot == Slots.Parent)
        {
            return this.Parent is { } parent ? KsEvaluation.Done(KsValue.FromObject(parent)) : Absence.Evaluation;
        }

        if (slot == Slots.IsLittleEndian)
        {
            return this.GetEndian(out var little, out _) switch
            {
                ValueState.Done => KsEvaluation.Done(KsValue.FromBoolean(little)),
                ValueState.Incomplete => KsEvaluation.Incomplete,
                ValueState.Pending => KsEvaluation.Pending,
                _ => KsEvaluation.Failed("The byte order could not be decided."),
            };
        }

        if (slot == Slots.SelfSize)
        {
            var whole = this.PlaceAll();
            return whole.State == PlacementState.Placed
                ? KsEvaluation.Done(KsValue.FromInt64(((whole.EndBits + 7) >> 3) - (this.StartBits >> 3)))
                : SizeEvaluation(whole);
        }

        return KsEvaluation.Failed("The name has no value here.");
    }

    /// <summary>
    /// How this object reads numbers that name no byte order: the type's <c>meta/endian</c>, or the
    /// case its <c>switch-on</c> matches (evaluated once and kept), or its parent's when the
    /// switch is declared by a type this one is written inside.
    /// </summary>
    public ValueState GetEndian(out bool little, out KsError? error)
    {
        little = false;
        error = null;
        var plan = this.Definition.Endianness;
        if (plan.Spec is null)
        {
            error = Undecided("The type gives no byte order: it needs 'meta/endian' or a 'le' or 'be' type.");
            return ValueState.Failed;
        }

        if (plan.Spec.Fixed is { } order)
        {
            little = order == Specs.SpecByteOrder.Little;
            return ValueState.Done;
        }

        var known = Volatile.Read(ref this.endianState);
        if (known != 0)
        {
            little = known == 1;
            if (known == UndecidedEndian)
            {
                error = Undecided("No case of the byte-order switch matched.");
                return ValueState.Failed;
            }

            return ValueState.Done;
        }

        if (!ReferenceEquals(plan.Definer, this.Definition))
        {
            if (this.Parent is null)
            {
                error = Undecided("The type inherits a switched byte order from a parent it does not have.");
                return ValueState.Failed;
            }

            return this.Parent.GetEndian(out little, out error);
        }

        if (plan.Problem is not null || plan.On is null)
        {
            error = KsError.Spec(plan.Problem ?? "The byte-order switch does not compile.");
            return ValueState.Failed;
        }

        var context = new EvaluationContext(this, this.StartBits);
        var on = context.Evaluate(plan.On);
        if (!on.IsDone)
        {
            if (on.Status is ExpressionStatus.Incomplete or ExpressionStatus.Pending)
            {
                return on.Status == ExpressionStatus.Pending ? ValueState.Pending : ValueState.Incomplete;
            }

            error = KsObject.ErrorOf(on, "The byte-order switch could not be evaluated.");
            return ValueState.Failed;
        }

        context.On = on.Result;
        for (var i = 0; i < plan.Keys.Length; i++)
        {
            var key = context.Evaluate(plan.Keys[i]);
            if (!key.IsDone)
            {
                if (key.Status is ExpressionStatus.Incomplete or ExpressionStatus.Pending)
                {
                    return key.Status == ExpressionStatus.Pending ? ValueState.Pending : ValueState.Incomplete;
                }

                error = KsObject.ErrorOf(key, "A byte-order case could not be evaluated.");
                return ValueState.Failed;
            }

            if (ElementReader.SwitchMatches(on.Result, key.Result))
            {
                little = plan.Little[i];
                Volatile.Write(ref this.endianState, little ? 1 : 2);
                return ValueState.Done;
            }
        }

        if (plan.HasElse)
        {
            little = plan.ElseLittle;
            Volatile.Write(ref this.endianState, little ? 1 : 2);
            return ValueState.Done;
        }

        Volatile.Write(ref this.endianState, UndecidedEndian);
        error = Undecided("No case of the byte-order switch matched.");
        return ValueState.Failed;
    }

    /// <summary>The failure an evaluation gives when nesting is too deep, one instance so a caller can tell it from a failure of the format by reference.</summary>
    internal static readonly ExpressionFailure LimitFailure = new("Reading this needs more nested reads than the limit allows.", 0, 0);

    /// <summary>The error a failed evaluation stands for: the nesting limit when it was that, otherwise an expression error.</summary>
    internal static KsError ErrorOf(KsEvaluation evaluation, string fallback)
        => ReferenceEquals(evaluation.Failure, LimitFailure) ? Limit() : KsError.Expression(evaluation.Failure?.Message ?? fallback);

    /// <summary>
    /// Whether <paramref name="error"/> came from the nesting limit, which depends on how deep a read
    /// happened to be when it was asked for and so is never kept: asked again from shallower it may succeed.
    /// </summary>
    internal static bool IsTransient(KsError? error) => error is not null && (error.Kind == KsErrorKind.Limit || error.Cause?.Kind == KsErrorKind.Limit);

    /// <summary>Turns a read's outcome into the evaluation an expression gets.</summary>
    internal static KsEvaluation ToEvaluation(ValueState state, KsValue value, KsError? error) => state switch
    {
        ValueState.Done => KsEvaluation.Done(value),
        ValueState.Absent => Absence.Evaluation,
        ValueState.Incomplete => KsEvaluation.Incomplete,
        ValueState.Pending => KsEvaluation.Pending,
        _ => error?.Kind == KsErrorKind.Limit ? KsEvaluation.Failed(LimitFailure) : KsEvaluation.Failed(error?.Message ?? "The value could not be read."),
    };

    /// <summary>Counts one more level of nesting on this thread; false when there is no more room.</summary>
    internal static bool Enter()
    {
        if (nesting >= MaxNesting)
        {
            return false;
        }

        nesting++;
        return true;
    }

    /// <summary>Gives back the level <see cref="Enter"/> took.</summary>
    internal static void Leave() => nesting--;

    /// <summary>The error for nesting that is too deep.</summary>
    internal static KsError Limit()
        => new(KsErrorKind.Limit, "NestingTooDeep", "Reading this needs more nested reads than the limit allows: a size, count or type that depends on itself, or a format nested too deeply.");

    private static KsError Undecided(string message) => new(KsErrorKind.UndecidedEndianness, "UndecidedEndiannessError", message);

    private static KsEvaluation SizeEvaluation(Placement placement) => placement.State switch
    {
        PlacementState.Placed => KsEvaluation.Done(KsValue.FromInt64(placement.EndByte - placement.StartByte)),
        PlacementState.Absent => KsEvaluation.Done(KsValue.FromInt64(0)),
        PlacementState.Incomplete => KsEvaluation.Incomplete,
        PlacementState.Pending => KsEvaluation.Pending,
        _ => KsEvaluation.Failed(placement.Error?.Message ?? "The attribute could not be placed."),
    };

    /// <summary>Where the stream is for <c>_io.pos</c> in an instance's expressions; see <see cref="EvaluationContext.SequenceCursor"/>.</summary>
    private int CursorOf(AttributeDefinition instance)
    {
        var first = this.Definition.FirstSeqReaderOf(instance.Index);
        return first < 0 ? EvaluationContext.AfterSequence : first;
    }

    private MemberMemo MemoAt(int index)
    {
        var memo = Volatile.Read(ref this.memos[index]);
        if (memo is not null)
        {
            return memo;
        }

        var attribute = index < this.Definition.Seq.Count ? this.Definition.Seq[index] : this.Definition.Instances[index - this.Definition.Seq.Count];
        var made = this.IsWalkScratch ? new ScratchMemo(attribute) : new MemberMemo(attribute);
        return Interlocked.CompareExchange(ref this.memos[index], made, null) ?? made;
    }

    private KsEvaluation Evaluation(AttributeDefinition attribute)
    {
        var state = this.ReadAttribute(attribute, out var value, out var error);
        return ToEvaluation(state, value, error);
    }

    private Placement PlaceAttribute(AttributeDefinition attribute, MemberMemo memo, KsStream stream, long startBits)
    {
        var plan = attribute.GetPlan();
        if (plan.Problem is not null)
        {
            return Placement.Failed(startBits, plan.Problem);
        }

        var context = plan.NeedsContext ? this.RentContext(startBits) : null;
        try
        {
            if (plan.If is not null)
            {
                var stopped = ElementReader.CheckCondition(plan.If, context!, startBits, out var holds);
                if (stopped is { } stoppedPlacement)
                {
                    return stoppedPlacement;
                }

                if (!holds)
                {
                    return Placement.Absent(startBits);
                }
            }

            return this.PlaceHere(attribute, plan, memo, stream, startBits, context);
        }
        finally
        {
            this.ReturnContext(context);
        }
    }

    private Placement PlaceHere(AttributeDefinition attribute, AttributePlan plan, MemberMemo memo, KsStream stream, long startBits, EvaluationContext? context)
    {
        if (plan.Repeat == RepeatKind.None)
        {
            return ElementReader.Place(this, plan, plan.Element!, stream, startBits, context, memo, 0);
        }

        var array = this.GetArray(attribute, plan, memo, stream, startBits);
        return array.PlaceAll();
    }

    private Placement PlaceInstanceAtItsPosition(AttributeDefinition instance, AttributePlan plan, MemberMemo memo, EvaluationContext context)
    {
        var site = memo.Site;
        if (site is null)
        {
            var stream = this.io;
            if (plan.Stream is not null)
            {
                var evaluation = context.Evaluate(plan.Stream);
                if (!evaluation.IsDone)
                {
                    return evaluation.Status is ExpressionStatus.Incomplete or ExpressionStatus.Pending
                        ? Placement.Waiting(evaluation.Status)
                        : Placement.Failed(this.StartBits, KsObject.ErrorOf(evaluation, "The 'io' could not be evaluated."));
                }

                if (evaluation.Result.AsStream() is not KsStreamValue streamValue)
                {
                    return Placement.Failed(this.StartBits, KsError.Expression("The 'io' is not a stream of this input."));
                }

                stream = streamValue.Stream;
            }

            long startBits;
            if (plan.Position is { } position)
            {
                var evaluation = context.Evaluate(position);
                if (!evaluation.IsDone)
                {
                    return evaluation.Status is ExpressionStatus.Incomplete or ExpressionStatus.Pending
                        ? Placement.Waiting(evaluation.Status)
                        : Placement.Failed(this.StartBits, KsObject.ErrorOf(evaluation, "The 'pos' could not be evaluated."));
                }

                if (!evaluation.Result.TryGetInt64(out var offset) || offset < 0)
                {
                    return Placement.Failed(this.StartBits, KsError.Expression($"The 'pos' ({evaluation.Result}) is not a position in the stream."));
                }

                startBits = (stream.Start + offset) * 8;
            }
            else
            {
                if (plan.Stream is null)
                {
                    // No pos and no io: where a compiled parser finds the stream when it reads this instance, which is
                    // what _io.pos is in an instance's expressions - at the start of the first seq attribute that needs
                    // it, otherwise at the end of the seq. A function of the spec, never of what was read first.
                    var here = context.ReadName(Slots.Io);
                    if (!here.IsDone)
                    {
                        return here.Status is ExpressionStatus.Incomplete or ExpressionStatus.Pending
                            ? Placement.Waiting(here.Status)
                            : Placement.Failed(this.StartBits, KsObject.ErrorOf(here, "The position of the stream could not be worked out."));
                    }

                    stream = ((KsStreamValue)here.Result.AsStream()).Stream;
                }

                startBits = stream.Offset * 8;
            }

            // Only when both are known: anything not final above published nothing.
            site = memo.PublishSite(new InstanceSite(stream, startBits));
        }

        return this.PlaceHere(instance, plan, memo, site.Stream, site.StartBits, context);
    }

    private ValueState ReadValueInstance(AttributeDefinition attribute, AttributePlan plan, out KsValue value, out KsError? error)
    {
        value = default;
        error = null;
        var memo = this.MemoOf(attribute);
        if (memo.InstanceResult is { } known)
        {
            value = known.Result;
            error = known.Error;
            return known.State;
        }

        if (!Enter())
        {
            error = Limit();
            return ValueState.Failed;
        }

        try
        {
            var context = new EvaluationContext(this, this.StartBits) { SequenceCursor = this.CursorOf(attribute) };
            if (plan.If is not null)
            {
                var stopped = ElementReader.CheckCondition(plan.If, context, this.StartBits, out var holds);
                if (stopped is { } notDecided)
                {
                    error = notDecided.Error;
                    return notDecided.State switch
                    {
                        PlacementState.Incomplete => ValueState.Incomplete,
                        PlacementState.Pending => ValueState.Pending,
                        _ => ValueState.Failed,
                    };
                }

                if (!holds)
                {
                    memo.PublishValue(ValueMemo.Absent());
                    return ValueState.Absent;
                }
            }

            var evaluation = context.Evaluate(plan.ValueExpression!);
            switch (evaluation.Status)
            {
                case ExpressionStatus.Done:
                    value = evaluation.Result;
                    if (plan.Enum is not null && value.Kind == KsValueKind.Integer)
                    {
                        value = KsValue.FromEnum(plan.Enum, value);
                    }

                    var published = memo.PublishValue(ValueMemo.Done(value));
                    value = published.Result;
                    return ValueState.Done;
                case ExpressionStatus.Incomplete:
                    return ValueState.Incomplete;
                case ExpressionStatus.Pending:
                    return ValueState.Pending;
                default:
                    if (ReferenceEquals(evaluation.Failure, Absence.Failure))
                    {
                        // Reading something absent, as Kaitai's null: the instance has no value either.
                        memo.PublishValue(ValueMemo.Absent());
                        return ValueState.Absent;
                    }

                    error = ErrorOf(evaluation, "The value could not be evaluated.");
                    if (!IsTransient(error))
                    {
                        memo.PublishValue(ValueMemo.Failed(error));
                    }

                    return ValueState.Failed;
            }
        }
        finally
        {
            Leave();
        }
    }
}

using System.Threading;
using Ksyrt.Expressions;
using Ksyrt.Repeats;
using Ksyrt.Streams;

namespace Ksyrt.Types;

/// <summary>
/// Somewhere a user-type object made for an attribute is kept, so asking for it twice gives the
/// same object - and with it everything that object has already worked out.
/// </summary>
internal interface IChildCache
{
    /// <summary>The attribute whose elements the objects are.</summary>
    Attributes.AttributeDefinition Attribute { get; }

    /// <summary>The object kept for element <paramref name="index"/>, or null when none has been made.</summary>
    KsObject? FindChild(long index);

    /// <summary>Keeps <paramref name="child"/> for element <paramref name="index"/> unless another thread kept one first; returns the one kept.</summary>
    KsObject AddChild(long index, KsObject child);

    /// <summary>What decoding the processed attribute's element <paramref name="index"/> came to, or null when it has not been decoded (or this cache keeps no such thing for it).</summary>
    Processing.ProcessedStream? FindProcessed(long index);

    /// <summary>Keeps the decoding of element <paramref name="index"/> unless another thread kept one first; returns the one kept.</summary>
    Processing.ProcessedStream KeepProcessed(long index, Processing.ProcessedStream made);
}

/// <summary>
/// What a walk places elements with, so that finding where a million elements end does not keep a
/// million objects: it keeps nothing, except the one object it recycles. Each walk makes its own
/// (a walk is one thread's), and the object of an element is made again, from the same bytes, when
/// something asks for that element through the array's own cache.
/// </summary>
/// <param name="attribute">The attribute whose elements the objects are.</param>
internal sealed class TransientChildren(Attributes.AttributeDefinition attribute) : IChildCache
{
    private Processing.LastProcessed lastProcessed;

    /// <summary>The object the walk recycles for each element: made for the first, moved to the start of each after.</summary>
    public KsObject? Element { get; private set; }

    /// <inheritdoc/>
    public Attributes.AttributeDefinition Attribute { get; } = attribute;

    /// <inheritdoc/>
    public KsObject? FindChild(long index) => null;

    /// <inheritdoc/>
    public KsObject AddChild(long index, KsObject child)
    {
        this.Element = child;
        return child;
    }

    /// <inheritdoc/>
    public Processing.ProcessedStream? FindProcessed(long index) => this.lastProcessed.Find(index);

    /// <inheritdoc/>
    public Processing.ProcessedStream KeepProcessed(long index, Processing.ProcessedStream made) => this.lastProcessed.Keep(index, made);
}

/// <summary>
/// Where a positioned instance reads: the stream its <c>io</c> names and the bit its <c>pos</c>
/// gives. Immutable and published whole, so a reader that sees it sees both.
/// </summary>
/// <param name="stream">The stream (a copy: a stream is a value).</param>
/// <param name="startBits">Where the instance starts, in bits from the start of the input.</param>
internal sealed class InstanceSite(KsStream stream, long startBits)
{
    /// <summary>The stream the instance reads.</summary>
    public KsStream Stream { get; } = stream;

    /// <summary>Where the instance starts, in bits from the start of the input.</summary>
    public long StartBits { get; } = startBits;
}

/// <summary>
/// A cache that makes a new object for every element and remembers only the last: what the
/// look-back walk of an array places with, because it keeps the objects of the last few elements
/// (a window) and so cannot move one object along as a plain walk does.
/// </summary>
/// <param name="attribute">The attribute whose elements the objects are.</param>
internal sealed class FreshChildren(Attributes.AttributeDefinition attribute) : IChildCache
{
    private Processing.LastProcessed lastProcessed;

    /// <summary>The object made last.</summary>
    public KsObject? Last { get; private set; }

    /// <inheritdoc/>
    public Attributes.AttributeDefinition Attribute { get; } = attribute;

    /// <inheritdoc/>
    public KsObject? FindChild(long index) => this.Last is { } last && last.ElementIndex == index ? last : null;

    /// <inheritdoc/>
    public KsObject AddChild(long index, KsObject child)
    {
        this.Last = child;
        return child;
    }

    /// <inheritdoc/>
    public Processing.ProcessedStream? FindProcessed(long index) => this.lastProcessed.Find(index);

    /// <inheritdoc/>
    public Processing.ProcessedStream KeepProcessed(long index, Processing.ProcessedStream made) => this.lastProcessed.Keep(index, made);
}

/// <summary>A placement kept in a memo: boxed once, when it is published.</summary>
internal sealed class PlacementBox(Placement kept)
{
    /// <summary>The placement.</summary>
    public Placement Kept { get; } = kept;
}

/// <summary>
/// What an object has worked out about one of its attributes or instances: where it lies, the
/// object or array it holds, a value instance's result. Each is written once, immutable, from a
/// pure function of the bytes and the spec - so a race between two threads can only do the work
/// twice - and never read under a lock.
/// </summary>
internal class MemberMemo(Attributes.AttributeDefinition attribute) : IChildCache
{
    private PlacementBox? placement;
    private object? child;
    private ValueMemo? value;

    private InstanceSite? site;
    private Processing.ProcessedStream? processed;

    /// <summary>Where a positioned instance reads: its stream and start, published whole once both are worked out; null before then.</summary>
    public InstanceSite? Site => Volatile.Read(ref this.site);

    /// <summary>Keeps the site unless one is kept; returns the one kept.</summary>
    public InstanceSite PublishSite(InstanceSite made) => Interlocked.CompareExchange(ref this.site, made, null) ?? made;

    /// <summary>Where the member lies, once placed; null before then.</summary>
    public virtual Placement? Placement => Volatile.Read(ref this.placement)?.Kept;

    /// <summary>Whether the member has been placed, with where in <paramref name="kept"/>: <see cref="Placement"/> without a nullable copy of the struct.</summary>
    public virtual bool TryGetPlacement(out Placement kept)
    {
        var box = Volatile.Read(ref this.placement);
        kept = box is null ? default : box.Kept;
        return box is not null;
    }

    /// <summary>The array of a repeated member; null before it is made or when the member does not repeat.</summary>
    public KsArray? Array => Volatile.Read(ref this.child) as KsArray;

    /// <summary>A value instance's result, once evaluated.</summary>
    public ValueMemo? InstanceResult => Volatile.Read(ref this.value);

    /// <inheritdoc/>
    public Attributes.AttributeDefinition Attribute { get; } = attribute;

    /// <summary>Keeps the placement unless one is kept; returns the one kept.</summary>
    public virtual Placement PublishPlacement(Placement made)
        => (Interlocked.CompareExchange(ref this.placement, new PlacementBox(made), null) ?? this.placement!).Kept;

    /// <summary>Keeps the array unless one is kept; returns the one kept.</summary>
    public KsArray PublishArray(KsArray made) => Interlocked.CompareExchange(ref this.child, made, null) as KsArray ?? made;

    /// <summary>Keeps the value unless one is kept; returns the one kept.</summary>
    public ValueMemo PublishValue(ValueMemo made) => Interlocked.CompareExchange(ref this.value, made, null) ?? made;

    /// <inheritdoc/>
    public KsObject? FindChild(long index) => Volatile.Read(ref this.child) as KsObject;

    /// <inheritdoc/>
    public KsObject AddChild(long index, KsObject made) => Interlocked.CompareExchange(ref this.child, made, null) as KsObject ?? made;

    /// <inheritdoc/>
    public Processing.ProcessedStream? FindProcessed(long index) => Volatile.Read(ref this.processed);

    /// <inheritdoc/>
    public Processing.ProcessedStream KeepProcessed(long index, Processing.ProcessedStream made) => Interlocked.CompareExchange(ref this.processed, made, null) ?? made;

    /// <summary>Forgets what a walk's scratch memo knew; see <see cref="ScratchMemo"/>.</summary>
    protected void ForgetAll(out KsObject? forgottenObject)
    {
        this.placement = null;
        this.site = null;
        forgottenObject = this.child as KsObject;
        this.child = null;
        this.value = null;
        this.processed = null;
    }
}

/// <summary>
/// The memo of an object a walk recycles (<see cref="KsObject.IsWalkScratch"/>): the one exception
/// to "written once". The walk that owns the object is the only thread that can reach it, and moves
/// it to the next element by <see cref="Reset"/>, which keeps the memo and the object it made so a
/// walk allocates nothing per element. Its placement lives inline, not boxed, because it will not be kept.
/// </summary>
internal sealed class ScratchMemo(Attributes.AttributeDefinition attribute) : MemberMemo(attribute)
{
    private Placement scratchPlacement;
    private bool hasScratchPlacement;

    /// <summary>The object this memo held before its last <see cref="Reset"/>, for the walk to move rather than make again; null when there is none.</summary>
    public KsObject? Spare { get; private set; }

    /// <inheritdoc/>
    public override bool TryGetPlacement(out Placement kept)
    {
        kept = this.scratchPlacement;
        return this.hasScratchPlacement;
    }

    /// <inheritdoc/>
    public override Placement? Placement => this.hasScratchPlacement ? this.scratchPlacement : null;

    /// <inheritdoc/>
    public override Placement PublishPlacement(Placement made)
    {
        if (this.hasScratchPlacement)
        {
            return this.scratchPlacement;
        }

        this.scratchPlacement = made;
        this.hasScratchPlacement = true;
        return made;
    }

    /// <summary>Forgets everything, keeping the object it held as <see cref="Spare"/>.</summary>
    public void Reset()
    {
        this.hasScratchPlacement = false;
        this.ForgetAll(out var forgotten);
        if (forgotten is not null)
        {
            this.Spare = forgotten;
        }
    }
}

/// <summary>A value instance's final result: its value, or the error that is its answer.</summary>
internal sealed class ValueMemo
{
    private ValueMemo(ValueState state, KsValue value, Budgets.KsError? error)
    {
        this.State = state;
        this.Result = value;
        this.Error = error;
    }

    /// <summary>Done, Absent or Failed; never Incomplete, which is not kept.</summary>
    public ValueState State { get; }

    /// <summary>The value, when <see cref="State"/> is Done.</summary>
    public KsValue Result { get; }

    /// <summary>The error, when <see cref="State"/> is Failed.</summary>
    public Budgets.KsError? Error { get; }

    /// <summary>A value.</summary>
    public static ValueMemo Done(KsValue value) => new(ValueState.Done, value, null);

    /// <summary>No value, by the instance's <c>if</c>.</summary>
    public static ValueMemo Absent() => new(ValueState.Absent, default, null);

    /// <summary>A final failure.</summary>
    public static ValueMemo Failed(Budgets.KsError error) => new(ValueState.Failed, default, error);
}

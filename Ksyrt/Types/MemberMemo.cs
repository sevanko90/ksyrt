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
}

/// <summary>
/// A cache that keeps nothing: what a walk places elements with, so that finding where a million
/// elements end does not keep a million objects. The object of an element is made again, from the
/// same bytes, when something asks for that element.
/// </summary>
/// <param name="attribute">The attribute whose elements the objects are.</param>
internal sealed class TransientChildren(Attributes.AttributeDefinition attribute) : IChildCache
{
    /// <inheritdoc/>
    public Attributes.AttributeDefinition Attribute { get; } = attribute;

    /// <inheritdoc/>
    public KsObject? FindChild(long index) => null;

    /// <inheritdoc/>
    public KsObject AddChild(long index, KsObject child) => child;
}

/// <summary>
/// What an object has worked out about one of its attributes or instances: where it lies, the
/// object or array it holds, a value instance's result. Each is written once, immutable, from a
/// pure function of the bytes and the spec - so a race between two threads can only do the work
/// twice - and never read under a lock.
/// </summary>
internal sealed class MemberMemo(Attributes.AttributeDefinition attribute) : IChildCache
{
    private Placement? placement;
    private object? child;
    private ValueMemo? value;

    /// <summary>The stream a positioned instance reads from (its <c>io</c>); written before <see cref="Placement"/> is.</summary>
    public KsStream InstanceStream;

    /// <summary>Whether <see cref="InstanceStream"/> is set.</summary>
    public bool HasInstanceStream;

    /// <summary>Where the member lies, once placed; null before then.</summary>
    public Placement? Placement => Volatile.Read(ref this.placement);

    /// <summary>The array of a repeated member; null before it is made or when the member does not repeat.</summary>
    public KsArray? Array => Volatile.Read(ref this.child) as KsArray;

    /// <summary>A value instance's result, once evaluated.</summary>
    public ValueMemo? InstanceResult => Volatile.Read(ref this.value);

    /// <summary>Keeps the placement unless one is kept; returns the one kept.</summary>
    public Placement PublishPlacement(Placement made) => Interlocked.CompareExchange(ref this.placement, made, null) ?? made;

    /// <summary>Keeps the array unless one is kept; returns the one kept.</summary>
    public KsArray PublishArray(KsArray made) => Interlocked.CompareExchange(ref this.child, made, null) as KsArray ?? made;

    /// <summary>Keeps the value unless one is kept; returns the one kept.</summary>
    public ValueMemo PublishValue(ValueMemo made) => Interlocked.CompareExchange(ref this.value, made, null) ?? made;

    /// <inheritdoc/>
    public Attributes.AttributeDefinition Attribute { get; } = attribute;

    /// <inheritdoc/>
    public KsObject? FindChild(long index) => Volatile.Read(ref this.child) as KsObject;

    /// <inheritdoc/>
    public KsObject AddChild(long index, KsObject made) => Interlocked.CompareExchange(ref this.child, made, null) as KsObject ?? made;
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

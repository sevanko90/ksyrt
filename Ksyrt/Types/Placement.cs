using Ksyrt.Attributes;
using Ksyrt.Budgets;
using Ksyrt.Expressions;

namespace Ksyrt.Types;

/// <summary>How placing an attribute (finding where it starts and ends) came out.</summary>
internal enum PlacementState : byte
{
    /// <summary>It is in the input from <see cref="Placement.StartBits"/> to <see cref="Placement.EndBits"/>.</summary>
    Placed,

    /// <summary>Its <c>if</c> is false, or no case of its switch matched: it has no bytes and no value.</summary>
    Absent,

    /// <summary>It cannot be placed, and never will be: <see cref="Placement.Error"/> says why.</summary>
    Failed,

    /// <summary>It needs bytes that have not arrived yet. Never kept: asking again after the input grows may give another answer.</summary>
    Incomplete,

    /// <summary>It needs more work than the budget the caller is working under allows. Never kept: asking again with a refilled budget, or after a settle, gives the answer.</summary>
    Pending,
}

/// <summary>
/// Where one attribute (or one element of a repeated one) lies in the input, as bit offsets from
/// the start of the input, and what it needed to find out: immutable, and a pure function of the
/// bytes and the spec, so it is published once and shared (boxed once, by the memo that keeps it:
/// a placement a walk works out and drops is a struct on the stack, never an allocation). Placing never reads what an attribute
/// holds - only how long it is - so a placement of a 2 GB blob costs its length field.
/// </summary>
internal readonly struct Placement
{
    /// <summary>What placing it gave. Only <see cref="PlacementState.Incomplete"/> is not final.</summary>
    public static readonly Placement NotArrived = new(PlacementState.Incomplete, 0, 0, -1, null, null);

    /// <summary>What placing it gave when the budget ran out. Never kept.</summary>
    public static readonly Placement Deferred = new(PlacementState.Pending, 0, 0, -1, null, null);

    private readonly object? detail;

    private Placement(PlacementState state, long startBits, long endBits, long valueLength, Shape? shape, KsError? error, bool failedInside = false)
    {
        this.FailedInside = failedInside;
        this.State = state;
        this.StartBits = startBits;
        this.EndBits = endBits;
        this.ValueLength = valueLength;
        this.detail = (object?)shape ?? error;
    }

    /// <summary>What placing it gave.</summary>
    public PlacementState State { get; }

    /// <summary>
    /// Where it starts, in bits from the start of the input: byte-aligned for everything but a
    /// bit-sized number and a user type that is not sized (whose first attribute decides).
    /// </summary>
    public long StartBits { get; }

    /// <summary>The bit just past it.</summary>
    public long EndBits { get; }

    /// <summary>
    /// For <c>bytes</c> and strings read up to a terminator or to the size, how many bytes the
    /// value is before <c>pad-right</c> and a terminator trim it; -1 for anything else.
    /// </summary>
    public long ValueLength { get; }

    /// <summary>What it is read as: the case a switch chose, or the attribute's single shape.</summary>
    public Shape? Shape => this.detail as Shape;

    /// <summary>
    /// For a failed user-type element: whether it failed in its own attributes, so the object exists
    /// from <see cref="StartBits"/> and what it could read is readable, rather than somewhere before it.
    /// </summary>
    public bool FailedInside { get; }

    /// <summary>Why it failed, for <see cref="PlacementState.Failed"/>.</summary>
    public KsError? Error => this.detail as KsError;

    /// <summary>
    /// Whether this is a final answer, to be published in a memo: not <see cref="PlacementState.Incomplete"/>
    /// or <see cref="PlacementState.Pending"/>, and not a failure the nesting limit caused, which
    /// depends on how deep the read happened to start rather than on the bytes.
    /// </summary>
    public bool CanBeKept => this.State is PlacementState.Placed or PlacementState.Absent
        || (this.State == PlacementState.Failed && !KsObject.IsTransient(this.Error));

    /// <summary>The placement an expression that is not yet answered stands for: not arrived for an incomplete one, deferred for a pending one.</summary>
    public static Placement Waiting(ExpressionStatus status) => status == ExpressionStatus.Pending ? Deferred : NotArrived;

    /// <summary>Where it starts, in bytes: the byte holding its first bit.</summary>
    public long StartByte => this.StartBits >> 3;

    /// <summary>The offset of the byte just past its last bit.</summary>
    public long EndByte => (this.EndBits + 7) >> 3;

    /// <summary>It lies in the input.</summary>
    public static Placement Placed(long startBits, long endBits, long valueLength, Shape? shape)
        => new(PlacementState.Placed, startBits, endBits, valueLength, shape, null);

    /// <summary>It has no bytes and no value, and what follows it starts at <paramref name="atBits"/>.</summary>
    public static Placement Absent(long atBits) => new(PlacementState.Absent, atBits, atBits, -1, null, null);

    /// <summary>It cannot be placed.</summary>
    public static Placement Failed(long atBits, KsError error) => new(PlacementState.Failed, atBits, atBits, -1, null, error);

    /// <summary>A user-type element starting at <paramref name="atBits"/> whose own attributes could not be placed to its end.</summary>
    public static Placement FailedWithin(long atBits, KsError error) => new(PlacementState.Failed, atBits, atBits, -1, null, error, failedInside: true);
}

/// <summary>How reading one value came out.</summary>
internal enum ValueState : byte
{
    /// <summary>There is a value.</summary>
    Done,

    /// <summary>The attribute has no value: its <c>if</c> is false or no case matched.</summary>
    Absent,

    /// <summary>The value cannot be read, ever: there is an error.</summary>
    Failed,

    /// <summary>The value needs bytes that have not arrived yet.</summary>
    Incomplete,

    /// <summary>The value needs more work than the budget allows; never kept.</summary>
    Pending,
}

using Ksyrt.Expressions;
using Ksyrt.Streams;

namespace Ksyrt.Types;

/// <summary>What a failed evaluation says when the thing read is simply not there.</summary>
internal static class Absence
{
    /// <summary>
    /// The failure of reading an attribute that has no value - its <c>if</c> is false, or no case of
    /// its switch matched - which Kaitai calls null. One instance, so a caller can tell it from a
    /// real failure by reference.
    /// </summary>
    public static readonly ExpressionFailure Failure = new("The attribute has no value: its 'if' is false or no case of its switch matched.", 0, 0);

    /// <summary>The evaluation a read of an absent attribute gives.</summary>
    public static KsEvaluation Evaluation { get; } = KsEvaluation.Failed(Failure);
}

/// <summary>
/// Where an expression of an attribute is evaluated: the object whose names it uses, the place in
/// the stream <c>_io.pos</c> and <c>_io.eof</c> are asked about, and what only some expressions
/// have - <c>_index</c> in a repeat, <c>_</c> in a condition, <c>_on</c> in a switch's cases. A
/// context is made for one evaluation, or for one walk of a repeat, and not shared: it is the
/// only mutable thing an evaluation touches.
/// </summary>
internal sealed class EvaluationContext(KsObject self, long cursorBits) : IExpressionRuntime
{
    /// <summary>The object whose attributes, instances and parameters the expression names.</summary>
    public KsObject Self { get; } = self;

    /// <summary>The place in the object's stream the stream is at while the expression is evaluated, in bits from the start of the input.</summary>
    public long CursorBits { get; set; } = cursorBits;

    /// <summary>
    /// For an instance's expressions, where the stream is for <c>_io.pos</c> and <c>_io.eof</c>:
    /// <see cref="NotInSequence"/> when the cursor is <see cref="CursorBits"/>, <see cref="AfterSequence"/>
    /// for the end of the object's <c>seq</c> (where Kaitai's parsers find an instance nothing in the
    /// sequence needs), or the number of the <c>seq</c> attribute whose start it is (where they find
    /// an instance that attribute asks for while it is read). Worked out only when asked for, so an
    /// instance that never mentions <c>_io</c> does not wait for the sequence.
    /// </summary>
    public int SequenceCursor { get; set; } = NotInSequence;

    /// <summary>The cursor is <see cref="CursorBits"/>.</summary>
    public const int NotInSequence = -2;

    /// <summary>The cursor is at the end of the <c>seq</c>.</summary>
    public const int AfterSequence = -1;

    /// <summary>The element number, for <c>_index</c>; -1 outside a repeat.</summary>
    public long Index { get; set; } = -1;

    /// <summary>The element, for <c>_</c>; set only where the language gives one.</summary>
    public KsValue? Current { get; set; }

    /// <summary>The value a switch is on, for <c>_on</c>; set only while its cases are compared.</summary>
    public KsValue? On { get; set; }

    /// <summary>Makes this context what <c>new EvaluationContext(Self, cursorBits)</c> is, so a scratch object can use one again.</summary>
    public void Reconfigure(long cursorBits)
    {
        this.CursorBits = cursorBits;
        this.SequenceCursor = NotInSequence;
        this.Index = -1;
        this.Current = null;
        this.On = null;
    }

    /// <summary>Evaluates <paramref name="expression"/> here.</summary>
    public KsEvaluation Evaluate(KsExpression expression) => expression.Evaluate(this);

    /// <inheritdoc/>
    public KsEvaluation ReadName(int slot)
    {
        if (Slots.KindOf(slot) != Slots.Special)
        {
            return this.Self.ReadSlot(slot);
        }

        if (slot == Slots.Index)
        {
            return this.Index >= 0 ? KsEvaluation.Done(KsValue.FromInt64(this.Index)) : KsEvaluation.Failed("'_index' is read outside a repeat.");
        }

        if (slot == Slots.Current)
        {
            return this.Current is { } current ? KsEvaluation.Done(current) : KsEvaluation.Failed("'_' is read where there is no element.");
        }

        if (slot == Slots.On)
        {
            return this.On is { } on ? KsEvaluation.Done(on) : KsEvaluation.Failed("'_on' is read outside a switch.");
        }

        if (slot == Slots.Io)
        {
            var cursor = this.CursorBits;
            if (this.SequenceCursor != NotInSequence)
            {
                var reached = this.SequenceCursor == AfterSequence ? this.Self.PlaceAll() : this.Self.StartOfSeqAttribute(this.SequenceCursor);
                switch (reached.State)
                {
                    case PlacementState.Placed:
                        cursor = this.SequenceCursor == AfterSequence ? reached.EndBits : reached.StartBits;
                        break;
                    case PlacementState.Incomplete:
                        return KsEvaluation.Incomplete;
                    case PlacementState.Pending:
                        return KsEvaluation.Pending;
                    default:
                        return KsEvaluation.Failed(reached.Error?.Message ?? "The sequence could not be placed.");
                }
            }

            return KsEvaluation.Done(KsValue.FromStream(new KsStreamValue(this.Self.StreamAt(this.Self.Io, cursor))));
        }

        return this.Self.ReadSlot(slot);
    }
}

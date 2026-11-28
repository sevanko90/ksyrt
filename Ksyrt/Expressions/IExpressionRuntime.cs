namespace Ksyrt.Expressions;

/// <summary>
/// What names evaluate to where an expression is evaluated: the object graph's side of
/// <see cref="IExpressionScope"/>. The checker resolved every bare name through a scope to a
/// <see cref="KsNameBinding"/>, and evaluation asks for that binding's slot here, so a name is
/// never looked up by its text at run time.
///
/// <para>Answers are pure: the same slot over the same bytes always gives the same value, which is
/// what lets results be memoised without locks. A value the runtime cannot produce is
/// <see cref="KsEvaluation.Failed(ExpressionFailure)"/>, <see cref="KsEvaluation.Incomplete"/>
/// or <see cref="KsEvaluation.Pending"/> - never an exception.</para>
/// </summary>
public interface IExpressionRuntime
{
    /// <summary>The value of the name the scope bound to <paramref name="slot"/>.</summary>
    /// <param name="slot">The binding's <see cref="KsNameBinding.Slot"/> (or its <see cref="KsNameBinding.SizeSlot"/>).</param>
    KsEvaluation ReadName(int slot);
}

/// <summary>
/// A user-type object at run time: what <c>obj.member</c> reads. Its <see cref="Type"/> is the
/// one the checker resolved members against, so a slot means the same here as in that type's
/// <see cref="IExpressionUserType.TryResolveMember"/>.
/// </summary>
public interface IExpressionObject
{
    /// <summary>The object's type; <c>.as&lt;T&gt;</c> succeeds only when this is <c>T</c>.</summary>
    IExpressionUserType Type { get; }

    /// <summary>The value of the member the object's type bound to <paramref name="slot"/>.</summary>
    /// <param name="slot">The member binding's slot.</param>
    KsEvaluation ReadMember(int slot);
}

/// <summary>
/// An array at run time: a literal's elements, or a repeat's, read when asked for. A repeat whose
/// length is not known until its walk ends answers <see cref="Count"/> with
/// <see cref="KsEvaluation.Pending"/> or <see cref="KsEvaluation.Incomplete"/> until it is.
/// </summary>
public interface IExpressionArray
{
    /// <summary>How many elements there are, as an integer.</summary>
    KsEvaluation Count();

    /// <summary>
    /// The element at <paramref name="index"/>, which is never negative; an index at or past the end
    /// fails. Indexing does not ask for <see cref="Count"/> first, so a repeat whose walk has not
    /// ended can still give element 5 once it has read six.
    /// </summary>
    /// <param name="index">The element's 0-based place.</param>
    KsEvaluation ElementAt(long index);
}

/// <summary>
/// A stream at run time: what <c>_io</c> evaluates to, with the three things the expression
/// language asks of it. <see cref="KsStreamValue"/> is one over a <c>KsStream</c>.
/// </summary>
public interface IExpressionStream
{
    /// <summary><c>_io.pos</c>: the byte position, an integer.</summary>
    KsEvaluation Pos();

    /// <summary><c>_io.size</c>: the stream's size, an integer; incomplete while an unbounded input is still arriving.</summary>
    KsEvaluation Size();

    /// <summary><c>_io.eof</c>: whether the position is at the end, a boolean; incomplete when it is at what has arrived of an input still arriving.</summary>
    KsEvaluation IsEof();
}

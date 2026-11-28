namespace Ksyrt.Expressions;

/// <summary>
/// The members every user-type object has whatever its type - <c>_io</c>, <c>_root</c>,
/// <c>_parent</c> - and the slots an object reads them by. They are why <c>_io</c> can be asked of
/// a value whose type is only <c>any</c> (a ternary between user types, a <c>_parent</c> of several
/// types): the checker needs no type to resolve them, and every <see cref="IExpressionObject"/>
/// must answer these slots.
/// </summary>
public static class KsUniversalMembers
{
    /// <summary>The slot of <c>_io</c>.</summary>
    public const int Io = (3 << 24) | 0;

    /// <summary>The slot of <c>_root</c>.</summary>
    public const int Root = (3 << 24) | 1;

    /// <summary>The slot of <c>_parent</c>.</summary>
    public const int Parent = (3 << 24) | 2;
}

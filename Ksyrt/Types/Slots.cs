namespace Ksyrt.Types;

/// <summary>
/// How a name is numbered for the expression evaluator: the checker resolves a name to a slot
/// once, and an object reads it by slot, never by text. A slot is a kind in the top byte and an
/// index in the rest - which seq attribute, which instance, which parameter, which special name.
/// </summary>
internal static class Slots
{
    /// <summary>A <c>seq</c> attribute, by its place in the sequence.</summary>
    public const int Seq = 0;

    /// <summary>An instance, by its place among the type's instances.</summary>
    public const int Instance = 1;

    /// <summary>A parameter, by its place in <c>params</c>.</summary>
    public const int Param = 2;

    /// <summary>A name the language defines: <c>_io</c>, <c>_parent</c> and the rest below.</summary>
    public const int Special = 3;

    /// <summary>The size in bytes of a <c>seq</c> attribute: its <c>_sizeof</c>.</summary>
    public const int SeqSize = 4;

    /// <summary>The size in bytes of an instance read from the input: its <c>_sizeof</c>.</summary>
    public const int InstanceSize = 5;

    /// <summary><c>_io</c>.</summary>
    public const int Io = Expressions.KsUniversalMembers.Io;

    /// <summary><c>_root</c>.</summary>
    public const int Root = Expressions.KsUniversalMembers.Root;

    /// <summary><c>_parent</c>.</summary>
    public const int Parent = Expressions.KsUniversalMembers.Parent;

    /// <summary><c>_index</c>, in an attribute with a repeat.</summary>
    public static readonly int Index = Make(Special, 3);

    /// <summary><c>_</c>, the element in <c>repeat-until</c> and in <c>valid/expr</c>.</summary>
    public static readonly int Current = Make(Special, 4);

    /// <summary><c>_on</c>, the value a switch is on, in its case keys.</summary>
    public static readonly int On = Make(Special, 5);

    /// <summary><c>_is_le</c>, in a type with a switched <c>endian</c>.</summary>
    public static readonly int IsLittleEndian = Make(Special, 6);

    /// <summary>An object's own size in bytes: <c>obj._sizeof</c>.</summary>
    public static readonly int SelfSize = Make(Special, 7);

    /// <summary>The slot of kind <paramref name="kind"/> and place <paramref name="index"/>.</summary>
    public static int Make(int kind, int index) => (kind << 24) | index;

    /// <summary>The kind part of <paramref name="slot"/>.</summary>
    public static int KindOf(int slot) => slot >> 24;

    /// <summary>The index part of <paramref name="slot"/>.</summary>
    public static int IndexOf(int slot) => slot & 0xFFFFFF;
}

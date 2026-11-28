using System;
using System.Collections.Generic;

namespace Ksyrt.Expressions;

/// <summary>
/// What a name means where an expression is written: the checker's view of the resolved spec.
/// User types, attributes and enums are resolved by the types feature, which implements this for
/// each place an expression sits (an attribute's <c>size</c>, an instance's <c>value</c>, a
/// <c>repeat-until</c> condition), so the checker knows nothing of specs.
///
/// <para>Every answer must be pure: asked the same question, a scope gives the same answer.</para>
/// </summary>
public interface IExpressionScope
{
    /// <summary>
    /// What a bare name means here: an attribute, instance or parameter of the type the expression
    /// is in, or one of the special names where it is available - <c>_io</c>, <c>_root</c>,
    /// <c>_parent</c>, <c>_index</c> (in a repeat), <c>_</c> (in <c>repeat-until</c>),
    /// <c>_sizeof</c>, <c>_on</c> (in a switch case), <c>_is_le</c> (in a type with a switched
    /// <c>endian</c>), <c>_raw_*</c>. False for a name with no meaning here, which is a type error.
    /// </summary>
    /// <param name="name">The name as written.</param>
    /// <param name="binding">Its type, and the slot evaluation reads it by.</param>
    bool TryResolveName(string name, out KsNameBinding binding);

    /// <summary>
    /// The enum <paramref name="path"/> names, searched for as Kaitai does from the type the
    /// expression is in: <c>animal</c> through this type and its ancestors (and imports),
    /// <c>outer::inner::animal</c> through the named types. Null when there is none.
    /// </summary>
    /// <param name="path">The enum's name, after any types it is nested in; never empty.</param>
    IExpressionEnum? FindEnum(IReadOnlyList<string> path);

    /// <summary>
    /// The user type <paramref name="path"/> names, for <c>.as&lt;T&gt;</c>, <c>sizeof&lt;T&gt;</c>
    /// and <c>bitsizeof&lt;T&gt;</c>, searched for as Kaitai does. Null when there is none; built-in
    /// types (<c>u4</c>, <c>str</c>) are never asked for.
    /// </summary>
    /// <param name="path">The type's name, after any types it is nested in; never empty.</param>
    IExpressionUserType? FindType(IReadOnlyList<string> path);
}

/// <summary>
/// A user type, as expressions see it: its members, by name, each with a type and a slot its
/// objects read it by (<see cref="IExpressionObject.ReadMember"/>), and its size when static.
/// Implementations compare by reference: two <see cref="KsType"/>s are the same user type when
/// they hold the same instance.
/// </summary>
public interface IExpressionUserType
{
    /// <summary>The type's name, for messages.</summary>
    string Name { get; }

    /// <summary>
    /// The size of every object of this type in bits, when it is the same for all of them (what
    /// <c>sizeof&lt;T&gt;</c> and <c>bitsizeof&lt;T&gt;</c> give); null when it depends on the bytes,
    /// which makes those a type error.
    /// </summary>
    long? StaticBitSize { get; }

    /// <summary>
    /// What <c>obj.name</c> means for an object of this type: a <c>seq</c> attribute, an instance, a
    /// parameter, or <c>_io</c>, <c>_parent</c>, <c>_root</c>, <c>_sizeof</c>. False for anything
    /// else, which is a type error.
    /// </summary>
    /// <param name="name">The member's name.</param>
    /// <param name="binding">Its type, and the slot its objects read it by.</param>
    bool TryResolveMember(string name, out KsNameBinding binding);
}

/// <summary>
/// An enum, as expressions see it: what <c>animal::cat</c> means. Implementations compare by
/// reference: two enum values are comparable when their enums are the same instance.
/// </summary>
public interface IExpressionEnum
{
    /// <summary>The enum's name, for messages.</summary>
    string Name { get; }

    /// <summary>The number of the member named <paramref name="memberName"/>, when the enum has one.</summary>
    /// <param name="memberName">The member's name.</param>
    /// <param name="number">Its number: an <c>s8</c> or <c>u8</c> value.</param>
    bool TryFindMember(string memberName, out Int128 number);
}

/// <summary>
/// What a name resolved to: its type, and the slot a runtime reads it by. Slots are the
/// resolver's own numbering (an attribute's index, say); the evaluator only passes them back.
/// </summary>
/// <param name="Type">The name's type.</param>
/// <param name="Slot">The slot its value is read by.</param>
/// <param name="SizeSlot">
/// The slot <c>name._sizeof</c> - the attribute's size in bytes - is read by, or -1 when the name is
/// not an attribute with a size (a value instance, a parameter), which makes that a type error.
/// </param>
public readonly record struct KsNameBinding(KsType Type, int Slot, int SizeSlot = -1);

using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Threading;

namespace Ksyrt.Specs;

/// <summary>
/// One of a type's <c>enums</c>: integers with names, in file order. A lookup by number, which
/// reading an enum-typed attribute does for every value shown, goes through a dictionary built on
/// first use for any enum longer than a few members.
/// </summary>
public sealed class SpecEnum
{
    private const int ScanLimit = 8;

    private readonly SpecEnumMember[] members;
    private Dictionary<Int128, SpecEnumMember>? memberByNumber;

    internal SpecEnum(string name, SpecPosition position, SpecMap map, SpecEnumMember[] members)
    {
        this.Name = name;
        this.Position = position;
        this.Map = map;
        this.members = members;
    }

    /// <summary>The enum's name: its key under <c>enums</c>.</summary>
    public string Name { get; }

    /// <summary>Where the enum's name is.</summary>
    public SpecPosition Position { get; }

    /// <summary>The enum's map, as written.</summary>
    public SpecMap Map { get; }

    /// <summary>The members, in file order; one per number (a repeated number is a diagnostic).</summary>
    public IReadOnlyList<SpecEnumMember> Members => this.members;

    /// <summary>Looks up the member numbered <paramref name="number"/>.</summary>
    /// <param name="number">The integer read.</param>
    /// <param name="member">The member, when the enum has one for that number.</param>
    public bool TryFindMember(Int128 number, [NotNullWhen(true)] out SpecEnumMember? member)
    {
        if (this.members.Length <= ScanLimit)
        {
            foreach (var candidate in this.members)
            {
                if (candidate.Number == number)
                {
                    member = candidate;
                    return true;
                }
            }

            member = null;
            return false;
        }

        var index = Volatile.Read(ref this.memberByNumber);
        if (index is null)
        {
            index = new Dictionary<Int128, SpecEnumMember>(this.members.Length);
            foreach (var candidate in this.members)
            {
                index.TryAdd(candidate.Number, candidate);
            }

            Volatile.Write(ref this.memberByNumber, index);
        }

        return index.TryGetValue(number, out member);
    }

    /// <summary>The first member named <paramref name="id"/>, or null.</summary>
    /// <param name="id">The member's name.</param>
    public SpecEnumMember? FindMember(string id)
    {
        foreach (var candidate in this.members)
        {
            if (string.Equals(candidate.Id, id, StringComparison.Ordinal))
            {
                return candidate;
            }
        }

        return null;
    }

    /// <summary>The enum's name, for debugging.</summary>
    public override string ToString() => this.Name;
}

/// <summary>
/// One member of an enum: a number and its name, written either as <c>4: dog</c> or as a map
/// with <c>id</c>, <c>doc</c>, <c>doc-ref</c> and <c>-</c> keys (<c>-orig-id</c>).
/// </summary>
public sealed class SpecEnumMember
{
    internal SpecEnumMember(Int128 number, string id, SpecScalar key, SpecMap? map)
    {
        this.Number = number;
        this.Id = id;
        this.Key = key;
        this.Map = map;
    }

    /// <summary>
    /// The member's number, read from its key in any of Kaitai's integer forms (<c>0x1f</c>,
    /// <c>0b101</c>, <c>1_000</c>, negative). Wide enough for both <c>s8</c> and <c>u8</c> ranges.
    /// </summary>
    public Int128 Number { get; }

    /// <summary>The member's name.</summary>
    public string Id { get; }

    /// <summary>The key the number was written as, with its text and position.</summary>
    public SpecScalar Key { get; }

    /// <summary>Where the member is: its key.</summary>
    public SpecPosition Position => this.Key.Position;

    /// <summary>The member's map in the long form; null in the short form (<c>4: dog</c>).</summary>
    public SpecMap? Map { get; }

    /// <summary>The <c>doc</c> text, or null.</summary>
    public string? Doc { get; internal set; }

    /// <summary>The <c>doc-ref</c> entries; empty when absent.</summary>
    public IReadOnlyList<string> DocRefs { get; internal set; } = [];

    /// <summary>The member's <c>-</c> keys, such as <c>-orig-id</c>; empty in the short form.</summary>
    public IEnumerable<SpecMapEntry> ExtensionEntries => this.Map?.ExtensionEntries ?? [];

    /// <summary>The member as <c>number: id</c>, for debugging.</summary>
    public override string ToString() => $"{this.Number}: {this.Id}";
}

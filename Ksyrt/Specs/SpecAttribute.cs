using System.Collections.Generic;

namespace Ksyrt.Specs;

/// <summary>
/// One <c>seq</c> attribute or instance, as declared. Only what every attribute has is sorted
/// out here - its name, <c>doc</c> and <c>doc-ref</c>; each language feature reads its own keys
/// (<c>type</c>, <c>size</c>, <c>repeat</c>, <c>pos</c>, <c>value</c>...) from <see cref="Map"/>,
/// which keeps every key with its position. Key names are checked against the language at load
/// (an unknown one is a diagnostic); what their values mean is not.
/// </summary>
public sealed class SpecAttribute
{
    internal SpecAttribute(SpecAttributeRole role, string? id, int index, SpecPosition position, SpecMap map, SpecType declaringType)
    {
        this.Role = role;
        this.Id = id;
        this.Index = index;
        this.Position = position;
        this.Map = map;
        this.DeclaringType = declaringType;
    }

    /// <summary>Whether this is a <c>seq</c> attribute or an instance.</summary>
    public SpecAttributeRole Role { get; }

    /// <summary>
    /// The attribute's name: a <c>seq</c> attribute's <c>id</c> (null when it has none, which
    /// Kaitai allows), or an instance's key.
    /// </summary>
    public string? Id { get; }

    /// <summary>The attribute's 0-based place in its type's <c>seq</c>, or among its instances.</summary>
    public int Index { get; }

    /// <summary>Where the attribute is declared: a <c>seq</c> entry's map, or an instance's key.</summary>
    public SpecPosition Position { get; }

    /// <summary>The attribute's map: every key it was written with, in order, <c>-</c> keys included.</summary>
    public SpecMap Map { get; }

    /// <summary>The type whose <c>seq</c> or <c>instances</c> declare this attribute.</summary>
    public SpecType DeclaringType { get; }

    /// <summary>The <c>doc</c> text, or null.</summary>
    public string? Doc { get; internal set; }

    /// <summary>The <c>doc-ref</c> entries (a single one is a list of one); empty when absent.</summary>
    public IReadOnlyList<string> DocRefs { get; internal set; } = [];

    /// <summary>The node <paramref name="key"/> maps to in the attribute's map, or null.</summary>
    /// <param name="key">The key, such as <c>size</c>.</param>
    public SpecNode? Find(string key) => this.Map.Find(key);

    /// <summary>The attribute's name, for debugging.</summary>
    public override string ToString() => this.Id ?? $"(unnamed {this.Index})";
}

/// <summary>Where an attribute is declared.</summary>
public enum SpecAttributeRole
{
    /// <summary>In a type's <c>seq</c>: read in order, each after the last.</summary>
    Seq,

    /// <summary>In a type's <c>instances</c>: read where and when it is asked for.</summary>
    Instance,
}

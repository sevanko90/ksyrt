using System;
using System.Collections.Generic;

namespace Ksyrt.Specs;

/// <summary>
/// A user type as the file declares it: the top-level spec or one of the <c>types</c> nested in
/// it, with its parts sorted out - <c>meta</c>, <c>doc</c>, <c>params</c>, the <c>seq</c>
/// attributes in order, <c>instances</c>, <c>enums</c> and nested <c>types</c>, each in file
/// order. What the parts mean (a type reference, a size expression, how <c>meta</c> is inherited)
/// is for the features that read them; each part keeps its positioned map for that.
/// </summary>
public sealed class SpecType
{
    internal SpecType(string name, SpecPosition position, SpecMap map, SpecType? parent)
    {
        this.Name = name;
        this.Position = position;
        this.Map = map;
        this.Parent = parent;
    }

    /// <summary>
    /// The type's name: its key under <c>types</c>, or for the top-level type its
    /// <c>meta/id</c> (empty when that is missing).
    /// </summary>
    public string Name { get; internal set; }

    /// <summary>Where the type is declared: its name's key, or the top-level map's start.</summary>
    public SpecPosition Position { get; }

    /// <summary>The type's own map, with every key it was written with, <c>-</c> keys included.</summary>
    public SpecMap Map { get; }

    /// <summary>The type this one is nested in; null for the top-level type.</summary>
    public SpecType? Parent { get; }

    /// <summary>The type's <c>meta</c>, or null when it has none of its own (it may inherit one).</summary>
    public SpecMeta? Meta { get; internal set; }

    /// <summary>The <c>doc</c> text, or null.</summary>
    public string? Doc { get; internal set; }

    /// <summary>The <c>doc-ref</c> entries (a single one is a list of one); empty when absent.</summary>
    public IReadOnlyList<string> DocRefs { get; internal set; } = [];

    /// <summary>The <c>to-string</c> expression, unparsed, or null.</summary>
    public SpecScalar? ToStringExpression { get; internal set; }

    /// <summary>The <c>params</c>, in order.</summary>
    public IReadOnlyList<SpecParam> Params { get; internal set; } = [];

    /// <summary>The <c>seq</c> attributes, in order: the order they are laid out in.</summary>
    public IReadOnlyList<SpecAttribute> Seq { get; internal set; } = [];

    /// <summary>The <c>instances</c>, in file order.</summary>
    public IReadOnlyList<SpecAttribute> Instances { get; internal set; } = [];

    /// <summary>The <c>enums</c>, in file order.</summary>
    public IReadOnlyList<SpecEnum> Enums { get; internal set; } = [];

    /// <summary>The nested <c>types</c>, in file order.</summary>
    public IReadOnlyList<SpecType> Types { get; internal set; } = [];

    /// <summary>
    /// The type nested directly in this one named <paramref name="name"/>, or null. Only the
    /// direct children: resolving a reference through parents and imports is the types feature's.
    /// </summary>
    /// <param name="name">The nested type's name.</param>
    public SpecType? FindType(string name) => FindNamed(this.Types, name, static type => type.Name);

    /// <summary>This type's instance named <paramref name="name"/>, or null.</summary>
    /// <param name="name">The instance's name.</param>
    public SpecAttribute? FindInstance(string name) => FindNamed(this.Instances, name, static instance => instance.Id);

    /// <summary>This type's enum named <paramref name="name"/>, or null (not searching parents).</summary>
    /// <param name="name">The enum's name.</param>
    public SpecEnum? FindEnum(string name) => FindNamed(this.Enums, name, static found => found.Name);

    /// <summary>The type's name, for debugging.</summary>
    public override string ToString() => this.Name;

    private static T? FindNamed<T>(IReadOnlyList<T> candidates, string name, Func<T, string?> nameOf)
        where T : class
    {
        for (var i = 0; i < candidates.Count; i++)
        {
            if (string.Equals(nameOf(candidates[i]), name, StringComparison.Ordinal))
            {
                return candidates[i];
            }
        }

        return null;
    }
}

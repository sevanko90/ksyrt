using System.Collections.Generic;

namespace Ksyrt.Specs;

/// <summary>
/// One of a type's <c>params</c>: a value a type is given where it is used. Its <c>type</c> and
/// <c>enum</c> are the types feature's to read from <see cref="Map"/>.
/// </summary>
public sealed class SpecParam
{
    internal SpecParam(string? id, int index, SpecPosition position, SpecMap map)
    {
        this.Id = id;
        this.Index = index;
        this.Position = position;
        this.Map = map;
    }

    /// <summary>The parameter's <c>id</c>; null only when it is missing, which is a diagnostic.</summary>
    public string? Id { get; }

    /// <summary>The parameter's 0-based place in its type's <c>params</c>.</summary>
    public int Index { get; }

    /// <summary>Where the parameter's map starts.</summary>
    public SpecPosition Position { get; }

    /// <summary>The parameter's map, with every key it was written with.</summary>
    public SpecMap Map { get; }

    /// <summary>The <c>doc</c> text, or null.</summary>
    public string? Doc { get; internal set; }

    /// <summary>The <c>doc-ref</c> entries; empty when absent.</summary>
    public IReadOnlyList<string> DocRefs { get; internal set; } = [];

    /// <summary>The parameter's name, for debugging.</summary>
    public override string ToString() => this.Id ?? $"(unnamed {this.Index})";
}

using System;
using System.Collections.Generic;

namespace Ksyrt.Specs;

/// <summary>A YAML sequence: nodes in file order, such as a type's <c>seq</c> or <c>params</c>.</summary>
public sealed class SpecList : SpecNode
{
    private readonly SpecNode[] elements;

    /// <summary>Makes a list of <paramref name="elements"/>, in order.</summary>
    /// <param name="elements">The list's elements.</param>
    /// <param name="position">Where the list starts; leave it out for a list built in code.</param>
    /// <param name="isFlow">Whether to write it in flow style (<c>[a, b]</c>) rather than as a block.</param>
    public SpecList(IEnumerable<SpecNode> elements, SpecPosition position = default, bool isFlow = false)
        : base(position)
    {
        ArgumentNullException.ThrowIfNull(elements);
        this.elements = [.. elements];
        foreach (var element in this.elements)
        {
            ArgumentNullException.ThrowIfNull(element, nameof(elements));
        }

        this.IsFlow = isFlow;
    }

    /// <inheritdoc/>
    public override SpecNodeKind Kind => SpecNodeKind.List;

    /// <summary>The elements, in file order.</summary>
    public IReadOnlyList<SpecNode> Elements => this.elements;

    /// <summary>How many elements the list has.</summary>
    public int Count => this.elements.Length;

    /// <summary>
    /// Whether the list was written in flow style (<c>[0x50, 0x4b]</c>), which the writer keeps.
    /// It does not change what the list means.
    /// </summary>
    public bool IsFlow { get; }

    /// <summary>The element at <paramref name="index"/>.</summary>
    /// <param name="index">The element's 0-based place in the list.</param>
    public SpecNode this[int index] => this.elements[index];

    /// <inheritdoc/>
    public override bool SameContent(SpecNode? other)
    {
        if (other is not SpecList list || list.elements.Length != this.elements.Length)
        {
            return false;
        }

        for (var i = 0; i < this.elements.Length; i++)
        {
            if (!this.elements[i].SameContent(list.elements[i]))
            {
                return false;
            }
        }

        return true;
    }
}

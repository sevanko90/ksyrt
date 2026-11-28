using System;
using Ksyrt.Expressions;
using Ksyrt.Specs;

namespace Ksyrt.Attributes;

/// <summary>
/// An enum of a spec as expressions see it: what <c>animal::cat</c> means, and the name of a
/// number read from the input. One instance per enum of a compiled spec, because
/// <see cref="KsType"/> compares enums by reference.
/// </summary>
internal sealed class EnumDefinition(SpecEnum source) : IExpressionEnum
{
    /// <summary>The enum as the spec has it.</summary>
    public SpecEnum Source { get; } = source;

    /// <inheritdoc/>
    public string Name => this.Source.Name;

    /// <inheritdoc/>
    public bool TryFindMember(string memberName, out Int128 number)
    {
        var member = this.Source.FindMember(memberName);
        number = member?.Number ?? 0;
        return member is not null;
    }

    /// <summary>The name of <paramref name="number"/> in this enum, or null when the enum has no such member.</summary>
    public string? NameOf(Int128 number) => this.Source.TryFindMember(number, out var member) ? member.Id : null;
}

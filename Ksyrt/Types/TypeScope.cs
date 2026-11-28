using System.Collections.Generic;
using Ksyrt.Expressions;

namespace Ksyrt.Types;

/// <summary>
/// What a name means in an expression written inside a type: its attributes, instances and
/// parameters, <c>_io</c>, <c>_root</c>, <c>_parent</c>, and the enums and types visible from it.
/// An expression sitting in one attribute adds that attribute's own names (<see cref="AttributeScope"/>).
/// </summary>
internal class TypeScope(TypeDefinition type) : IExpressionScope
{
    /// <summary>The type the expression is written in.</summary>
    public TypeDefinition Type { get; } = type;

    /// <inheritdoc/>
    public virtual bool TryResolveName(string name, out KsNameBinding binding) => this.Type.TryResolveMember(name, out binding);

    /// <inheritdoc/>
    public IExpressionEnum? FindEnum(IReadOnlyList<string> path) => this.Type.LookUpEnum(path);

    /// <inheritdoc/>
    public IExpressionUserType? FindType(IReadOnlyList<string> path) => this.Type.LookUpType(path);
}

/// <summary>
/// A <see cref="TypeScope"/> inside one attribute: <c>_index</c> when the attribute repeats,
/// <c>_</c> where the language gives the element (<c>repeat-until</c>, <c>valid/expr</c>) and
/// <c>_on</c> in the cases of a switch.
/// </summary>
internal sealed class AttributeScope(TypeDefinition type, bool hasIndex, KsType? currentType = null, KsType? onType = null) : TypeScope(type)
{
    /// <inheritdoc/>
    public override bool TryResolveName(string name, out KsNameBinding binding)
    {
        switch (name)
        {
            case "_index" when hasIndex:
                binding = new KsNameBinding(KsType.Integer, Slots.Index);
                return true;
            case "_" when currentType is not null:
                binding = new KsNameBinding(currentType, Slots.Current);
                return true;
            case "_on" when onType is not null:
                binding = new KsNameBinding(onType, Slots.On);
                return true;
        }

        return base.TryResolveName(name, out binding);
    }
}

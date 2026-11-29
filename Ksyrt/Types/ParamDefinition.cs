using System;
using System.Threading;
using Ksyrt.Expressions;
using Ksyrt.Specs;

namespace Ksyrt.Types;

/// <summary>A parameter of a user type (<c>params</c>): a name, and the type the arguments given must have.</summary>
internal sealed class ParamDefinition(TypeDefinition owner, SpecParam source, int index)
{
    private KsType? type;

    /// <summary>The parameter as the spec has it.</summary>
    public SpecParam Source { get; } = source;

    /// <summary>The parameter's name.</summary>
    public string Name { get; } = source.Id ?? $"_unnamed_param{index}";

    /// <summary>Its place in <c>params</c>.</summary>
    public int Index { get; } = index;

    /// <summary>The type the parameter has inside the type: <c>u4</c>, <c>str</c>, a user type, an array of one, an enum.</summary>
    public KsType GetParamType()
    {
        var known = Volatile.Read(ref this.type);
        if (known is not null)
        {
            return known;
        }

        known = Resolve();
        Volatile.Write(ref this.type, known);
        return known;
    }

    /// <summary>
    /// Whether an argument of type <paramref name="argument"/> can be passed for this parameter. Generous
    /// where Kaitai is: any whole number is any integer parameter's, a number of either kind a float's,
    /// and a type that is not known (<c>any</c>) is anything's.
    /// </summary>
    /// <param name="argument">The type of the argument's expression.</param>
    public bool Accepts(KsType argument) => Accepts(this.GetParamType(), argument);

    private static bool Accepts(KsType parameter, KsType argument)
    {
        if (parameter.Kind == KsTypeKind.Any || argument.Kind == KsTypeKind.Any)
        {
            return true;
        }

        return parameter.Kind switch
        {
            KsTypeKind.Integer => argument.Kind is KsTypeKind.Integer or KsTypeKind.Enum,
            KsTypeKind.Float => argument.IsNumeric || argument.Kind == KsTypeKind.Enum,
            KsTypeKind.Array => argument.Kind == KsTypeKind.Array && Accepts(parameter.Element!, argument.Element!),
            KsTypeKind.Enum => argument.Kind == KsTypeKind.Enum && ReferenceEquals(parameter.EnumDefinition, argument.EnumDefinition) || argument.Kind == KsTypeKind.Integer,
            _ => parameter.Kind == argument.Kind && (parameter.Kind != KsTypeKind.UserType || Equals(parameter.UserType, argument.UserType)),
        };
    }

    private KsType Resolve()
    {
        if (this.Source.Map.FindScalar("type")?.Text is not { } text)
        {
            return KsType.Any;
        }

        var depth = 0;
        while (text.EndsWith("[]", StringComparison.Ordinal))
        {
            text = text[..^2];
            depth++;
        }

        var element = KsType.FindBuiltIn(text);
        if (element is null)
        {
            var parsed = ExpressionParser.ParseReference(text);
            if (parsed.Succeeded && owner.LookUpType(parsed.Path) is { } user)
            {
                element = KsType.UserTypeOf(user);
            }
        }

        element ??= KsType.Any;
        if (element.Kind == KsTypeKind.Integer && this.Source.Map.FindScalar("enum")?.Text is { } enumText
            && owner.LookUpEnum(enumText.Split("::")) is { } definition)
        {
            element = KsType.EnumOf(definition);
        }

        for (var i = 0; i < depth; i++)
        {
            element = KsType.ArrayOf(element);
        }

        return element;
    }
}

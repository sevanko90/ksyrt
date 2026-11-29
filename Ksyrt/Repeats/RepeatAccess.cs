using System;
using System.Collections.Generic;
using Ksyrt.Attributes;
using Ksyrt.Types;

namespace Ksyrt.Repeats;

/// <summary>
/// How the elements of a repeated attribute are found, worked out from the spec alone, before
/// anything is read. A host that wants to say "this format is read from the start" asks for it.
/// </summary>
public enum RepeatAccess
{
    /// <summary>
    /// Every element is the same size the spec fixes and the count is given (<c>repeat: expr</c>):
    /// element <i>i</i> is at <c>start + i × size</c>, constant time, nothing walked or stored.
    /// </summary>
    Arithmetic,

    /// <summary>
    /// Elements vary in size but each one's end follows from sizes alone - a <c>size:</c>, a length
    /// field, fixed-size parts - so a walk reads only those sizes and runs close to the input's read speed.
    /// </summary>
    SizeOnlyWalk,

    /// <summary>
    /// An element's end is found only by parsing it (a terminator, a type with no size, a nested
    /// repeat, a <c>repeat-until</c> that tests values): the walk reads every byte, once, forward.
    /// </summary>
    FullParseWalk,
}

/// <summary>What an element of a repeated attribute needs from earlier elements of the same array.</summary>
public enum LookBackKind
{
    /// <summary>Nothing: an element is placed and read from where it starts alone.</summary>
    None,

    /// <summary>
    /// A fixed number of elements back (<c>items[_index - 1].delta</c>): each checkpoint keeps what
    /// those reads need, so any element is reachable from the nearest checkpoint.
    /// </summary>
    Constant,

    /// <summary>
    /// Any other reference to the array from its own elements: the array can only be read forwards
    /// from its start, and a query under a budget comes back pending until that has been done.
    /// </summary>
    Arbitrary,
}

/// <summary>Works out a repeated attribute's <see cref="RepeatAccess"/>.</summary>
internal static class RepeatAnalysis
{
    [ThreadStatic]
    private static List<TypeDefinition>? inProgress;

    /// <summary>The class of the repeated attribute whose plan is <paramref name="plan"/>.</summary>
    public static RepeatAccess AccessOf(AttributePlan plan)
    {
        if (plan.Problem is not null || plan.Unsupported is not null || plan.Element is null)
        {
            return RepeatAccess.FullParseWalk;
        }

        if (plan.Repeat == RepeatKind.Count && plan.Element.FixedBits >= 0)
        {
            return RepeatAccess.Arithmetic;
        }

        if (plan.Repeat == RepeatKind.Until)
        {
            return RepeatAccess.FullParseWalk;
        }

        return ElementEndsBySizes(plan.Element) ? RepeatAccess.SizeOnlyWalk : RepeatAccess.FullParseWalk;
    }

    private static bool ElementEndsBySizes(ElementPlan element)
    {
        if (element.Contents is not null)
        {
            return true;
        }

        if (element.SizeMode == SizeMode.ToEnd)
        {
            return false;
        }

        if (element.Switch is { } choice)
        {
            foreach (var shape in choice.Shapes)
            {
                if (!ShapeEndsBySizes(element, shape))
                {
                    return false;
                }
            }

            return choice.Else is null || ShapeEndsBySizes(element, choice.Else);
        }

        return element.Shape is { } single && ShapeEndsBySizes(element, single);
    }

    private static bool ShapeEndsBySizes(ElementPlan element, Shape shape)
    {
        if (element.SizeMode == SizeMode.Expression)
        {
            return true;
        }

        switch (shape.Kind)
        {
            case ShapeKind.Integer or ShapeKind.Float or ShapeKind.Bits:
                return true;
            case ShapeKind.User:
                return element.Terminator < 0 && TypeEndsBySizes(shape.User!);
            default:
                return false;
        }
    }

    private static bool TypeEndsBySizes(TypeDefinition type)
    {
        var active = inProgress ??= [];
        if (active.Contains(type))
        {
            return false;
        }

        active.Add(type);
        try
        {
            foreach (var attribute in type.Seq)
            {
                var plan = attribute.GetPlan();
                if (plan.Problem is not null || plan.Unsupported is not null || plan.Element is null)
                {
                    return false;
                }

                var fine = plan.Repeat switch
                {
                    RepeatKind.None => ElementEndsBySizes(plan.Element),
                    RepeatKind.Count => plan.Element.FixedBits >= 0,
                    _ => false,
                };
                if (!fine)
                {
                    return false;
                }
            }

            return true;
        }
        finally
        {
            active.Remove(type);
        }
    }
}

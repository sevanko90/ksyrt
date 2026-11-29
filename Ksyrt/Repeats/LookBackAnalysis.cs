using System.Collections.Generic;
using System.Linq;
using Ksyrt.Attributes;
using Ksyrt.Expressions;
using Ksyrt.Types;

namespace Ksyrt.Repeats;

/// <summary>
/// What the elements of one repeated attribute read of earlier elements of the same array, found
/// from the checked expressions alone: <see cref="Kind"/>, and for an accelerated constant look-back
/// how far back (<see cref="Reach"/>) and which value instances of the element type are read
/// (<see cref="ValueSlots"/>). Immutable.
/// </summary>
internal sealed class LookBackInfo
{
    /// <summary>No element reads another.</summary>
    public static readonly LookBackInfo None = new(LookBackKind.None, 0, [], false);

    private LookBackInfo(LookBackKind kind, int reach, int[] valueSlots, bool accelerated)
    {
        this.Kind = kind;
        this.Reach = reach;
        this.ValueSlots = valueSlots;
        this.IsAccelerated = accelerated;
    }

    /// <summary>What kind: constant only when checkpoints can carry it, otherwise arbitrary.</summary>
    public LookBackKind Kind { get; }

    /// <summary>For a constant look-back, how many elements back the furthest reference goes.</summary>
    public int Reach { get; }

    /// <summary>The slots of the element type's value instances that are read through the array: their values are what a checkpoint keeps.</summary>
    public int[] ValueSlots { get; }

    /// <summary>Whether checkpoints carry this look-back: a constant one over elements a checkpoint can put back.</summary>
    public bool IsAccelerated { get; }

    /// <summary>The furthest an accelerated reference may reach back.</summary>
    internal const int MaxReach = 8;

    /// <summary>Finds what the elements of <paramref name="array"/> read of the array.</summary>
    public static LookBackInfo Of(AttributeDefinition array)
    {
        var plan = array.GetPlan();
        if (plan.Repeat == RepeatKind.None || plan.Problem is not null || plan.Unsupported is not null || plan.Element is null)
        {
            return None;
        }

        var element = plan.Element.Switch is null && plan.Element.Shape is { Kind: ShapeKind.User } shape ? shape : null;
        var reaches = new List<int>();
        var values = new HashSet<int>();
        var arbitrary = false;

        foreach (var expression in plan.AllExpressions())
        {
            Scan(expression, array, plan, element, inOwnerScope: true, reaches, values, ref arbitrary);
        }

        if (element?.User is { } type)
        {
            foreach (var attribute in type.Seq.Concat(type.Instances))
            {
                var inner = attribute.GetPlan();
                foreach (var expression in inner.AllExpressions())
                {
                    Scan(expression, array, plan, element, inOwnerScope: false, reaches, values, ref arbitrary);
                }
            }
        }

        if (!arbitrary && reaches.Count == 0)
        {
            return None;
        }

        var supported = element is not null
            && plan.Repeat != RepeatKind.Until
            && plan.Element.SizeMode != SizeMode.ToEnd
            && plan.Element.Terminator < 0
            && plan.Element.Contents is null
            && values.Count > 0;
        if (arbitrary || !supported || reaches.Max() > MaxReach)
        {
            // Everything the element type computes may be read, so a forward pass computes it all.
            var all = element?.User is { } user ? user.Instances.Where(instance => instance.IsValueInstance).Select(instance => instance.Slot).ToArray() : [];
            return new LookBackInfo(LookBackKind.Arbitrary, 0, all, false);
        }

        return new LookBackInfo(LookBackKind.Constant, reaches.Max(), [.. values.OrderBy(slot => slot)], true);
    }

    private static void Scan(KsExpression expression, AttributeDefinition array, AttributePlan plan, Shape? element, bool inOwnerScope, List<int> reaches, HashSet<int> values, ref bool arbitrary)
    {
        var handled = new HashSet<SubscriptNode>();
        var nodes = expression.Nodes().ToList();
        foreach (var node in nodes)
        {
            if (node is MemberNode { Target: SubscriptNode subscript } member && IsOwnArray(subscript.Target, array, inOwnerScope))
            {
                handled.Add(subscript);
                var reach = ReachOf(subscript.Index, plan, element, inOwnerScope);
                if (reach <= 0)
                {
                    arbitrary = true;
                    continue;
                }

                reaches.Add(reach);
                if (Slots.KindOf(member.Slot) == Slots.Instance && element?.User is { } user
                    && Slots.IndexOf(member.Slot) < user.Instances.Count && user.Instances[Slots.IndexOf(member.Slot)].IsValueInstance)
                {
                    values.Add(member.Slot);
                }
            }
        }

        foreach (var node in nodes)
        {
            if (node is SubscriptNode subscript && !handled.Contains(subscript) && IsOwnArray(subscript.Target, array, inOwnerScope))
            {
                arbitrary = true;
            }
        }
    }

    private static bool IsOwnArray(BoundNode target, AttributeDefinition array, bool inOwnerScope)
    {
        if (inOwnerScope)
        {
            return target is NameNode name && name.Slot == array.Slot;
        }

        // From the element type: _parent.name (or _root.name when the array's type is the root), of the array's owner.
        return target is MemberNode { Target: NameNode via } member
            && member.Slot == array.Slot
            && (via.Slot == Slots.Parent || via.Slot == Slots.Root)
            && via.Type.UserType is { } reached
            && ReferenceEquals(reached, array.Owner);
    }

    /// <summary>How many elements back <paramref name="index"/> reaches (<c>_index - k</c>), or 0 when it is anything else.</summary>
    private static int ReachOf(BoundNode index, AttributePlan plan, Shape? element, bool inOwnerScope)
    {
        if (index is not ArithmeticNode { Operator: BinaryOperator.Subtract } minus
            || minus.Right is not ConstantNode { Constant: var constant }
            || !constant.TryGetInt64(out var k) || k < 1 || k > 1_000)
        {
            return 0;
        }

        var isIndex = minus.Left is NameNode current && (inOwnerScope
            ? current.Slot == Slots.Index
            : Slots.KindOf(current.Slot) == Slots.Param && element is not null
                && Slots.IndexOf(current.Slot) < element.Arguments.Length
                && element.Arguments[Slots.IndexOf(current.Slot)].Nodes().First() is NameNode { Slot: var passed } && passed == Slots.Index);
        return isIndex ? (int)k : 0;
    }
}

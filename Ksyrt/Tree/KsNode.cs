using System;
using System.Collections.Generic;
using System.Globalization;
using Ksyrt.Attributes;
using Ksyrt.Budgets;
using Ksyrt.Expressions;
using Ksyrt.Processing;
using Ksyrt.Repeats;
using Ksyrt.Specs;
using Ksyrt.Streams;
using Ksyrt.Types;

namespace Ksyrt.Tree;

/// <summary>
/// One place in a read format: the root, an attribute or instance of an object, or an element of
/// an array. A node is a small struct over the memoised object graph - it holds no result of its
/// own, so a host can copy it, keep it and drop it freely - and everything about it is found when
/// asked: where it lies, whether it has a value, the value, its children. Asking never throws: a
/// node that cannot be read has <see cref="KsNodeStatus.Failed"/> and an <see cref="Error"/>, and
/// its siblings stay readable; one that needs bytes still to arrive is
/// <see cref="KsNodeStatus.Incomplete"/>.
///
/// <para>A node's identity is the path of attribute names and element numbers from the root, which
/// stays the same for the life of the tree: <see cref="Equals(KsNode)"/> compares it, and
/// <see cref="Path"/> spells it for use as a key.</para>
/// </summary>
public readonly struct KsNode : IEquatable<KsNode>
{
    private readonly KsTree? tree;
    private readonly object? holder;
    private readonly long position;
    private readonly KsBudget? budget;

    internal KsNode(KsTree tree, object holder, long position, KsBudget? budget = null)
    {
        this.tree = tree;
        this.holder = holder;
        this.position = position;
        this.budget = budget;
    }

    /// <summary>
    /// This node, with every query through it and through every node reached from it - child,
    /// element, <c>Locate</c> path - metered by <paramref name="budget"/>. A query that would pass it
    /// stops and comes back pending, with what it did kept. A node without a budget is unlimited,
    /// which is right for a small format and for a background thread, and wrong for drawing a
    /// screen. Equality ignores the budget: the result is the same place in the same tree.
    /// </summary>
    /// <param name="budget">The meter; the host refills it (<see cref="KsBudget.Refill"/>) once a frame. Not thread-safe.</param>
    public KsNode Budgeted(KsBudget budget)
    {
        ArgumentNullException.ThrowIfNull(budget);
        return this.Metered(budget);
    }

    /// <summary>Whether this is a node of a tree; false for <c>default</c>.</summary>
    public bool IsValid => this.tree is not null;

    /// <summary>The attribute's or instance's name; the type's name for the root. An element has its array's name.</summary>
    public string Name => this.holder switch
    {
        UnresolvedChild waiting => waiting.Name,
        KsTree t => t.Compiled.Root.Name,
        KsObject owner => this.MemberOf(owner).Name,
        KsArray array => array.Attribute.Name,
        MissingMember missing => missing.Name,
        _ => string.Empty,
    };

    /// <summary>For an element of an array, its number; -1 for anything else.</summary>
    public long Index => this.holder is KsArray ? this.position : -1;

    /// <summary>The tree this is a node of; null for <c>default</c>.</summary>
    public KsTree? Tree => this.tree;

    /// <summary>What shape of thing the node is. Not read from the input, except where a switch decides what an attribute is.</summary>
    public KsNodeKind Kind
    {
        get
        {
            using var metered = KsBudget.Install(this.budget);
            switch (this.holder)
            {
                case UnresolvedChild waiting:
                    return waiting.TryResolve(out var resolved) ? resolved.Kind : KsNodeKind.Unknown;
                case KsTree:
                    return KsNodeKind.Object;
                case KsObject owner:
                    var member = this.MemberOf(owner);
                    var plan = member.GetPlan();
                    return plan.Repeat != RepeatKind.None ? KsNodeKind.Array : this.KindOf(plan, member.GetMemberType(), owner, null);
                case KsArray array:
                    return this.KindOf(array.Attribute.GetPlan(), array.Attribute.GetPlan().ElementType, null, array);
                default:
                    return KsNodeKind.Unknown;
            }
        }
    }

    /// <summary>The node's type as the spec says it: <c>u4</c>, <c>str</c>, a user type's name, <c>u1[]</c>, <c>enum animal</c>.</summary>
    public string TypeText
    {
        get
        {
            switch (this.holder)
            {
                case UnresolvedChild waiting:
                    return waiting.TryResolve(out var resolved) ? resolved.TypeText : "any";
                case KsTree t:
                    return t.Compiled.Root.Name;
                case KsObject owner:
                    return (this.MemberOf(owner).GetMemberType() ?? KsType.Any).ToString();
                case KsArray array:
                    return array.Attribute.GetPlan().ElementType.ToString();
                default:
                    return "any";
            }
        }
    }

    /// <summary>Whether the node has a value, as far as can be told now: placed in the input, and what can be checked about its value cheaply passes.</summary>
    public KsNodeStatus Status
    {
        get
        {
            using var metered = KsBudget.Install(this.budget);
            this.Examine(out var status, out _);
            return status;
        }
    }

    /// <summary>Why the node has no value, when <see cref="Status"/> is <see cref="KsNodeStatus.Failed"/>; otherwise null.</summary>
    public KsError? Error
    {
        get
        {
            using var metered = KsBudget.Install(this.budget);
            this.Examine(out _, out var error);
            return error;
        }
    }

    /// <summary>Where the node lies in the input. An array's range has its end only when its elements are of a fixed size: otherwise the end is a walk's answer, found from the last element.</summary>
    public KsRange Range
    {
        get
        {
            if (this.tree is null || this.tree.IsDisposed)
            {
                return KsRange.None;
            }

            using var metered = KsBudget.Install(this.budget);
            switch (this.holder)
            {
                case UnresolvedChild waiting:
                    return waiting.TryResolve(out var resolved) ? resolved.Range : KsRange.None;
                case KsTree t:
                    return new KsRange(t.Start, -1, 0, -1);
                case KsObject owner:
                    return this.RangeOfMember(owner);
                case KsArray array:
                    return array.GetElementPlacement(this.position, out var placement, out _) == ArrayStatus.Done
                        ? RangeOf(placement)
                        : KsRange.None;
                default:
                    return KsRange.None;
            }
        }
    }

    /// <summary>
    /// How the elements of an array node are found, from the spec alone (reads nothing); null for a
    /// node that is not an array. See <see cref="KsRepeatAnalysis.AnalyseRepeats"/> for the whole spec.
    /// </summary>
    public RepeatAccess? RepeatAccess
    {
        get
        {
            if (this.tree is null || this.holder is not KsObject owner)
            {
                return null;
            }

            var plan = this.MemberOf(owner).GetPlan();
            return plan.Repeat == RepeatKind.None ? null : RepeatAnalysis.AccessOf(plan);
        }
    }

    /// <summary>
    /// For a node whose range is counted in decoded bytes - one under an attribute with a
    /// <c>process:</c>, or that attribute itself, whose contents are the decoded bytes - the
    /// processed attribute they are decoded from; an invalid node (<see cref="IsValid"/> false) when
    /// everything the node reports is of the tree's input. A host maps a range counted in decoded bytes
    /// back to <c>DecodedFrom.Range</c>, the raw bytes the decoding was made from. The processed
    /// attribute's own <see cref="Range"/> is that raw range, and <see cref="AsBytes"/> of a processed
    /// bytes node, like its children's ranges, counts in its decoded bytes.
    /// </summary>
    public KsNode DecodedFrom
    {
        get
        {
            if (this.tree is null || this.tree.IsDisposed)
            {
                return default;
            }

            if (this.holder is UnresolvedChild waiting)
            {
                return waiting.TryResolve(out var resolved) ? resolved.DecodedFrom : default;
            }

            if (this.HasProcess)
            {
                return this;
            }

            var input = this.holder switch
            {
                KsObject owner => (owner.MemoOf(this.MemberOf(owner)).Site?.Stream ?? owner.Io).Input,
                KsArray array => array.Io.Input,
                _ => null,
            };
            return input is ProcessedInput processed ? processed.Source : default;
        }
    }

    /// <summary>Whether the attribute this node is (or is an element of) has a <c>process:</c>.</summary>
    internal bool HasProcess => this.holder switch
    {
        KsObject owner => this.MemberOf(owner).GetPlan().Process is not null,
        KsArray array => array.Attribute.GetPlan().Process is not null,
        _ => false,
    };

    /// <summary>The attribute's <c>doc</c>, or the type's for the root; null when there is none.</summary>
    public string? Doc => this.holder switch
    {
        KsTree t => t.Compiled.Root.Source.Doc,
        KsObject owner => this.MemberOf(owner).Source.Doc,
        KsArray array => array.Attribute.Source.Doc,
        _ => null,
    };

    /// <summary>The attribute's keys that start with <c>-</c> (a host's own, or a tool's), in file order; empty when there are none.</summary>
    public IEnumerable<SpecMapEntry> ExtensionKeys => this.holder switch
    {
        KsObject owner => this.MemberOf(owner).Source.Map.ExtensionEntries,
        KsArray array => array.Attribute.Source.Map.ExtensionEntries,
        KsTree t => t.Compiled.Root.Source.Map.ExtensionEntries,
        _ => [],
    };

    /// <summary>The name of the enum member an enum-typed node's value is; null when the node has no enum, or the value is not one of its members.</summary>
    public string? EnumName
    {
        get
        {
            var evaluation = this.ReadValue();
            return evaluation.IsDone && evaluation.Result.Kind == KsValueKind.Enum && evaluation.Result.EnumDefinition is EnumDefinition definition
                ? definition.NameOf(evaluation.Result.AsInt128())
                : null;
        }
    }

    /// <summary>
    /// The node's identity: <c>/header/entries/3/name</c>, the names and element numbers from the
    /// root. The same for the life of the tree and for any tree over the same spec, so a host
    /// can key rows by it.
    /// </summary>
    public string Path
    {
        get
        {
            switch (this.holder)
            {
                case UnresolvedChild waiting:
                    return waiting.Parent.Path + "/" + waiting.Name;
                case KsTree:
                    return string.Empty;
                case KsObject owner:
                    return PathOf(owner) + "/" + this.MemberOf(owner).Name;
                case KsArray array:
                    return PathOf(array.Owner) + "/" + array.Attribute.Name + "/" + this.position.ToString(CultureInfo.InvariantCulture);
                case MissingMember missing:
                    return "/" + missing.Name;
                default:
                    return string.Empty;
            }
        }
    }

    /// <summary>How many children an object has: its <c>seq</c> attributes, then its instances. An array's count is not known without walking it: use <see cref="TryGetCount"/>.</summary>
    public int ChildCount
    {
        get
        {
            using var metered = KsBudget.Install(this.budget);
            if (this.holder is UnresolvedChild waiting)
            {
                return waiting.TryResolve(out var resolved) ? resolved.ChildCount : 0;
            }

            var owner = this.TryGetObject();
            return owner is null ? 0 : owner.Definition.Seq.Count + owner.Definition.Instances.Count;
        }
    }

    /// <summary>The node's children: an object's <c>seq</c> attributes in order and then its instances; an array's elements as far as they can be found now.</summary>
    public KsNodeChildren Children => new(this);

    /// <summary>
    /// The child of an object called <paramref name="name"/>. A name the object has no member of
    /// gives a node that is failed, never an exception.
    /// </summary>
    /// <param name="name">An attribute's or instance's name.</param>
    public KsNode this[string name]
    {
        get
        {
            if (this.tree is null)
            {
                return default;
            }

            var owner = this.TryGetObject();
            if (owner is null && this.IsStillWaiting())
            {
                return new KsNode(this.tree, new UnresolvedChild(this, name, 0), 0, this.budget);
            }

            if (owner is not null)
            {
                var attribute = owner.Definition.FindAttribute(name);
                if (attribute is not null)
                {
                    var place = attribute.IsInstance ? owner.Definition.Seq.Count + attribute.Index : attribute.Index;
                    return new KsNode(this.tree, owner, place, this.budget);
                }
            }

            return new KsNode(this.tree, new MissingMember(name, owner is null ? $"This node has no children, so none called '{name}'." : $"The type '{owner.Definition.Name}' has no attribute or instance '{name}'."), 0, this.budget);
        }
    }

    /// <summary>
    /// Child number <paramref name="index"/>: for an object, its attributes then instances in
    /// order; for an array, element <paramref name="index"/> - whether or not there is one, which
    /// <see cref="Status"/> says.
    /// </summary>
    /// <param name="index">The child's 0-based place.</param>
    public KsNode this[long index]
    {
        get
        {
            if (this.tree is null)
            {
                return default;
            }

            if (this.Kind == KsNodeKind.Array)
            {
                var array = this.TryGetArray();
                if (array is null && this.IsStillWaiting())
                {
                    return new KsNode(this.tree, new UnresolvedChild(this, null, index), 0, this.budget);
                }

                return array is null
                    ? new KsNode(this.tree, new MissingMember(index.ToString(CultureInfo.InvariantCulture), "The array is not there."), 0, this.budget)
                    : new KsNode(this.tree, array, index, this.budget);
            }

            var owner = this.TryGetObject();
            if (owner is null && this.IsStillWaiting())
            {
                return new KsNode(this.tree, new UnresolvedChild(this, null, index), 0, this.budget);
            }

            if (owner is null || index < 0 || index >= owner.Definition.Seq.Count + owner.Definition.Instances.Count)
            {
                return new KsNode(this.tree, new MissingMember(index.ToString(CultureInfo.InvariantCulture), "There is no such child."), 0, this.budget);
            }

            return new KsNode(this.tree, owner, index, this.budget);
        }
    }

    /// <summary>
    /// How many elements an array has: false until its walk has reached its end (which this
    /// does, simply and in full - budgets arrive with the large-file step), or when it cannot be
    /// walked that far; <see cref="Status"/> and <see cref="ElementsFound"/> say which.
    /// </summary>
    /// <param name="count">The number of elements.</param>
    public bool TryGetCount(out long count)
    {
        count = 0;
        using var metered = KsBudget.Install(this.budget);
        if (this.holder is UnresolvedChild waiting)
        {
            return waiting.TryResolve(out var resolved) && resolved.TryGetCount(out count);
        }

        var array = this.TryGetArray();
        return array is not null && array.TryGetCount(out count, out _) == ArrayStatus.Done;
    }

    /// <summary>How many elements of an array have been found so far, and whether that is all of them.</summary>
    public (long Found, bool IsComplete) ElementsFound
    {
        get
        {
            if (this.holder is UnresolvedChild waiting)
            {
                return waiting.TryResolve(out var resolved) ? resolved.ElementsFound : (0, false);
            }

            var array = this.TryGetArray();
            return array is null ? (0, false) : array.Progress;
        }
    }

    /// <summary>
    /// Reads the node's value: a number, boolean, double, string or byte range, an enum value, or
    /// for an object or array the thing itself. Done only when there is a value; the failure or
    /// incompleteness otherwise says why. Strings are decoded here, and nowhere before; bytes are
    /// a range of the input (<see cref="KsValue.TryGetByteRange"/>), never a copy.
    /// </summary>
    public KsEvaluation ReadValue()
    {
        using var metered = KsBudget.Install(this.budget);
        if (this.tree is null)
        {
            return KsEvaluation.Failed("This is not a node.");
        }

        if (this.tree.IsDisposed)
        {
            return KsEvaluation.Failed("The tree was disposed.");
        }

        switch (this.holder)
        {
            case UnresolvedChild waiting:
                return waiting.TryResolve(out var found)
                    ? found.ReadValue()
                    : waiting.Parent.ReadValue().Status == ExpressionStatus.Pending ? KsEvaluation.Pending : KsEvaluation.Incomplete;
            case KsTree t:
                return KsEvaluation.Done(KsValue.FromObject(t.RootObject));
            case KsObject owner:
                var state = owner.ReadAttribute(this.MemberOf(owner), out var value, out var error);
                return KsObject.ToEvaluation(state, value, error);
            case KsArray array:
                var elementState = array.ReadElement(this.position, out var elementValue, out var elementError);
                return KsObject.ToEvaluation(elementState, elementValue, elementError);
            case MissingMember missing:
                return KsEvaluation.Failed(missing.Message);
            default:
                return KsEvaluation.Failed("This is not a node.");
        }
    }

    /// <summary>The node's integer value (a <c>u8</c> above <see cref="long.MaxValue"/> comes back as its bit pattern); 0 when it has none - check <see cref="Status"/>.</summary>
    public long AsInteger()
    {
        var evaluation = this.ReadValue();
        if (evaluation.IsDone && evaluation.Result.Kind is KsValueKind.Integer or KsValueKind.Enum)
        {
            return evaluation.Result.TryGetInt64(out var number) ? number : evaluation.Result.TryGetUInt64(out var big) ? unchecked((long)big) : 0;
        }

        return 0;
    }

    /// <summary>The node's value as a floating-point number; 0 when it has none or is not one.</summary>
    public double AsDouble()
    {
        var evaluation = this.ReadValue();
        return evaluation.IsDone && evaluation.Result.Kind == KsValueKind.Float ? evaluation.Result.AsDouble() : 0;
    }

    /// <summary>The node's value as a boolean; false when it has none or is not one.</summary>
    public bool AsBoolean()
    {
        var evaluation = this.ReadValue();
        return evaluation.IsDone && evaluation.Result.Kind == KsValueKind.Boolean && evaluation.Result.AsBoolean();
    }

    /// <summary>The node's text, decoded now; null when it has none or is not a string.</summary>
    public string? AsString()
    {
        var evaluation = this.ReadValue();
        return evaluation.IsDone && evaluation.Result.Kind == KsValueKind.String ? evaluation.Result.AsString() : null;
    }

    /// <summary>
    /// Where a bytes node's bytes are in the input - a range, not a copy. For a string node, where
    /// its encoded bytes are is not kept; the range is empty. Empty when the node has no bytes.
    /// </summary>
    public ByteRange AsBytes()
    {
        var evaluation = this.ReadValue();
        return evaluation.IsDone && evaluation.Result.TryGetByteRange(out _, out var range) ? range : default;
    }

    /// <summary>Whether <paramref name="other"/> is the same place in the same tree.</summary>
    public bool Equals(KsNode other)
        => ReferenceEquals(this.tree, other.tree)
           && (this.holder is UnresolvedChild || other.holder is UnresolvedChild
               ? this.Path == other.Path
               : ReferenceEquals(this.holder, other.holder) && this.position == other.position);

    /// <inheritdoc/>
    public override bool Equals(object? obj) => obj is KsNode other && this.Equals(other);

    /// <inheritdoc/>
    public override int GetHashCode() => this.tree is null ? 0 : this.StructuralHash();

    /// <summary>The node's path and type, for debugging.</summary>
    public override string ToString() => $"{this.Path} : {this.TypeText}";

    /// <summary>Whether two nodes are the same place in the same tree.</summary>
    public static bool operator ==(KsNode left, KsNode right) => left.Equals(right);

    /// <summary>Whether two nodes are different places.</summary>
    public static bool operator !=(KsNode left, KsNode right) => !left.Equals(right);

    internal KsBudget? Budget => this.budget;

    /// <summary>
    /// A hash of the node's identity - its tree and the names and element numbers from the root -
    /// worked out from the holder chain without building the path, so a node found through a pending
    /// parent hashes as the node it resolves to, which it is equal to.
    /// </summary>
    private int StructuralHash()
    {
        switch (this.holder)
        {
            case KsTree t:
                return System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(t);
            case KsObject owner:
                return HashCode.Combine(ObjectHash(owner), this.MemberOf(owner).Name.GetHashCode(StringComparison.Ordinal));
            case KsArray array:
                return HashCode.Combine(HashCode.Combine(ObjectHash(array.Owner), array.Attribute.Name.GetHashCode(StringComparison.Ordinal)), this.position);
            case UnresolvedChild waiting:
                return waiting.IsIndexed
                    ? HashCode.Combine(waiting.Parent.StructuralHash(), waiting.Index)
                    : HashCode.Combine(waiting.Parent.StructuralHash(), waiting.Name.GetHashCode(StringComparison.Ordinal));
            case MissingMember missing:
                return HashCode.Combine(System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(this.tree), missing.Name.GetHashCode(StringComparison.Ordinal));
            default:
                return 0;
        }
    }

    private static int ObjectHash(KsObject owner)
    {
        if (owner.Container is null || owner.Member is null)
        {
            return System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(owner.Tree);
        }

        var hash = HashCode.Combine(ObjectHash(owner.Container), owner.Member.Name.GetHashCode(StringComparison.Ordinal));
        return owner.ElementIndex >= 0 ? HashCode.Combine(hash, owner.ElementIndex) : hash;
    }

    /// <summary>Whether this node's own value is not there yet - pending or incomplete, not failed - so its children cannot be found yet but will be.</summary>
    private bool IsStillWaiting() => this.ReadValue().Status is ExpressionStatus.Pending or ExpressionStatus.Incomplete;

    /// <summary>This node with <paramref name="meter"/> installed as its budget, which <see cref="Budgeted"/> does not allow for the unlimited one.</summary>
    /// <summary>
    /// This node under <paramref name="meter"/>. A node found through a pending parent resolves through
    /// that parent, so the parent is metered too, all the way up: otherwise resolving it would spend the
    /// budget it was found under, which may be another thread's.
    /// </summary>
    internal KsNode Metered(KsBudget meter)
    {
        if (this.tree is null)
        {
            return default;
        }

        var holder = this.holder is UnresolvedChild waiting ? waiting.Under(meter) : this.holder!;
        return new KsNode(this.tree, holder, this.position, meter);
    }

    /// <summary>Does the work <see cref="KsTree.Settle"/> promises, under this node's own meter.</summary>
    internal SettleStatus SettleWork()
    {
        using var metered = KsBudget.Install(this.budget);
        if (this.holder is MissingMember)
        {
            return SettleStatus.Done;
        }

        var kind = this.Kind;
        ValueState state;
        if (kind == KsNodeKind.Array)
        {
            var array = this.TryGetArray();
            if (array is null)
            {
                return Finished(this.ReadValue().Status);
            }

            var counted = array.TryGetCount(out _, out _);
            if (counted == ArrayStatus.Done)
            {
                var whole = array.PlaceAll();
                return whole.State switch
                {
                    PlacementState.Incomplete => SettleStatus.Incomplete,
                    PlacementState.Pending => SettleStatus.Stopped,
                    _ => SettleStatus.Done,
                };
            }

            return counted switch
            {
                ArrayStatus.Incomplete => SettleStatus.Incomplete,
                ArrayStatus.Pending => SettleStatus.Stopped,
                _ => SettleStatus.Done,
            };
        }

        if (kind == KsNodeKind.Object)
        {
            var owner = this.TryGetObject();
            if (owner is null)
            {
                return Finished(this.ReadValue().Status);
            }

            state = owner.PlaceAll().State switch
            {
                PlacementState.Incomplete => ValueState.Incomplete,
                PlacementState.Pending => ValueState.Pending,
                _ => ValueState.Done,
            };
            return state switch
            {
                ValueState.Incomplete => SettleStatus.Incomplete,
                ValueState.Pending => SettleStatus.Stopped,
                _ => SettleStatus.Done,
            };
        }

        return Finished(this.ReadValue().Status);
    }

    private static SettleStatus Finished(ExpressionStatus status) => status switch
    {
        ExpressionStatus.Incomplete => SettleStatus.Incomplete,
        ExpressionStatus.Pending => SettleStatus.Stopped,
        _ => SettleStatus.Done,
    };

    internal KsObject? TryGetObject()
    {
        if (this.holder is UnresolvedChild waiting)
        {
            return waiting.TryResolve(out var resolved) ? resolved.TryGetObject() : null;
        }

        if (this.tree is null || this.tree.IsDisposed)
        {
            return null;
        }

        if (this.holder is KsTree t)
        {
            return t.RootObject;
        }

        if (this.Kind != KsNodeKind.Object)
        {
            return null;
        }

        var evaluation = this.ReadValue();
        return evaluation.IsDone && evaluation.Result.Kind == KsValueKind.Object ? evaluation.Result.AsObject() as KsObject : null;
    }

    internal KsArray? TryGetArray()
    {
        if (this.holder is UnresolvedChild waiting)
        {
            return waiting.TryResolve(out var resolved) ? resolved.TryGetArray() : null;
        }

        if (this.tree is null || this.tree.IsDisposed || this.holder is not KsObject owner)
        {
            return null;
        }

        var member = this.MemberOf(owner);
        var plan = member.GetPlan();
        if (plan.Repeat == RepeatKind.None || plan.Problem is not null)
        {
            return null;
        }

        var evaluation = this.ReadValue();
        return evaluation.IsDone && evaluation.Result.Kind == KsValueKind.Array ? evaluation.Result.AsArray() as KsArray : null;
    }

    internal static KsNode ElementOf(KsTree tree, KsArray array, long index, KsBudget? budget) => new(tree, array, index, budget);

    private static string PathOf(KsObject owner)
    {
        if (owner.Container is null || owner.Member is null)
        {
            return string.Empty;
        }

        var path = PathOf(owner.Container) + "/" + owner.Member.Name;
        return owner.ElementIndex >= 0 ? path + "/" + owner.ElementIndex.ToString(CultureInfo.InvariantCulture) : path;
    }

    private static KsRange RangeOf(Placement placement)
    {
        if (placement.State != PlacementState.Placed)
        {
            return KsRange.None;
        }

        var bits = placement.EndBits - placement.StartBits;
        var bitOffset = (int)(placement.StartBits & 7);
        return new KsRange(placement.StartByte, ((placement.StartBits + bits + 7) >> 3) - placement.StartByte, bitOffset, bits);
    }

    private AttributeDefinition MemberOf(KsObject owner)
    {
        var seq = owner.Definition.Seq.Count;
        return this.position < seq ? owner.Definition.Seq[(int)this.position] : owner.Definition.Instances[(int)this.position - seq];
    }

    private KsNodeKind KindOf(AttributePlan plan, KsType? type, KsObject? owner, KsArray? array)
    {
        var kind = KindOfType(type ?? KsType.Any);
        if (kind != KsNodeKind.Unknown || plan.Element?.Switch is null)
        {
            return kind;
        }

        // A switch whose cases differ: what it is depends on what its value selects.
        Placement? placement = null;
        if (owner is not null)
        {
            var member = this.MemberOf(owner);
            placement = member.IsInstance ? owner.PlaceInstance(member) : owner.PlaceSeq(member.Index);
        }
        else if (array is not null && array.GetElementPlacement(this.position, out var found, out _) == ArrayStatus.Done)
        {
            placement = found;
        }

        return placement?.Shape is { } shape ? KindOfType(shape.Type) : KsNodeKind.Unknown;
    }

    private static KsNodeKind KindOfType(KsType type) => type.Kind switch
    {
        KsTypeKind.Integer or KsTypeKind.Float or KsTypeKind.Boolean or KsTypeKind.Enum => KsNodeKind.Scalar,
        KsTypeKind.String => KsNodeKind.String,
        KsTypeKind.Bytes => KsNodeKind.Bytes,
        KsTypeKind.UserType => KsNodeKind.Object,
        KsTypeKind.Array => KsNodeKind.Array,
        _ => KsNodeKind.Unknown,
    };

    private void Examine(out KsNodeStatus status, out KsError? error)
    {
        status = KsNodeStatus.Ready;
        error = null;
        if (this.tree is null)
        {
            status = KsNodeStatus.Failed;
            error = KsError.Spec("This is not a node.");
            return;
        }

        if (this.tree.IsDisposed)
        {
            status = KsNodeStatus.Failed;
            error = new KsError(KsErrorKind.Disposed, "TreeDisposed", "The tree was disposed.");
            return;
        }

        switch (this.holder)
        {
            case UnresolvedChild waiting:
                if (!waiting.TryResolve(out var found))
                {
                    status = waiting.Parent.ReadValue().Status == ExpressionStatus.Pending ? KsNodeStatus.Pending : KsNodeStatus.Incomplete;
                    return;
                }

                found.Examine(out status, out error);
                return;
            case MissingMember missing:
                status = KsNodeStatus.Failed;
                error = KsError.Spec(missing.Message);
                return;
            case KsObject owner:
                this.ExamineMember(owner, out status, out error);
                return;
            case KsArray array:
                switch (array.GetElementPlacement(this.position, out var placement, out error))
                {
                    case ArrayStatus.Incomplete:
                        status = KsNodeStatus.Incomplete;
                        return;
                    case ArrayStatus.Pending:
                        status = KsNodeStatus.Pending;
                        return;
                    case ArrayStatus.PastEnd:
                        status = KsNodeStatus.Failed;
                        error = KsError.Expression($"The array has no element {this.position}.");
                        return;
                    case ArrayStatus.Failed:
                        status = KsNodeStatus.Failed;
                        return;
                }

                if (placement.State == PlacementState.Absent)
                {
                    status = KsNodeStatus.Absent;
                    return;
                }

                if (NeedsValueCheck(array.Attribute.GetPlan(), placement))
                {
                    this.Settle(array.ReadElement(this.position, out _, out error), ref status);
                }

                return;
        }
    }

    private void ExamineMember(KsObject owner, out KsNodeStatus status, out KsError? error)
    {
        status = KsNodeStatus.Ready;
        error = null;
        var member = this.MemberOf(owner);
        var plan = member.GetPlan();
        if (plan.Problem is not null || plan.Unsupported is not null)
        {
            status = KsNodeStatus.Failed;
            error = plan.Problem ?? plan.Unsupported;
            return;
        }

        if (member.IsValueInstance)
        {
            this.Settle(owner.ReadAttribute(member, out _, out error), ref status);
            return;
        }

        if (plan.Repeat != RepeatKind.None && !member.IsInstance)
        {
            // An array is ready as soon as it starts somewhere: finding where it ends is a walk.
            ExamineArrayStart(owner, member, out status, out error);
            return;
        }

        var placement = member.IsInstance ? owner.PlaceInstance(member) : owner.PlaceSeq(member.Index);
        switch (placement.State)
        {
            case PlacementState.Incomplete:
                status = KsNodeStatus.Incomplete;
                return;
            case PlacementState.Pending:
                status = KsNodeStatus.Pending;
                return;
            case PlacementState.Failed:
                status = KsNodeStatus.Failed;
                error = placement.Error;
                return;
            case PlacementState.Absent:
                status = KsNodeStatus.Absent;
                return;
        }

        if (plan.Repeat == RepeatKind.None && NeedsValueCheck(plan, placement))
        {
            this.Settle(owner.ReadAttribute(member, out _, out error), ref status);
        }
    }

    private static void ExamineArrayStart(KsObject owner, AttributeDefinition member, out KsNodeStatus status, out KsError? error)
    {
        var start = owner.StartOfSeq(member.Index);
        error = start.Error;
        status = start.State switch
        {
            PlacementState.Incomplete => KsNodeStatus.Incomplete,
            PlacementState.Pending => KsNodeStatus.Pending,
            PlacementState.Failed => KsNodeStatus.Failed,
            PlacementState.Absent => KsNodeStatus.Absent,
            _ => KsNodeStatus.Ready,
        };
    }

    private static bool NeedsValueCheck(AttributePlan plan, Placement placement)
        => plan.Valid is not null
           || plan.Element?.Contents is not null
           || plan.Process is not null
           || placement.Shape?.Kind is ShapeKind.Integer or ShapeKind.Float or ShapeKind.Bits;

    private void Settle(ValueState state, ref KsNodeStatus status)
    {
        status = state switch
        {
            ValueState.Done => KsNodeStatus.Ready,
            ValueState.Absent => KsNodeStatus.Absent,
            ValueState.Incomplete => KsNodeStatus.Incomplete,
            ValueState.Pending => KsNodeStatus.Pending,
            _ => KsNodeStatus.Failed,
        };
    }

    private KsRange RangeOfMember(KsObject owner)
    {
        var member = this.MemberOf(owner);
        var plan = member.GetPlan();
        if (plan.Problem is not null || member.IsValueInstance)
        {
            return KsRange.None;
        }

        if (plan.Repeat != RepeatKind.None && !member.IsInstance)
        {
            // Where an array starts is one answer whatever has been read; where it ends is a walk's
            // answer, so it is part of the range only when the spec says it without one.
            var start = owner.StartOfSeq(member.Index);
            if (start.State != PlacementState.Placed)
            {
                return KsRange.None;
            }

            var array = owner.GetArray(member, plan, owner.MemoOf(member), owner.Io, start.StartBits);
            return array.IsArithmetic && array.PlaceAll() is { State: PlacementState.Placed } whole
                ? RangeOf(whole)
                : new KsRange(start.StartBits >> 3, -1, (int)(start.StartBits & 7), -1);
        }

        var placement = member.IsInstance ? owner.PlaceInstance(member) : owner.PlaceSeq(member.Index);
        return RangeOf(placement);
    }

    /// <summary>
    /// A child of a node whose own value is still pending or incomplete: found once the node is, so
    /// a host can write <c>root.Budgeted(b)["a"][3]["c"]</c> and ask the result - which says pending
    /// until the path resolves, rather than being failed for good.
    /// </summary>
    private sealed class UnresolvedChild(KsNode parent, string? name, long index)
    {
        public KsNode Parent { get; } = parent;

        /// <summary>Whether it is child number <see cref="Index"/> rather than the child called <see cref="Name"/>.</summary>
        public bool IsIndexed { get; } = name is null;

        public long Index { get; } = index;

        public string Name { get; } = name ?? index.ToString(CultureInfo.InvariantCulture);

        /// <summary>The same child, found through its parent under <paramref name="meter"/>.</summary>
        public UnresolvedChild Under(KsBudget meter) => new(this.Parent.Metered(meter), this.IsIndexed ? null : this.Name, this.Index);

        /// <summary>The node this stands for, once its parent has resolved; false while it has not.</summary>
        public bool TryResolve(out KsNode node)
        {
            node = !this.IsIndexed ? this.Parent[this.Name] : this.Parent[this.Index];
            return node.holder is not UnresolvedChild;
        }
    }

    /// <summary>What a name that is not a member stands for: a node that is failed, with the reason.</summary>
    private sealed class MissingMember(string name, string message)
    {
        public string Name { get; } = name;

        public string Message { get; } = message;
    }
}

/// <summary>
/// The children of a node, as <c>foreach</c> finds them: an object's attributes then instances;
/// an array's elements, from the first, as far as the array can be walked now (a failed element
/// is the last one given, and an element that needs bytes not yet arrived ends the sequence).
/// </summary>
public readonly struct KsNodeChildren : IEnumerable<KsNode>
{
    private readonly KsNode parent;

    internal KsNodeChildren(KsNode parent) => this.parent = parent;

    /// <summary>An enumerator over the children.</summary>
    public Enumerator GetEnumerator() => new(this.parent);

    /// <inheritdoc/>
    IEnumerator<KsNode> IEnumerable<KsNode>.GetEnumerator() => this.GetEnumerator();

    /// <inheritdoc/>
    System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => this.GetEnumerator();

    /// <summary>Walks the children of a node without allocating.</summary>
    public struct Enumerator : IEnumerator<KsNode>
    {
        private readonly KsNode parent;
        private readonly KsObject? owner;
        private readonly KsArray? array;
        private long next;
        private bool done;

        internal Enumerator(KsNode parent)
        {
            this.parent = parent;
            this.array = parent.Kind == KsNodeKind.Array ? parent.TryGetArray() : null;
            this.owner = this.array is null ? parent.TryGetObject() : null;
            this.next = 0;
            this.done = false;
            this.Current = default;
        }

        /// <summary>The current child.</summary>
        public KsNode Current { get; private set; }

        /// <inheritdoc/>
        readonly object System.Collections.IEnumerator.Current => this.Current;

        /// <summary>Moves to the next child; false when there are no more to find.</summary>
        public bool MoveNext()
        {
            if (this.done || this.parent.Tree is not { } tree)
            {
                return false;
            }

            if (this.owner is not null)
            {
                if (this.next >= this.owner.Definition.Seq.Count + this.owner.Definition.Instances.Count)
                {
                    this.done = true;
                    return false;
                }

                this.Current = new KsNode(tree, this.owner, this.next++, this.parent.Budget);
                return true;
            }

            if (this.array is not null)
            {
                using var metered = KsBudget.Install(this.parent.Budget);
                switch (this.array.GetElementPlacement(this.next, out _, out _))
                {
                    case ArrayStatus.Done:
                        break;
                    case ArrayStatus.Failed:
                        this.done = true;
                        break;
                    default:
                        // Not found now (not arrived, or over budget): the sequence ends here, and a new enumeration tries again.
                        this.done = true;
                        return false;
                }

                this.Current = KsNode.ElementOf(tree, this.array, this.next++, this.parent.Budget);
                return true;
            }

            this.done = true;
            return false;
        }

        /// <inheritdoc/>
        public readonly void Reset() => throw new NotSupportedException();

        /// <inheritdoc/>
        public readonly void Dispose()
        {
        }
    }
}

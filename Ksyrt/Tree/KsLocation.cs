using System;
using System.Collections.Generic;
using Ksyrt.Attributes;
using Ksyrt.Budgets;
using Ksyrt.Repeats;
using Ksyrt.Streams;
using Ksyrt.Types;

namespace Ksyrt.Tree;

/// <summary>How a <see cref="KsTree.Locate"/> ended.</summary>
public enum KsLocationStatus
{
    /// <summary>The path reaches the deepest node whose range holds the byte.</summary>
    Found,

    /// <summary>The budget ran out first. The path holds what was found; the progress is kept, so asking again after a refill carries on.</summary>
    Pending,

    /// <summary>The byte is past what has arrived of an input still arriving, or the path needs bytes that have not.</summary>
    Incomplete,

    /// <summary>The byte is before the format starts or past where it ends.</summary>
    Outside,
}

/// <summary>
/// Which node holds a byte of the input: the path from the root down to the deepest node whose
/// range contains it, each node carrying the budget the query was made with. When the status is
/// not <see cref="KsLocationStatus.Found"/> the path is what was settled before it stopped
/// (the root, at least, unless the byte is <see cref="KsLocationStatus.Outside"/>).
/// </summary>
public readonly struct KsLocation
{
    internal KsLocation(KsLocationStatus status, KsNode[] nodes)
    {
        this.Status = status;
        this.Nodes = nodes;
    }

    /// <summary>How the query ended.</summary>
    public KsLocationStatus Status { get; }

    /// <summary>The nodes from the root down; empty for <c>default</c> and for a byte outside the format.</summary>
    public IReadOnlyList<KsNode> Nodes { get; }

    /// <summary>The deepest node found; <c>default</c> when there is none.</summary>
    public KsNode Deepest => this.Nodes is { Count: > 0 } nodes ? nodes[nodes.Count - 1] : default;
}

/// <summary>Finds the node holding a byte, top down, doing only the work that needs.</summary>
internal static class Locator
{
    public static KsLocation Locate(KsTree tree, long offset, KsBudget? budget)
    {
        using var metered = KsBudget.Install(budget);
        if (tree.IsDisposed || offset < tree.Start)
        {
            return new KsLocation(KsLocationStatus.Outside, []);
        }

        var nodes = new List<KsNode> { new(tree, tree, 0, budget) };
        var owner = tree.RootObject;
        var isRoot = true;
        while (true)
        {
            var step = Within(tree, owner, offset * 8, budget, out var attributeNode, out var elementNode, out var pastEnd);
            switch (step)
            {
                case Step.Pending:
                    return new KsLocation(KsLocationStatus.Pending, [.. nodes]);
                case Step.Incomplete:
                    return new KsLocation(KsLocationStatus.Incomplete, [.. nodes]);
                case Step.Nothing:
                    return isRoot && pastEnd
                        ? new KsLocation(KsLocationStatus.Outside, [])
                        : new KsLocation(KsLocationStatus.Found, [.. nodes]);
            }

            nodes.Add(attributeNode);
            var deepest = attributeNode;
            if (elementNode.IsValid)
            {
                nodes.Add(elementNode);
                deepest = elementNode;
            }

            isRoot = false;
            var kind = deepest.Kind;
            if (kind is KsNodeKind.Scalar or KsNodeKind.String or KsNodeKind.Bytes || deepest.HasProcess || deepest.TryGetObject() is not { } inner)
            {
                return new KsLocation(KsLocationStatus.Found, [.. nodes]);
            }

            owner = inner;
        }
    }

    private enum Step
    {
        Found,
        Nothing,
        Pending,
        Incomplete,
    }

    /// <summary>
    /// Which <c>seq</c> attribute of <paramref name="owner"/> holds the bit, found by placing the
    /// attributes in order; for a repeated one, <paramref name="elementNode"/> is the element.
    /// <paramref name="pastEnd"/> says the bit is after every attribute, not in a gap between them.
    /// </summary>
    private static Step Within(KsTree tree, KsObject owner, long bit, KsBudget? budget, out KsNode attributeNode, out KsNode elementNode, out bool pastEnd)
    {
        attributeNode = default;
        elementNode = default;
        pastEnd = false;
        var seq = owner.Definition.Seq;
        for (var k = 0; k < seq.Count; k++)
        {
            var attribute = seq[k];
            var plan = attribute.GetPlan();
            var start = owner.StartOfSeq(k);
            switch (start.State)
            {
                case PlacementState.Incomplete:
                    return Step.Incomplete;
                case PlacementState.Pending:
                    return Step.Pending;
                case PlacementState.Failed:
                    return Step.Nothing;
                case PlacementState.Absent:
                    continue;
            }

            if (bit < start.StartBits || plan.Problem is not null || plan.Unsupported is not null || plan.Element is null)
            {
                return Step.Nothing;
            }

            if (plan.Repeat != RepeatKind.None)
            {
                var array = owner.GetArray(attribute, plan, owner.MemoOf(attribute), owner.Io, start.StartBits);
                switch (array.FindElementAt(bit, out var index))
                {
                    case ArrayStatus.Pending:
                        return Step.Pending;
                    case ArrayStatus.Incomplete:
                        return Step.Incomplete;
                    case ArrayStatus.PastEnd:
                        continue;
                    case ArrayStatus.Failed:
                        return Step.Nothing;
                }

                attributeNode = new KsNode(tree, owner, attribute.Index, budget);
                elementNode = KsNode.ElementOf(tree, array, index, budget);
                return Step.Found;
            }

            var placement = owner.PlaceSeq(k);
            switch (placement.State)
            {
                case PlacementState.Incomplete:
                    return Step.Incomplete;
                case PlacementState.Pending:
                    return Step.Pending;
                case PlacementState.Failed:
                    return Step.Nothing;
                case PlacementState.Absent:
                    continue;
            }

            if (bit < placement.EndBits)
            {
                attributeNode = new KsNode(tree, owner, attribute.Index, budget);
                return Step.Found;
            }
        }

        pastEnd = true;
        return Step.Nothing;
    }
}

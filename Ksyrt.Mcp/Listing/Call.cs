using Ksyrt.Budgets;
using Ksyrt.Mcp.Paths;
using Ksyrt.Mcp.Sessions;
using Ksyrt.Tree;

namespace Ksyrt.Mcp.Listing;

/// <summary>
/// What one call may spend, and the root it reads through: a budget of its own (256 MB read, a million
/// steps), so a node it cannot finish comes back <c>pending</c> and the call still answers. Nothing runs
/// between calls; what each call works out stays in the tree's memos for the next.
/// </summary>
internal sealed class Call
{
    private static readonly TimeSpan SettlingTime = TimeSpan.FromSeconds(10);

    private readonly KsTree tree;

    /// <summary>Starts a call on <paramref name="session"/>, with a fresh budget.</summary>
    /// <param name="session">The session's tree to read.</param>
    /// <param name="limits">What the call may spend; null for <see cref="CallLimits.Standard"/>.</param>
    public Call(Session session, CallLimits? limits)
    {
        this.tree = session.Tree;
        var allowed = limits ?? CallLimits.Standard;
        this.Budget = new KsBudget(allowed.BytesRead, allowed.Steps);
        this.Root = session.Tree.Root.Budgeted(this.Budget);
    }

    /// <summary>What this call may spend; every node it reaches is metered by it.</summary>
    public KsBudget Budget { get; }

    /// <summary>The tree's root, metered by this call's budget.</summary>
    public KsNode Root { get; }

    /// <summary>The node <paramref name="path"/> names, metered by this call's budget.</summary>
    /// <param name="path">A path in either form.</param>
    /// <exception cref="ModelContextProtocol.McpException">The path is malformed or names nothing.</exception>
    public KsNode Find(string? path) => NodePath.Find(this.Root, path);

    /// <summary>
    /// Finishes <paramref name="node"/> - its value, or an object's end, or an array's count - if it can be done in
    /// ten seconds, so the node asked about is not the one left pending; only the nodes around it can be.
    /// </summary>
    /// <param name="node">The node the call was asked about.</param>
    /// <param name="stopping">Fires when the client cancels the call.</param>
    public void Settle(KsNode node, CancellationToken stopping)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(stopping);
        timeout.CancelAfter(SettlingTime);
        this.tree.Settle(node, timeout.Token);
    }
}

/// <summary>What one call may spend before the nodes it has not finished come back pending.</summary>
/// <param name="BytesRead">How many bytes of the input it may read.</param>
/// <param name="Steps">How many attributes or elements it may place.</param>
internal sealed record CallLimits(long BytesRead, long Steps)
{
    /// <summary>What a call gets: 256 MB read and a million steps.</summary>
    public static CallLimits Standard { get; } = new(256L << 20, 1_000_000);
}

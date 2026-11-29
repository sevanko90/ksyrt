using System;
using System.Threading;

namespace Ksyrt.Budgets;

/// <summary>
/// A meter of work a host hands to the queries it makes through a node
/// (<see cref="Tree.KsNode.Budgeted"/>): how many bytes they may read and how many steps - an
/// attribute or element placed - they may take, together. A query that would go past it stops and
/// comes back <i>pending</i> (<see cref="Expressions.KsEvaluation.Pending"/>,
/// <see cref="Tree.KsNodeStatus.Pending"/>) with the progress it made kept, so asking again after
/// <see cref="Refill"/> - or after a <c>Settle</c> - carries on instead of starting over. A result
/// already worked out costs nothing, however spent the budget is.
///
/// <para>A budget is not thread-safe: it belongs to one thread's queries at a time. The runtime has
/// no threads of its own and never blocks; a single read larger than the whole budget (a
/// terminator scan over gigabytes) cannot finish under it, which is what <c>Settle</c> is for.</para>
/// </summary>
public sealed class KsBudget
{
    [ThreadStatic]
    private static KsBudget? active;

    private readonly long bytesAllowed;
    private readonly long stepsAllowed;
    private long bytesLeft;
    private long stepsLeft;
    private bool refused;
    private bool settling;

    /// <summary>A budget of <paramref name="bytesRead"/> bytes read and <paramref name="steps"/> steps.</summary>
    /// <param name="bytesRead">How many bytes of the input the queries through it may read; never negative.</param>
    /// <param name="steps">How many attributes or elements they may place; never negative.</param>
    public KsBudget(long bytesRead, long steps)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(bytesRead);
        ArgumentOutOfRangeException.ThrowIfNegative(steps);
        this.bytesAllowed = bytesRead;
        this.stepsAllowed = steps;
        this.bytesLeft = bytesRead;
        this.stepsLeft = steps;
    }

    /// <summary>
    /// What a node without a budget uses: it never runs out. Right for a small format and for a
    /// background thread, wrong for drawing a screen. Not to be refilled or spent.
    /// </summary>
    public static KsBudget Unlimited { get; } = new(long.MaxValue, long.MaxValue);

    /// <summary>Whether a query has been stopped by this budget since it was made or last refilled, or either allowance is used up.</summary>
    public bool IsSpent => this.refused || this.bytesLeft <= 0 || this.stepsLeft <= 0;

    /// <summary>Whether the thread's work is metered at all: some budget other than <see cref="Unlimited"/> is installed.</summary>
    internal static KsBudget? Active => active;

    /// <summary>
    /// Whether work that cannot be done a little at a time - decoding a buffer - may run on this
    /// thread: when no budget meters it (the work is unbudgeted) or when it is a settle's, which is
    /// the host's background work. Under a budget a host made it comes back pending instead.
    /// </summary>
    internal static bool MayRunToCompletion => active is null || active.settling;

    /// <summary>The event that ends the thread's unbudgeted work, which a settle sets; never fires when the thread has no settle.</summary>
    internal static CancellationToken StoppingNow => active?.Stopping ?? default;

    /// <summary>The event that ends unbudgeted work in a settle; default for a budget a host made.</summary>
    internal CancellationToken Stopping { get; private init; }

    /// <summary>Whether a settle was stopped by its token, as opposed to being out of budget (which it never is).</summary>
    internal bool StoppedByRequest => this.Stopping.IsCancellationRequested;

    /// <summary>Gives back everything the budget was made with and forgets that it ever refused a query. One per frame.</summary>
    public void Refill()
    {
        if (ReferenceEquals(this, Unlimited))
        {
            return;
        }

        this.bytesLeft = this.bytesAllowed;
        this.stepsLeft = this.stepsAllowed;
        this.refused = false;
    }

    /// <summary>A meter that never runs out but stops work when <paramref name="stopping"/> fires.</summary>
    internal static KsBudget Stoppable(CancellationToken stopping) => new(long.MaxValue, long.MaxValue) { Stopping = stopping, settling = true };

    /// <summary>
    /// Makes <paramref name="budget"/> the one the calling thread's work is charged to, until the
    /// returned scope is disposed. A node with no budget installs none.
    /// </summary>
    internal static Scope Install(KsBudget? budget)
    {
        var wanted = budget is null || ReferenceEquals(budget, Unlimited) ? null : budget;
        var before = active;
        if (ReferenceEquals(before, wanted))
        {
            return new Scope(before, changed: false);
        }

        active = wanted;
        return new Scope(before, changed: true);
    }

    /// <summary>Charges one step to the thread's budget; false (and nothing done) when it has none left.</summary>
    internal static bool TrySpendStep()
    {
        var meter = active;
        return meter is null || meter.Spend(0, 1);
    }

    /// <summary>Charges <paramref name="count"/> bytes read to the thread's budget; false when it has not that many left.</summary>
    internal static bool TrySpendBytes(long count)
    {
        var meter = active;
        return meter is null || meter.Spend(count, 0);
    }

    private bool Spend(long bytes, long steps)
    {
        if (this.Stopping.IsCancellationRequested || bytes > this.bytesLeft || steps > this.stepsLeft)
        {
            this.refused = true;
            return false;
        }

        this.bytesLeft -= bytes;
        this.stepsLeft -= steps;
        return true;
    }

    /// <summary>Puts the previous budget back when disposed.</summary>
    internal readonly struct Scope(KsBudget? previous, bool changed) : IDisposable
    {
        /// <summary>Restores the budget that was installed before.</summary>
        public void Dispose()
        {
            if (changed)
            {
                active = previous;
            }
        }
    }
}

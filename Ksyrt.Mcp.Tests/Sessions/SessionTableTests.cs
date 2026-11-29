using Ksyrt.Budgets;
using Ksyrt.Mcp.Files;
using Ksyrt.Mcp.Sessions;
using Ksyrt.Mcp.Tests.Support;
using ModelContextProtocol;

namespace Ksyrt.Mcp.Tests.Sessions;

public sealed class SessionTableTests : IDisposable
{
    private const string Ksy = """
        meta:
          id: tiny
        seq:
          - id: first
            type: u1
        """;

    private readonly TempFolder folder = new();
    private readonly SessionTable table = new(new FileRoots([]));
    private readonly string file;

    public SessionTableTests()
    {
        this.file = this.folder.Write("tiny.bin", [1, 2, 3]);
    }

    public void Dispose()
    {
        this.table.Dispose();
        this.folder.Dispose();
    }

    private Task<Session> OpenAsync() => this.table.OpenAsync(this.file, null, Ksy, null);

    [Fact]
    public async Task HandlesAreNumberedInTheOrderTheyAreOpened()
    {
        var first = await this.OpenAsync();
        var second = await this.OpenAsync();

        Assert.Equal("t1", first.Name);
        Assert.Equal("t2", second.Name);
        Assert.Equal(2, this.table.Count);
    }

    [Fact]
    public async Task ARunReachesTheSessionByItsHandle()
    {
        var opened = await this.OpenAsync();

        var same = await this.table.RunAsync(opened.Name, session => ReferenceEquals(session, opened), CancellationToken.None);

        Assert.True(same);
    }

    [Fact]
    public async Task AHandleNeverGivenIsAnErrorSayingHowToGetOne()
    {
        await this.OpenAsync();

        var error = await Assert.ThrowsAsync<McpException>(() => this.table.RunAsync("t9", session => 0, CancellationToken.None));
        var nonsense = await Assert.ThrowsAsync<McpException>(() => this.table.RunAsync("banana", session => 0, CancellationToken.None));

        Assert.Contains("no tree 't9'", error.Message);
        Assert.Contains("open", error.Message);
        Assert.Contains("no tree 'banana'", nonsense.Message);
    }

    [Fact]
    public async Task ACloseHandleSaysItIsClosedAndToOpenItAgain()
    {
        var opened = await this.OpenAsync();

        Assert.True(await this.table.CloseAsync(opened.Name));
        var error = await Assert.ThrowsAsync<McpException>(() => this.table.RunAsync(opened.Name, session => 0, CancellationToken.None));

        Assert.Contains("'t1' is closed", error.Message);
        Assert.Contains("Open the file again", error.Message);
    }

    [Fact]
    public async Task ClosingTwiceIsNotAnErrorButClosingAHandleNeverGivenIs()
    {
        var opened = await this.OpenAsync();

        Assert.True(await this.table.CloseAsync(opened.Name));
        Assert.False(await this.table.CloseAsync(opened.Name));
        await Assert.ThrowsAsync<McpException>(() => this.table.CloseAsync("t7"));
    }

    [Fact]
    public async Task ClosingDisposesTheTreeAndReleasesTheFile()
    {
        var opened = await this.OpenAsync();

        await this.table.CloseAsync(opened.Name);

        Assert.True(opened.IsClosed);
        Assert.Equal(KsErrorKind.Disposed, opened.Tree.Root["first"].Error?.Kind);
        File.Delete(this.file);
        Assert.False(File.Exists(this.file));
    }

    [Fact]
    public async Task TheSeventeenthOpenClosesTheLeastRecentlyUsed()
    {
        var sessions = new List<Session>();
        for (var i = 0; i < SessionTable.Capacity; i++)
        {
            sessions.Add(await this.OpenAsync());
        }

        // t1 was the oldest, but a call on it makes t2 the least recently used.
        await this.table.RunAsync("t1", session => 0, CancellationToken.None);
        var seventeenth = await this.OpenAsync();

        Assert.Equal(SessionTable.Capacity, this.table.Count);
        Assert.True(sessions[1].IsClosed);
        Assert.False(sessions[0].IsClosed);
        var error = await Assert.ThrowsAsync<McpException>(() => this.table.RunAsync("t2", session => 0, CancellationToken.None));
        Assert.Contains("closed", error.Message);
        Assert.Equal("t17", seventeenth.Name);
        Assert.Equal(0, await this.table.RunAsync("t1", session => 0, CancellationToken.None));
    }

    [Fact]
    public async Task DisposingTheTableClosesEverySession()
    {
        var first = await this.OpenAsync();
        var second = await this.OpenAsync();

        this.table.Dispose();

        Assert.True(first.IsClosed);
        Assert.True(second.IsClosed);
        Assert.Equal(0, this.table.Count);
    }

    [Fact]
    public async Task CallsOnOneHandleRunOneAtATime()
    {
        var opened = await this.OpenAsync();
        var running = 0;
        var most = 0;

        async Task<int> Call()
        {
            return await this.table.RunAsync(opened.Name, session =>
            {
                var now = Interlocked.Increment(ref running);
                InterlockedMax(ref most, now);
                Thread.Sleep(20);
                Interlocked.Decrement(ref running);
                return 0;
            }, CancellationToken.None);
        }

        await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => Call()));

        Assert.Equal(1, most);
    }

    [Fact]
    public async Task CallsOnDifferentHandlesRunInParallel()
    {
        var first = await this.OpenAsync();
        var second = await this.OpenAsync();
        using var both = new Barrier(2);

        // Each call waits for the other inside its work, which only happens if they are in it at the same time.
        Task<bool> Call(Session session) => this.table.RunAsync(session.Name, _ => both.SignalAndWait(TimeSpan.FromSeconds(10)), CancellationToken.None);

        var results = await Task.WhenAll(Call(first), Call(second));

        Assert.All(results, Assert.True);
    }

    [Fact]
    public async Task ClosingWaitsForTheCallRunningOnTheTree()
    {
        var opened = await this.OpenAsync();
        using var started = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        var call = this.table.RunAsync(opened.Name, session =>
        {
            started.Set();
            release.Wait(TimeSpan.FromSeconds(10));
            return session.IsClosed;
        }, CancellationToken.None);
        started.Wait(TimeSpan.FromSeconds(10));

        var closing = this.table.CloseAsync(opened.Name);
        await Task.Delay(50);
        Assert.False(closing.IsCompleted);
        release.Set();

        Assert.False(await call);
        await closing;
        Assert.True(opened.IsClosed);
    }

    [Fact]
    public async Task ACallQueuedBehindACloseFindsTheTreeClosed()
    {
        var opened = await this.OpenAsync();
        using var started = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        var running = this.table.RunAsync(opened.Name, session =>
        {
            started.Set();
            release.Wait(TimeSpan.FromSeconds(10));
            return 0;
        }, CancellationToken.None);
        started.Wait(TimeSpan.FromSeconds(10));
        var closing = this.table.CloseAsync(opened.Name);
        var queued = this.table.RunAsync(opened.Name, session => 0, CancellationToken.None);

        release.Set();
        await running;
        await closing;

        await Assert.ThrowsAsync<McpException>(() => queued);
    }

    [Fact]
    public async Task AFileThatIsNotThereIsAToolErrorAndNoHandleIsKept()
    {
        var error = await Assert.ThrowsAsync<McpException>(() => this.table.OpenAsync(Path.Combine(this.folder.Path, "missing.bin"), null, Ksy, null));

        Assert.Contains("missing.bin", error.Message);
        Assert.Equal(0, this.table.Count);
    }

    [Fact]
    public async Task ASpecGivenTwiceOrNotAtAllIsAToolError()
    {
        var both = await Assert.ThrowsAsync<McpException>(() => this.table.OpenAsync(this.file, "x.ksy", Ksy, null));
        var neither = await Assert.ThrowsAsync<McpException>(() => this.table.OpenAsync(this.file, null, null, null));

        Assert.Contains("exactly one", both.Message);
        Assert.Contains("exactly one", neither.Message);
    }

    [Fact]
    public async Task ASpecWithErrorsStillOpensAndKeepsItsProblems()
    {
        var opened = await this.table.OpenAsync(this.file, null, "meta:\n  id: broken\nseq:\n  - id: a\n    type: nonesuch\n", null);

        Assert.NotEmpty(opened.Problems);
        Assert.Contains(opened.Problems, problem => problem.Message.Contains("nonesuch", StringComparison.Ordinal));
        Assert.Equal(1, this.table.Count);
    }

    private static void InterlockedMax(ref int target, int candidate)
    {
        int seen;
        do
        {
            seen = Volatile.Read(ref target);
        }
        while (candidate > seen && Interlocked.CompareExchange(ref target, candidate, seen) != seen);
    }
}

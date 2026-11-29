using System.Collections.Concurrent;
using System.Globalization;
using Ksyrt.Mcp.Files;
using ModelContextProtocol;

namespace Ksyrt.Mcp.Sessions;

/// <summary>
/// The open trees by name, at most <see cref="Capacity"/> of them: opening one more closes the least
/// recently used. Calls on one tree run one at a time and calls on different trees in parallel; that
/// lock is the server's choice, and the core stays lock-free. Disposing the table closes every session.
/// </summary>
internal sealed class SessionTable(FileRoots roots) : IDisposable
{
    /// <summary>The most trees open at once.</summary>
    public const int Capacity = 16;

    private readonly ConcurrentDictionary<string, Session> open = new(StringComparer.Ordinal);
    private readonly Lock registering = new();
    private long issued;
    private long clock;

    /// <summary>Where files may be read from.</summary>
    public FileRoots Roots { get; } = roots;

    /// <summary>How many sessions are open.</summary>
    public int Count => this.open.Count;

    /// <summary>
    /// Opens <paramref name="file"/> with a spec and registers it, closing the least recently used session first
    /// when the table is full.
    /// </summary>
    /// <param name="file">The file to read.</param>
    /// <param name="specFile">A path to a <c>.ksy</c> file, or null when the spec is text.</param>
    /// <param name="specText">The spec's YAML, or null when it is a file.</param>
    /// <param name="importDirs">More folders to find imports in; null for none.</param>
    /// <exception cref="McpException">A path is outside the roots or cannot be read, or the spec is not given exactly once.</exception>
    public async Task<Session> OpenAsync(string file, string? specFile, string? specText, IReadOnlyList<string>? importDirs)
    {
        var name = "t" + Interlocked.Increment(ref this.issued).ToString(CultureInfo.InvariantCulture);
        var session = Session.Open(name, this.Roots, file, specFile, specText, importDirs);
        Session? evicted = null;
        lock (this.registering)
        {
            if (this.open.Count >= Capacity)
            {
                evicted = this.open.Values.MinBy(candidate => candidate.LastUsed);
                this.open.TryRemove(evicted!.Name, out _);
            }

            session.LastUsed = Interlocked.Increment(ref this.clock);
            this.open[name] = session;
        }

        if (evicted is not null)
        {
            await Dispose(evicted);
        }

        return session;
    }

    /// <summary>
    /// Runs <paramref name="work"/> on the session called <paramref name="name"/>, alone on that tree, on a
    /// thread-pool thread: the work is synchronous reading, which must not hold the message loop.
    /// </summary>
    /// <param name="name">A name <see cref="OpenAsync"/> gave.</param>
    /// <param name="work">What to do with the session.</param>
    /// <param name="stopping">Fires when the client cancels the call or the server is shutting down.</param>
    /// <exception cref="McpException">The name was never given, or its session has been closed.</exception>
    public async Task<T> RunAsync<T>(string name, Func<Session, T> work, CancellationToken stopping)
    {
        var session = this.Find(name);
        await session.Gate.WaitAsync(stopping);
        try
        {
            if (session.IsClosed)
            {
                throw Closed(name);
            }

            session.LastUsed = Interlocked.Increment(ref this.clock);
            return await Task.Run(() => work(session), CancellationToken.None);
        }
        finally
        {
            session.Gate.Release();
        }
    }

    /// <summary>Closes the session called <paramref name="name"/>, after any call running on it. Returns false when it was already closed.</summary>
    /// <param name="name">A name <see cref="OpenAsync"/> gave.</param>
    /// <exception cref="McpException">The name was never given.</exception>
    public async Task<bool> CloseAsync(string name)
    {
        if (this.open.TryRemove(name, out var session))
        {
            await Dispose(session);
            return true;
        }

        return this.WasIssued(name)
            ? false
            : throw Unknown(name);
    }

    /// <summary>Closes every session; for shutdown.</summary>
    public void Dispose()
    {
        foreach (var name in this.open.Keys)
        {
            if (this.open.TryRemove(name, out var session))
            {
                Dispose(session).GetAwaiter().GetResult();
            }
        }
    }

    private static async Task Dispose(Session session)
    {
        await session.Gate.WaitAsync();
        try
        {
            session.Dispose();
        }
        finally
        {
            session.Gate.Release();
        }
    }

    private Session Find(string name)
    {
        if (this.open.TryGetValue(name, out var session))
        {
            return session;
        }

        throw this.WasIssued(name) ? Closed(name) : Unknown(name);
    }

    /// <summary>Whether the server ever gave out <paramref name="name"/>: handles are numbered in order, so one not in the table was closed.</summary>
    private bool WasIssued(string name)
    {
        var number = name.Length > 1 && name[0] == 't' && long.TryParse(name.AsSpan(1), NumberStyles.None, CultureInfo.InvariantCulture, out var n) ? n : 0;
        return number >= 1 && number <= Interlocked.Read(ref this.issued);
    }

    private static McpException Unknown(string name)
        => new($"There is no tree '{name}': handles are the ones 'open' returned (t1, t2, ...). Open the file first.");

    private static McpException Closed(string name)
        => new($"The tree '{name}' is closed (it was closed, or it was the least recently used of {Capacity} open trees). Open the file again.");
}

using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using Ksyrt.Dump;
using Ksyrt.Tree;

namespace Ksyrt.Tests.Support;

/// <summary>Dumping a node to a string, with markers no input or spec is likely to write, and running a dump under a time limit.</summary>
public static class DumpedNodes
{
    /// <summary>What a node a budget stopped is written as.</summary>
    public const string Pending = "@@pending@@";

    /// <summary>What a node whose bytes have not arrived is written as.</summary>
    public const string Incomplete = "@@incomplete@@";

    /// <summary>What a failed node's error follows.</summary>
    public const string Error = "@@error@@";

    private static readonly KsDumpOptions Options = new() { PendingMarker = Pending, IncompleteMarker = Incomplete, ErrorPrefix = Error };

    /// <summary>The JSON <see cref="KsDump"/> writes for <paramref name="node"/>.</summary>
    public static string Of(KsNode node)
    {
        var buffer = new MemoryStream();
        using (var writer = new Utf8JsonWriter(buffer, new JsonWriterOptions { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping }))
        {
            KsDump.Write(node, writer, Options);
        }

        return Encoding.UTF8.GetString(buffer.ToArray());
    }

    /// <summary>Whether <paramref name="dump"/> holds a node no budget let be worked out.</summary>
    public static bool HasPending(string dump) => dump.Contains(Pending, StringComparison.Ordinal);

    /// <summary>
    /// Runs <paramref name="work"/> and fails the test if it takes longer than <paramref name="limit"/>: a case that hangs is a bug, and
    /// would otherwise hang the run. A hung case leaves its thread behind.
    /// </summary>
    /// <typeparam name="T">What the work gives.</typeparam>
    /// <param name="what">What is being run, for the failure's message.</param>
    /// <param name="limit">How long it may take.</param>
    /// <param name="work">The work.</param>
    public static T Within<T>(string what, TimeSpan limit, Func<T> work)
    {
        var task = Task.Factory.StartNew(work, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
        if (!task.Wait(limit))
        {
            throw new Xunit.Sdk.XunitException($"{what} did not finish in {limit.TotalSeconds:0} s.");
        }

        return task.Result;
    }
}

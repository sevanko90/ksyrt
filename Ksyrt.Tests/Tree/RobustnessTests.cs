using System.Text.Json;
using Ksyrt.Budgets;
using Ksyrt.Input;
using Ksyrt.Tests.Support;
using Ksyrt.Tree;

namespace Ksyrt.Tests.Tree;

/// <summary>
/// Hostile inputs against the gallery's formats: each sample cut short at 64 places, with bytes flipped at 64
/// others and replaced by 64 random inputs of its length. Whatever the bytes, dumping the tree never throws, finishes,
/// and gives the same answer unbudgeted as when asked a little at a time under a small budget; and an input that
/// arrives in pieces dumps, at every step, as a prefix of what it finally is.
/// </summary>
public class RobustnessTests
{
    /// <summary>How many of each damage a sample gets: 64, or what <c>KSYRT_ROBUSTNESS_VARIANTS</c> says, for a longer hunt by hand (the seeds are fixed, so more variants only add to the 64).</summary>
    private static readonly int Variants = int.TryParse(Environment.GetEnvironmentVariable("KSYRT_ROBUSTNESS_VARIANTS"), out var wanted) && wanted > 0 ? wanted : 64;

    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(60);

    private static int settles;

    /// <summary>What is done to a sample to make a hostile input.</summary>
    public enum Damage
    {
        Truncated,
        Corrupted,
        Random,
    }

    public static TheoryData<string, string, Damage> Cases
    {
        get
        {
            var data = new TheoryData<string, string, Damage>();
            foreach (var sample in GalleryFormats.Samples)
            {
                foreach (var damage in Enum.GetValues<Damage>())
                {
                    data.Add(sample.Format, sample.Name, damage);
                }
            }

            return data;
        }
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void AnyInput_DumpsWithoutThrowing_AndTheSameUnderABudgetRefilledUntilDone(string format, string name, Damage damage)
    {
        var sample = GalleryFormats.Sample(format, name);
        var spec = GalleryFormats.Load(format);
        var original = sample.ReadBytes();
        var random = new Random(NodeWalk.Seed($"{sample}/{damage}"));

        for (var variant = 0; variant < Variants; variant++)
        {
            var input = Make(damage, original, variant, random);
            var label = $"{sample} {damage} #{variant} ({input.Length} bytes)";

            var whole = DumpedNodes.Within(label, Limit, () =>
            {
                using var tree = spec.Open(new MemoryInput(input));
                return DumpedNodes.Of(tree.Root);
            });
            var piecemeal = DumpedNodes.Within(label + " under a budget", Limit, () => DumpUnderABudget(spec, input, random.Next(8, 65), label));

            Assert.True(whole == piecemeal, $"{label}: unbudgeted and under a budget the dumps differ.{Environment.NewLine}{Excerpt(whole, piecemeal)}");
            Assert.False(DumpedNodes.HasPending(whole), $"{label}: an unbudgeted dump holds a pending node.");
            Assert.DoesNotContain(DumpedNodes.Incomplete, whole, StringComparison.Ordinal);
        }
    }

    [Theory]
    [MemberData(nameof(GalleryFormats.SampleData), MemberType = typeof(GalleryFormats))]
    public void AnInputArrivingInPieces_DumpsAsAPrefixOfWhatItBecomes(string format, string name)
    {
        var sample = GalleryFormats.Sample(format, name);
        var spec = GalleryFormats.Load(format);
        var bytes = sample.ReadBytes();
        var random = new Random(NodeWalk.Seed(sample + "/growing"));

        // Once the whole input has arrived, and once it ends short of it: what the settled dump is.
        foreach (var settledAt in new[] { bytes.Length, random.Next(bytes.Length) })
        {
            var final = DumpedNodes.Within(sample.ToString(), Limit, () =>
            {
                using var settledTree = spec.Open(new MemoryInput(bytes[..settledAt]));
                return DumpedNodes.Of(settledTree.Root);
            });

            var input = new GrowingInput(bytes[..settledAt], arrived: 0);
            using var tree = spec.Open(input);
            var arrived = 0;
            while (arrived < settledAt)
            {
                var step = Math.Min(settledAt - arrived, random.Next(1, Math.Max(2, settledAt / 6)));
                arrived += step;
                input.Arrive(step);
                var partial = DumpedNodes.Within($"{sample} at {arrived}", Limit, () => DumpedNodes.Of(tree.Root));
                var difference = Inconsistency(partial, final);
                Assert.True(difference is null, $"{sample}, {arrived} of {settledAt} bytes arrived: {difference}");
            }

            input.SettleHere();
            Assert.Equal(final, DumpedNodes.Of(tree.Root));
        }
    }

    [Theory]
    [InlineData("meta: {id: t, endian: le}\nseq:\n  - {id: n, type: u4}\n  - {id: items, type: u1, repeat: expr, repeat-expr: n}\n")]
    [InlineData("meta: {id: t, endian: le}\nseq:\n  - {id: n, type: u4}\n  - {id: items, type: u2, repeat: expr, repeat-expr: n}\n  - {id: after, type: u1}\n")]
    [InlineData("meta: {id: t, endian: le}\nseq:\n  - {id: n, type: u4}\n  - {id: items, type: rec, repeat: expr, repeat-expr: n}\ntypes:\n  rec:\n    seq:\n      - {id: len, type: u1}\n      - {id: body, size: len}\n")]
    [InlineData("meta: {id: t, endian: le}\nseq:\n  - {id: n, type: u4}\n  - {id: items, size: n}\n  - {id: after, type: u1}\n")]
    [InlineData("meta: {id: t, endian: le}\nseq:\n  - {id: n, type: u4}\n  - {id: items, type: rec, size: n}\ntypes:\n  rec:\n    seq:\n      - {id: x, type: u1, repeat: eos}\n")]
    public void ARepeatOrASizeOfFourBillion_OverTenBytes_EndsAtTheEndOfTheInput_AsOneError(string ksy)
    {
        var dump = DumpedNodes.Within("a huge count", TimeSpan.FromSeconds(20), () =>
        {
            using var tree = OpenedSpec.Over(ksy, [0xFF, 0xFF, 0xFF, 0xEF, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10]);
            return DumpedNodes.Of(tree.Root);
        });

        Assert.True(dump.Length < 600, dump);
        Assert.Contains(DumpedNodes.Error + " EndOfStreamError", dump, StringComparison.Ordinal);
        Assert.Equal(1, dump.Split("EndOfStreamError").Length - 1);
    }

    [Fact]
    public void ABlobTooLongToFindTheEndOf_UnderABudget_NeedsASettle_AndThenDumpsAsWithoutOne()
    {
        const string Ksy = "meta: {id: t}\nseq:\n  - {id: head, type: u1}\n  - {id: blob, terminator: 0xff}\n  - {id: tail, type: u1}\n";
        var spec = OpenedSpec.Load(Ksy);
        var input = new byte[100_003];
        Array.Fill(input, (byte)'x');
        input[^2] = 0xFF;

        var settledBefore = Volatile.Read(ref settles);
        var budgeted = DumpUnderABudget(spec, input, steps: 16, "a long blob");
        Assert.True(Volatile.Read(ref settles) > settledBefore, "A blob of 100,000 bytes was finished by a budget of 2,048 without a settle.");

        using var tree = spec.Open(new MemoryInput(input));
        Assert.Equal(DumpedNodes.Of(tree.Root), budgeted);
        Assert.Contains("\"tail\":", budgeted, StringComparison.Ordinal);
    }

    /// <summary>The input of a variant: <paramref name="original"/> cut, corrupted or replaced by noise as <paramref name="damage"/> says.</summary>
    private static byte[] Make(Damage damage, byte[] original, int variant, Random random)
    {
        switch (damage)
        {
            case Damage.Truncated:
                // The ends first, then places picked from a fixed seed.
                var cut = variant switch
                {
                    0 => 0,
                    1 => 1,
                    2 => original.Length - 1,
                    3 => original.Length / 2,
                    _ => random.Next(original.Length),
                };
                return original[..cut];
            case Damage.Corrupted:
                var flipped = (byte[])original.Clone();
                for (var flips = 0; flips < 1 + random.Next(Math.Max(1, original.Length / 40)); flips++)
                {
                    flipped[random.Next(flipped.Length)] = (byte)random.Next(256);
                }

                return flipped;
            default:
                var noise = new byte[original.Length];
                random.NextBytes(noise);
                return noise;
        }
    }

    /// <summary>
    /// The dump of the input asked for a little at a time: the budget is refilled and the tree dumped again until nothing is pending.
    /// A budget that is never enough for some node (a read bigger than the whole of it) leaves the dump as it was, and that node is
    /// settled, as a host's background thread would. Fails if neither makes progress.
    /// </summary>
    private static string DumpUnderABudget(Ksyrt.Specs.KsySpec spec, byte[] input, int steps, string label)
    {
        using var tree = spec.Open(new MemoryInput(input));
        long bytesAllowed = 2048;
        long stepsAllowed = steps;
        var budget = new KsBudget(bytesAllowed, stepsAllowed);
        string? previous = null;
        var stuck = 0;
        for (var round = 0; round < 10_000; round++)
        {
            // Each round dumps the whole tree again, so a big input would take rounds squared: a host
            // that is not getting there allows a frame more, as the budget here does every few dozen rounds.
            if (round % 32 == 31 && stepsAllowed < 1L << 30)
            {
                budget = new KsBudget(bytesAllowed *= 2, stepsAllowed *= 2);
            }

            budget.Refill();
            var dump = DumpedNodes.Of(tree.Root.Budgeted(budget));
            if (!DumpedNodes.HasPending(dump))
            {
                return dump;
            }

            stuck = dump == previous ? stuck + 1 : 0;
            previous = dump;
            if (stuck >= 3)
            {
                // Three whole budgets and not a node more: what is pending is too big for one.
                budget.Refill();
                var waiting = new List<KsNode>();
                FindPending(tree.Root.Budgeted(budget), waiting, 0);
                Assert.True(waiting.Count > 0, $"{label}: the dump is pending, and no node says it is.");
                foreach (var node in waiting)
                {
                    tree.Settle(node, CancellationToken.None);
                    Interlocked.Increment(ref settles);
                }

                stuck = 0;
            }
        }

        throw new Xunit.Sdk.XunitException($"{label}: 10,000 rounds of a budget of {steps} steps (doubled every 32) did not finish the dump.");
    }

    /// <summary>The nodes under <paramref name="node"/> that are pending, deepest first: what a settle would finish.</summary>
    private static void FindPending(KsNode node, List<KsNode> found, int depth)
    {
        if (depth > 60)
        {
            return;
        }

        if (node.Status == KsNodeStatus.Pending)
        {
            found.Add(node);
            return;
        }

        if (node.Kind is KsNodeKind.Object or KsNodeKind.Array)
        {
            var written = 0L;
            foreach (var child in node.Children)
            {
                FindPending(child, found, depth + 1);
                written++;
            }

            if (node.Kind == KsNodeKind.Array && (!node.TryGetCount(out var count) || written < count))
            {
                found.Add(node);
            }
        }
        else if (node.ReadValue().Status == Ksyrt.Expressions.ExpressionStatus.Pending)
        {
            found.Add(node);
        }
    }

    /// <summary>Why <paramref name="partial"/> is not a prefix of <paramref name="final"/>, or null when it is: every node it has worked out is what it is in the end.</summary>
    private static string? Inconsistency(string partial, string final)
    {
        using var left = JsonDocument.Parse(partial);
        using var right = JsonDocument.Parse(final);
        return Inconsistency("/", left.RootElement, right.RootElement);
    }

    private static string? Inconsistency(string path, JsonElement partial, JsonElement final)
    {
        if (partial.ValueKind == JsonValueKind.String && partial.GetString() == DumpedNodes.Incomplete)
        {
            return null;
        }

        if (partial.ValueKind != final.ValueKind)
        {
            return $"{path}: it is {partial.ValueKind} now ({Short(partial)}) and {final.ValueKind} in the end ({Short(final)})";
        }

        switch (partial.ValueKind)
        {
            case JsonValueKind.Object:
                // A member with no value in the end is left out of the dump, so one that is still to arrive may be in this one and not in that.
                var finalMembers = final.EnumerateObject().ToDictionary(member => member.Name, member => member.Value);
                var lastSeen = -1;
                var finalOrder = finalMembers.Keys.ToList();
                foreach (var member in partial.EnumerateObject())
                {
                    if (!finalMembers.TryGetValue(member.Name, out var inTheEnd))
                    {
                        if (member.Value.ValueKind == JsonValueKind.String && member.Value.GetString() == DumpedNodes.Incomplete)
                        {
                            continue;
                        }

                        return $"{path}: it has the member {member.Name} now ({Short(member.Value)}) and none in the end";
                    }

                    var at = finalOrder.IndexOf(member.Name);
                    if (at < lastSeen)
                    {
                        return $"{path}: its members are not in the same order as in the end";
                    }

                    lastSeen = at;
                    if (Inconsistency(path + member.Name + "/", member.Value, inTheEnd) is { } inside)
                    {
                        return inside;
                    }
                }

                var present = partial.EnumerateObject().Select(member => member.Name).ToHashSet(StringComparer.Ordinal);
                var missing = finalOrder.Where(name => !present.Contains(name)).ToList();
                return missing.Count == 0 ? null : $"{path}: the members {string.Join(",", missing)} are in the end and not now";
            case JsonValueKind.Array:
                // An array that is not all found ends in the marker for the element it could not find, which may be past the last there is.
                var now = partial.GetArrayLength();
                if (now > 0 && partial[now - 1] is { ValueKind: JsonValueKind.String } last && last.GetString() == DumpedNodes.Incomplete)
                {
                    now--;
                }

                if (now > final.GetArrayLength())
                {
                    return $"{path}: it has {now} elements now and {final.GetArrayLength()} in the end";
                }

                for (var i = 0; i < now; i++)
                {
                    if (Inconsistency($"{path}{i}/", partial[i], final[i]) is { } inside)
                    {
                        return inside;
                    }
                }

                return null;
            default:
                return partial.GetRawText() == final.GetRawText() ? null : $"{path}: it is {Short(partial)} now and {Short(final)} in the end";
        }
    }

    private static string Short(JsonElement element) => element.GetRawText() is { Length: > 80 } text ? text[..80] + "..." : element.GetRawText();

    private static string Excerpt(string left, string right)
    {
        var at = 0;
        while (at < left.Length && at < right.Length && left[at] == right[at])
        {
            at++;
        }

        string Around(string text) => text[Math.Max(0, at - 60)..Math.Min(text.Length, at + 60)];
        return $"At character {at}: unbudgeted ...{Around(left)}... and budgeted ...{Around(right)}...";
    }
}

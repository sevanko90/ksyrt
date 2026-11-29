using Ksyrt.Input;
using Ksyrt.Specs;
using Ksyrt.Tests.Support;
using Ksyrt.Tree;

namespace Ksyrt.Tests.Conformance;

/// <summary>
/// Random and truncated inputs against every spec of the suite: whatever the bytes are, reading
/// every node of the tree never throws, never overflows the stack and finishes. Errors are values
/// on the nodes - that is the whole point - so the test asserts only that they stay values.
/// </summary>
public class ConformanceRobustnessTests
{
    private static readonly ReadOptions Options = new() { Processors = SuiteProcessors.Registry };

    private const int NodeLimit = 20_000;

    [Theory]
    [MemberData(nameof(KstCase.IdData), MemberType = typeof(KstCase))]
    public void NoInput_MakesTheTreeThrow(string id)
    {
        var kst = KstCase.Read(id);
        var spec = ConformanceSpecs.Formats.Load(id + ".ksy");
        var original = KstCase.ReadInput(kst.Data);
        var random = new Random(id.GetHashCode(StringComparison.Ordinal));

        foreach (var input in Variants(original, random))
        {
            using var tree = spec.Open(new MemoryInput(input), Options);
            var visited = 0;
            Visit(tree.Root, ref visited, 0);
        }
    }

    private static IEnumerable<byte[]> Variants(byte[] original, Random random)
    {
        yield return [];
        yield return original[..Math.Min(original.Length, 1)];
        yield return original[..(original.Length / 2)];
        yield return original[..Math.Max(0, original.Length - 1)];
        for (var round = 0; round < 3; round++)
        {
            var mutated = (byte[])original.Clone();
            for (var flips = 0; flips < 1 + (mutated.Length / 8); flips++)
            {
                if (mutated.Length > 0)
                {
                    mutated[random.Next(mutated.Length)] = (byte)random.Next(256);
                }
            }

            yield return mutated;
        }

        var noise = new byte[256];
        random.NextBytes(noise);
        yield return noise;
    }

    private static void Visit(KsNode node, ref int visited, int depth)
    {
        if (visited++ >= NodeLimit || depth > 50)
        {
            return;
        }

        _ = node.Status;
        _ = node.Error;
        _ = node.Range;
        _ = node.Kind;
        _ = node.TypeText;
        _ = node.EnumName;
        var value = node.ReadValue();
        _ = value.ToString();
        if (node.Kind is KsNodeKind.Object or KsNodeKind.Array)
        {
            foreach (var child in node.Children)
            {
                Visit(child, ref visited, depth + 1);
            }
        }
    }
}

using Ksyrt.Input;
using Ksyrt.Specs;
using Ksyrt.Tree;

namespace Ksyrt.Tests.Tree;

public class SmokeTests
{
    [Fact]
    public void ReadsAnInteger()
    {
        var spec = KsySpec.Load("meta:\n  id: t\n  endian: be\nseq:\n  - id: a\n    type: u2\n  - id: b\n    type: u1\n");
        using var tree = spec.Open(new MemoryInput(new byte[] { 1, 2, 3 }));
        Assert.Equal(258, tree.Root["a"].AsInteger());
        Assert.Equal(3, tree.Root["b"].AsInteger());
    }
}

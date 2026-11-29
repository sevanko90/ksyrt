using Ksyrt.Input;
using Ksyrt.Processing;
using Ksyrt.Tests.Support;
using Ksyrt.Tree;

namespace Ksyrt.Tests.Tree;

public class ReadOptionsTests
{
    private const string Spec = "meta: {id: s}\nseq:\n  - {id: a, type: u1}\n";

    [Fact]
    public void Defaults_AreSixtyFourMegabytesAThousandTimesAndNoSpills()
    {
        var options = new ReadOptions();

        Assert.Equal(64 << 20, options.DecodedMemoryCap);
        Assert.Equal(1000, options.MaxDecodedRatio);
        Assert.Same(NoSpillStore.Instance, options.SpillStore);
        Assert.Null(options.Processors);
        Assert.Null(options.KeptIndex);
    }

    [Fact]
    public void NoSpillStore_DeclinesEveryBuffer() => Assert.Null(NoSpillStore.Instance.Open(1 << 20));

    [Fact]
    public void OneOptionsObject_MayOpenAnyNumberOfTrees()
    {
        var spec = OpenedSpec.Load(Spec);
        var options = new ReadOptions();
        using var first = spec.Open(new MemoryInput(new byte[] { 7 }), options);
        using var second = spec.Open(new MemoryInput(new byte[] { 9 }), at: 0, options);

        Assert.Equal(7, first.Root["a"].AsInteger());
        Assert.Equal(9, second.Root["a"].AsInteger());
    }

    [Fact]
    public void ThePassedOptions_AreWhatATreeIsOpenedWith()
    {
        var spec = OpenedSpec.Load(Spec);
        var kept = new MemoryInput(new byte[] { 1 });
        using var first = spec.Open(kept);
        var snapshot = first.DetachIndex();

        using var second = spec.Open(kept, new ReadOptions { KeptIndex = snapshot });

        Assert.True(second.AdoptedIndex);
    }

    [Fact]
    public void AnOpenWithNoOptions_IsOneWithTheDefaults()
    {
        var spec = OpenedSpec.Load(Spec);
        using var tree = spec.Open(new MemoryInput(new byte[] { 3 }));

        Assert.False(tree.AdoptedIndex);
        Assert.Equal(3, tree.Root["a"].AsInteger());
    }
}

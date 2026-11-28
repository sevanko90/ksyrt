using Ksyrt.Specs;
using Ksyrt.Tests.Support;

namespace Ksyrt.Tests.Specs;

/// <summary>
/// Every spec of Kaitai's own test suite loads without a diagnostic and survives the writer. The
/// suite's specs are valid YAML and valid structure throughout: the ones meant to fail do so at
/// compile or run time (an unknown encoding, a validation failing), which later steps check.
/// </summary>
public class SpecCorpusTests
{
    [Fact]
    public void TheCorpusIsThere() => Assert.True(ConformanceFormats.All.Count > 300, $"Found {ConformanceFormats.All.Count} specs.");

    [Theory]
    [MemberData(nameof(ConformanceFormats.Names), MemberType = typeof(ConformanceFormats))]
    public void EverySpec_LoadsClean(string name)
    {
        var spec = KsySpec.Load(ConformanceFormats.Read(name));

        Assert.True(spec.Diagnostics.Count == 0, string.Join(Environment.NewLine, spec.Diagnostics));
        Assert.False(string.IsNullOrEmpty(spec.Root.Name));
    }

    [Theory]
    [MemberData(nameof(ConformanceFormats.Names), MemberType = typeof(ConformanceFormats))]
    public void EverySpec_RoundTripsThroughTheWriter(string name)
    {
        var loaded = KsySpec.Load(ConformanceFormats.Read(name));

        var yaml = loaded.ToYaml();
        var reloaded = KsySpec.Load(yaml);

        Assert.Empty(reloaded.Diagnostics);
        Assert.True(loaded.SameContent(reloaded), yaml);
        Assert.Equal(yaml, reloaded.ToYaml());
    }
}

using Ksyrt.Specs;
using Ksyrt.Tests.Support;

namespace Ksyrt.Tests.Specs;

/// <summary>
/// Every spec of Kaitai's own test suite (<c>formats/</c>) loads without a diagnostic and survives
/// the writer. They are valid YAML and valid structure throughout: the ones meant to fail when
/// read (an unknown encoding, a validation failing) do so in later steps.
/// </summary>
public class SpecCorpusTests
{
    [Fact]
    public void TheCorpusIsThere() => Assert.True(ConformanceSpecs.Formats.All.Count > 300, $"Found {ConformanceSpecs.Formats.All.Count} specs.");

    [Theory]
    [MemberData(nameof(ConformanceSpecs.FormatNames), MemberType = typeof(ConformanceSpecs))]
    public void EverySpec_LoadsClean(string name)
    {
        var spec = KsySpec.Load(ConformanceSpecs.Formats.Read(name));

        Assert.True(spec.Diagnostics.Count == 0, string.Join(Environment.NewLine, spec.Diagnostics));
        Assert.False(string.IsNullOrEmpty(spec.Root.Name));
    }

    [Theory]
    [MemberData(nameof(ConformanceSpecs.FormatNames), MemberType = typeof(ConformanceSpecs))]
    public void EverySpec_RoundTripsThroughTheWriter(string name)
    {
        var loaded = KsySpec.Load(ConformanceSpecs.Formats.Read(name));

        var yaml = loaded.ToYaml();
        var reloaded = KsySpec.Load(yaml);

        Assert.Empty(reloaded.Diagnostics);
        Assert.True(loaded.SameContent(reloaded), yaml);
        Assert.Equal(yaml, reloaded.ToYaml());
    }
}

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
        var spec = ConformanceSpecs.Formats.Load(name);

        Assert.True(spec.Diagnostics.Count == 0, string.Join(Environment.NewLine, spec.Diagnostics));
        Assert.False(string.IsNullOrEmpty(spec.Root.Name));
    }

    [Theory]
    [MemberData(nameof(ConformanceSpecs.FormatNames), MemberType = typeof(ConformanceSpecs))]
    public void EverySpec_RoundTripsThroughTheWriter(string name)
    {
        var loaded = ConformanceSpecs.Formats.Load(name);

        var yaml = loaded.ToYaml();
        var reloaded = KsySpec.Load(yaml);

        // Reloaded from text with no resolver, an import is not found: that is the resolver's, not the writer's.
        Assert.All(reloaded.Diagnostics, diagnostic => Assert.Equal(SpecProblem.ImportNotFound, diagnostic.Problem));
        Assert.True(loaded.SameContent(reloaded), yaml);
        Assert.Equal(yaml, reloaded.ToYaml());
    }
}

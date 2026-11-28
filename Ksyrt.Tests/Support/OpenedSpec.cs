using Ksyrt.Input;
using Ksyrt.Specs;
using Ksyrt.Tree;

namespace Ksyrt.Tests.Support;

/// <summary>Short ways to load a spec written in a test and open it over bytes.</summary>
public static class OpenedSpec
{
    /// <summary>The spec <paramref name="ksy"/>, which must load without a diagnostic.</summary>
    public static KsySpec Load(string ksy)
    {
        var spec = KsySpec.Load(ksy);
        Assert.True(spec.Diagnostics.Count == 0, string.Join(Environment.NewLine, spec.Diagnostics));
        return spec;
    }

    /// <summary>The spec <paramref name="ksy"/> opened over <paramref name="bytes"/>.</summary>
    public static KsTree Over(string ksy, params byte[] bytes) => Load(ksy).Open(new MemoryInput(bytes));

    /// <summary>The spec <paramref name="ksy"/> opened over <paramref name="input"/>.</summary>
    public static KsTree Over(string ksy, IBinaryInput input) => Load(ksy).Open(input);
}

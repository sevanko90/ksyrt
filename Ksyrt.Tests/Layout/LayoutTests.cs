using System.Reflection;
using Ksyrt.Input;

namespace Ksyrt.Tests.Layout;

/// <summary>
/// The layout rules in CLAUDE.md that a test can check, so a violation fails the build's tests
/// rather than waiting for review.
/// </summary>
public class LayoutTests
{
    private static readonly Assembly Runtime = typeof(IBinaryInput).Assembly;

    [Fact]
    public void NoTypeSitsInTheRootNamespace()
    {
        // Every file goes in a folder named for its concern. A root that accepts anything is how
        // a dumping ground starts.
        var loose = Runtime.GetTypes()
            .Where(type => type.Namespace == "Ksyrt" && !IsCompilerGenerated(type))
            .Select(type => type.FullName)
            .ToList();

        Assert.Empty(loose);
    }

    [Fact]
    public void NothingReferencesAHost()
    {
        // The runtime is consumed by hosts; it never knows about one.
        var hosts = Runtime.GetReferencedAssemblies()
            .Select(reference => reference.Name ?? string.Empty)
            .Where(name => name.StartsWith("Argonaut", StringComparison.Ordinal)
                        || name.StartsWith("Avalonia", StringComparison.Ordinal))
            .ToList();

        Assert.Empty(hosts);
    }

    private static bool IsCompilerGenerated(Type type)
        => type.Name.StartsWith('<') || type.IsDefined(typeof(System.Runtime.CompilerServices.CompilerGeneratedAttribute));
}

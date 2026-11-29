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

    [Fact]
    public void NothingOutsideStorageReferencesIt()
    {
        // Ksyrt.Storage is for hosts that want ready-made file handling; the core reads only through
        // IBinaryInput and spills only through ISpillStore, so nothing else may lean on it.
        var source = Path.Combine(Path.GetDirectoryName(SourcePath())!, "..", "..", "Ksyrt");
        var leaning = Directory.EnumerateFiles(source, "*.cs", SearchOption.AllDirectories)
            .Where(path => !path.Contains($"{Path.DirectorySeparatorChar}Storage{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
                        && !path.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
            .Where(path => File.ReadAllText(path).Contains("Ksyrt.Storage", StringComparison.Ordinal))
            .ToList();

        Assert.Empty(leaning);
    }

    private static string SourcePath([System.Runtime.CompilerServices.CallerFilePath] string here = "") => here;

    private static bool IsCompilerGenerated(Type type)
        => type.Name.StartsWith('<') || type.IsDefined(typeof(System.Runtime.CompilerServices.CompilerGeneratedAttribute));
}

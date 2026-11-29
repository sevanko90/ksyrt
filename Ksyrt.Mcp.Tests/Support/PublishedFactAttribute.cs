namespace Ksyrt.Mcp.Tests.Support;

/// <summary>
/// A test of the published binary: skipped, with its reason, unless <c>KSYRT_MCP_EXE</c> names one. CI sets it
/// to the binary it has just published, which is the only way the trimmed program is ever exercised.
/// </summary>
[AttributeUsage(AttributeTargets.Method)]
public sealed class PublishedFactAttribute : FactAttribute
{
    /// <summary>Skips the test when no published binary is named.</summary>
    public PublishedFactAttribute()
    {
        if (Executable is null)
        {
            this.Skip = "KSYRT_MCP_EXE does not name a published ksyrt-mcp binary.";
        }
    }

    /// <summary>The published binary, or null when the variable is unset or names no file.</summary>
    public static string? Executable
    {
        get
        {
            var path = Environment.GetEnvironmentVariable("KSYRT_MCP_EXE");
            return !string.IsNullOrWhiteSpace(path) && File.Exists(path) ? Path.GetFullPath(path) : null;
        }
    }
}

/// <summary>A theory of the published binary; skipped like <see cref="PublishedFactAttribute"/>.</summary>
[AttributeUsage(AttributeTargets.Method)]
public sealed class PublishedTheoryAttribute : TheoryAttribute
{
    /// <summary>Skips the theory when no published binary is named.</summary>
    public PublishedTheoryAttribute()
    {
        if (PublishedFactAttribute.Executable is null)
        {
            this.Skip = "KSYRT_MCP_EXE does not name a published ksyrt-mcp binary.";
        }
    }
}

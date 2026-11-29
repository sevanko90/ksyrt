namespace Ksyrt.Tests.Support;

/// <summary>A test of the gallery's agreement with the reference compiler; skipped, with its reason, while no reference is committed.</summary>
[AttributeUsage(AttributeTargets.Method)]
public sealed class ReferencesTheoryAttribute : TheoryAttribute
{
    /// <summary>Skips the theory when <c>Gallery/reference</c> holds no dump.</summary>
    public ReferencesTheoryAttribute()
    {
        if (!HasReferences)
        {
            this.Skip = "Gallery/reference holds no dump yet: the references are written in Docker by tools/gallery-reference/make-references.sh and have not been (see Gallery/README.md).";
        }
    }

    /// <summary>Whether any sample has a reference dump.</summary>
    public static bool HasReferences
    {
        get
        {
            var folder = Path.Combine(GalleryFormats.Root, "reference");
            return Directory.Exists(folder) && Directory.EnumerateFiles(folder, "*.json", SearchOption.AllDirectories).Any();
        }
    }
}

using Ksyrt.Mcp.Files;
using Ksyrt.Specs;
using Ksyrt.Storage;
using Ksyrt.Types;
using ModelContextProtocol;

namespace Ksyrt.Mcp.Sessions;

/// <summary>A spec as loaded, and everything wrong with it that loading and checking found.</summary>
/// <param name="Spec">The spec; it loads even when it has errors, and its broken attributes fail on their nodes.</param>
/// <param name="Problems">The load's diagnostics, then <c>Check</c>'s, so a spec a model wrote is told everything wrong with it at once.</param>
internal sealed record LoadedSpec(KsySpec Spec, IReadOnlyList<SpecDiagnostic> Problems);

/// <summary>Loads a spec from a file or from text, resolving imports against folders.</summary>
internal static class SpecLoader
{
    /// <summary>
    /// Loads the spec in <paramref name="specFile"/> or in <paramref name="specText"/> - exactly one -
    /// and checks it. Imports are looked for in the spec file's folder, then in <paramref name="importDirs"/>.
    /// </summary>
    /// <param name="roots">Where files may be read from.</param>
    /// <param name="specFile">A path to a <c>.ksy</c> file; null when the spec is given as text.</param>
    /// <param name="specText">The spec's YAML; null when it is a file.</param>
    /// <param name="importDirs">More folders to find imports in; null for none.</param>
    /// <exception cref="McpException">Both or neither of the spec's sources are given, or a path is outside the roots or cannot be read.</exception>
    public static LoadedSpec Load(FileRoots roots, string? specFile, string? specText, IReadOnlyList<string>? importDirs)
    {
        if ((specFile is null) == (specText is null))
        {
            throw new McpException("Give exactly one of 'spec_file' (a path to a .ksy file) and 'spec_text' (the spec itself).");
        }

        var folders = new List<string>();
        string yaml;
        if (specFile is not null)
        {
            var path = roots.Allow(specFile, "spec_file");
            try
            {
                yaml = File.ReadAllText(path);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                throw new McpException($"Cannot read the spec file '{specFile}': {e.Message}");
            }

            folders.Add(Path.GetDirectoryName(path) ?? string.Empty);
        }
        else
        {
            yaml = specText!;
        }

        foreach (var directory in importDirs ?? [])
        {
            folders.Add(roots.Allow(directory, "import_dirs"));
        }

        try
        {
            var spec = KsySpec.Load(yaml, new SpecOptions { ImportResolver = new DirectoryImportResolver([.. folders]) });
            return new LoadedSpec(spec, [.. spec.Diagnostics, .. spec.Check()]);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // The one thing loading does not turn into a diagnostic: an imported file that exists and cannot be read.
            throw new McpException($"Cannot read an imported spec: {e.Message}");
        }
    }
}

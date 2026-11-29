using System;
using System.Collections.Generic;
using Ksyrt.Specs;

namespace Ksyrt.Imports;

/// <summary>
/// Follows a spec's <c>meta/imports</c> through the host's resolver, transitively, loading each
/// <see cref="KsyImport.Identity"/> once - so a circular import loads both specs and stops - and
/// reports an import that cannot be found as a diagnostic at its entry.
/// </summary>
internal sealed class ImportLoader
{
    private readonly SpecOptions options;
    private readonly Dictionary<string, KsySpec> loaded = new(StringComparer.Ordinal);
    private KsySpec? root;

    private ImportLoader(SpecOptions options) => this.options = options;

    /// <summary>Resolves the imports of <paramref name="root"/>, the spec being loaded, and its opaque types.</summary>
    public static void Attach(KsySpec root, SpecOptions? options)
    {
        var loader = new ImportLoader(options ?? new SpecOptions());
        loader.root = root;
        loader.Follow(root, identity: null);
        root.AddImportedDiagnostics();
    }

    private void Follow(KsySpec spec, string? identity)
    {
        var direct = new List<KsySpec>();
        var found = new List<SpecDiagnostic>();
        foreach (var path in spec.Meta?.Imports ?? [])
        {
            if (this.options.ImportResolver is not { } resolver)
            {
                found.Add(new SpecDiagnostic(SpecProblem.ImportNotFound, path.Position, $"'{path.Text}' is imported, but no import resolver was given to find it with."));
                continue;
            }

            var resolved = Resolve(resolver, path.Text, identity, out var failure);
            if (resolved is null)
            {
                found.Add(new SpecDiagnostic(SpecProblem.ImportNotFound, path.Position, failure ?? $"The import '{path.Text}' was not found."));
                continue;
            }

            if (!this.loaded.TryGetValue(resolved.Identity, out var imported))
            {
                using var reader = new System.IO.StringReader(resolved.Text);
                imported = KsySpec.Read(reader);
                if (imported.SameContent(this.root))
                {
                    // A spec importing the one being loaded (a circular import) is importing that spec, not a copy of it.
                    imported = this.root!;
                    this.loaded[resolved.Identity] = imported;
                }
                else
                {
                    this.loaded[resolved.Identity] = imported;
                    this.Follow(imported, resolved.Identity);
                }
            }

            direct.Add(imported);
        }

        spec.Attach(identity, direct, found, this.options.OpaqueTypes);
    }

    /// <summary>Host code runs here, so what it throws is the import not being found.</summary>
    private static KsyImport? Resolve(IKsyImportResolver resolver, string path, string? importer, out string? failure)
    {
        failure = null;
        try
        {
            return resolver.Resolve(path, importer);
        }
        catch (Exception exception)
        {
            failure = $"The import '{path}' could not be resolved: {exception.Message}";
            return null;
        }
    }
}

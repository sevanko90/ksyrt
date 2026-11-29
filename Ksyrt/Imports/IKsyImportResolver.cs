namespace Ksyrt.Imports;

/// <summary>
/// How a spec's <c>meta/imports</c> are found. Supplied by the host in
/// <see cref="Specs.SpecOptions.ImportResolver"/> so Ksyrt never touches the file system: a host may
/// read a folder, a package, a database, or answer from memory.
/// </summary>
public interface IKsyImportResolver
{
    /// <summary>
    /// The spec <paramref name="path"/> names, as written in <c>meta/imports</c> (<c>other_format</c>,
    /// <c>../common/vlq_base128_le</c>, <c>/common/vlq_base128_le</c>), imported by the spec
    /// <paramref name="importer"/> identifies. Null when there is none, which is a diagnostic at that
    /// import. May be called more than once for one import; must give the same answer each time.
    /// </summary>
    /// <param name="path">The import as written, without <c>.ksy</c>.</param>
    /// <param name="importer">The <see cref="KsyImport.Identity"/> of the spec that imports it; null for the spec being loaded, which has none.</param>
    KsyImport? Resolve(string path, string? importer);
}

/// <summary>A spec an import resolved to.</summary>
/// <param name="Identity">Which file it is: the same file always has the same identity, whatever path reached it, so it is loaded once and a circular import stops. A full path or a URI does well.</param>
/// <param name="Text">The <c>.ksy</c> file's text, the same every time for one identity.</param>
public sealed record KsyImport(string Identity, string Text);

using System;
using System.Collections.Generic;
using System.IO;
using Ksyrt.Imports;

namespace Ksyrt.Storage;

/// <summary>
/// Resolves <c>meta/imports</c> against folders on disk, the way Kaitai's compiler does: a relative
/// path (<c>other</c>, <c>../common/other</c>) from the folder of the spec that imports it, an
/// absolute one (<c>/common/vlq_base128_le</c>) from each search folder in turn, with <c>.ksy</c>
/// appended. A spec being loaded from text has no folder of its own, so a relative import in it is
/// looked for in each search folder too. The identity of an import is the file's full path, so the
/// same file reached two ways is loaded once.
/// </summary>
public sealed class DirectoryImportResolver : IKsyImportResolver
{
    private readonly string[] searchFolders;

    /// <summary>A resolver searching <paramref name="searchFolders"/>, in order.</summary>
    /// <param name="searchFolders">Where absolute imports are found, and relative ones from a spec with no folder.</param>
    public DirectoryImportResolver(params string[] searchFolders)
    {
        ArgumentNullException.ThrowIfNull(searchFolders);
        this.searchFolders = searchFolders;
    }

    /// <inheritdoc/>
    public KsyImport? Resolve(string path, string? importer)
    {
        var relative = path.TrimStart('/') + ".ksy";
        var folders = new List<string>();
        if (!path.StartsWith('/') && importer is not null)
        {
            folders.Add(Path.GetDirectoryName(importer) ?? string.Empty);
        }
        else
        {
            folders.AddRange(this.searchFolders);
        }

        foreach (var folder in folders)
        {
            var candidate = Path.GetFullPath(Path.Combine(folder, relative));
            if (File.Exists(candidate))
            {
                return new KsyImport(candidate, File.ReadAllText(candidate));
            }
        }

        return null;
    }
}

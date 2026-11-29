using ModelContextProtocol;

namespace Ksyrt.Mcp.Files;

/// <summary>
/// Where the server may open files from: the <c>--root</c> folders. A path is judged after
/// <c>..</c> and symbolic links are resolved, so a link inside a root that leads out of it does not
/// lead out. With no root, any path the process can read is allowed.
/// </summary>
internal sealed class FileRoots
{
    private const int MostLinksFollowed = 40;

    private readonly string[] roots;

    /// <summary>Roots to allow; an empty list allows every path.</summary>
    /// <param name="roots">Folders, relative to the working directory or absolute.</param>
    public FileRoots(IEnumerable<string> roots)
    {
        this.roots = [.. roots.Select(root => RealPath(Path.GetFullPath(root)))];
    }

    /// <summary>Whether any root restricts where files may come from.</summary>
    public bool IsRestricted => this.roots.Length > 0;

    /// <summary>
    /// The real path of <paramref name="path"/> - absolute, with links followed - when it lies under a
    /// root; opening that rather than the path given means a link cannot change after the check. A path
    /// that does not exist is judged all the same, as written.
    /// </summary>
    /// <param name="path">What the client sent.</param>
    /// <param name="argument">The argument it came from, for the message.</param>
    /// <exception cref="McpException">The path is outside every root.</exception>
    public string Allow(string path, string argument)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            throw new McpException($"'{argument}' is empty: give a path to a file.");
        }

        var real = RealPath(Path.GetFullPath(path));
        if (this.roots.Length == 0 || this.roots.Any(root => IsUnder(real, root)))
        {
            return real;
        }

        throw new McpException($"'{argument}' ({path}) is outside the folders this server may read from: {string.Join(", ", this.roots)}.");
    }

    private static bool IsUnder(string path, string root)
    {
        var comparison = OperatingSystem.IsLinux() ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
        if (!path.StartsWith(root, comparison))
        {
            return false;
        }

        return path.Length == root.Length
            || root.EndsWith(Path.DirectorySeparatorChar)
            || path[root.Length] == Path.DirectorySeparatorChar;
    }

    /// <summary>The path with every link on the way followed, as far as it exists.</summary>
    private static string RealPath(string full)
    {
        var current = Path.GetPathRoot(full) ?? string.Empty;
        var rest = full[current.Length..].Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries);
        var followed = 0;
        for (var i = 0; i < rest.Length; i++)
        {
            current = Path.Combine(current, rest[i]);
            var link = new DirectoryInfo(current);
            if (link.LinkTarget is null)
            {
                continue;
            }

            if (++followed > MostLinksFollowed)
            {
                return full;
            }

            // The target may itself be reached through links, and may be followed by names still to come.
            var target = link.ResolveLinkTarget(returnFinalTarget: true)?.FullName ?? current;
            var resolved = RealPath(Path.GetFullPath(target));
            current = resolved;
        }

        return current;
    }
}

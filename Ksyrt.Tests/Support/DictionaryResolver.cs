using Ksyrt.Imports;

namespace Ksyrt.Tests.Support;

/// <summary>An import resolver over specs held in memory by the name they are imported as; counts how often it is asked.</summary>
public sealed class DictionaryResolver(IReadOnlyDictionary<string, string> specs) : IKsyImportResolver
{
    /// <summary>Every request, as "path from importer".</summary>
    public List<string> Requests { get; } = [];

    /// <inheritdoc/>
    public KsyImport? Resolve(string path, string? importer)
    {
        this.Requests.Add($"{path} from {importer ?? "(root)"}");
        var name = path.TrimStart('/');
        return specs.TryGetValue(name, out var text) ? new KsyImport("mem:" + name, text) : null;
    }
}

using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Threading;

namespace Ksyrt.Specs;

/// <summary>
/// A YAML mapping: keys in file order, each to a node. Keys are scalars and are unique - a loaded
/// file's duplicate key is a diagnostic and only its first occurrence is kept. Keys starting with
/// <c>-</c> (<c>-webide-representation</c>, <c>-orig-id</c>, a host's own) are ordinary entries
/// here, kept in place and listed by <see cref="ExtensionEntries"/>; the language reserves them for
/// tools and never rejects them.
/// </summary>
public sealed class SpecMap : SpecNode
{
    /// <summary>Above this many keys a lookup goes through a dictionary instead of a scan.</summary>
    private const int ScanLimit = 8;

    private readonly SpecMapEntry[] entries;

    /// <summary>Built on the first lookup of a large map, then shared; a race only builds it twice.</summary>
    private Dictionary<string, int>? indexByKey;

    /// <summary>Makes a map of <paramref name="entries"/>, in order.</summary>
    /// <param name="entries">The map's entries.</param>
    /// <param name="position">Where the map starts; leave it out for a map built in code.</param>
    /// <param name="isFlow">Whether to write it in flow style (<c>{a: 1}</c>) rather than as a block.</param>
    /// <exception cref="ArgumentException">Two entries have the same key: a bug in the code building
    /// the map, not a malformed spec (a loaded file's duplicates are diagnosed, never thrown).</exception>
    public SpecMap(IEnumerable<SpecMapEntry> entries, SpecPosition position = default, bool isFlow = false)
        : base(position)
    {
        ArgumentNullException.ThrowIfNull(entries);
        this.entries = [.. entries];
        this.IsFlow = isFlow;
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var entry in this.entries)
        {
            ArgumentNullException.ThrowIfNull(entry, nameof(entries));
            if (!seen.Add(entry.Key.Text))
            {
                throw new ArgumentException($"The key '{entry.Key.Text}' appears twice.", nameof(entries));
            }
        }
    }

    private SpecMap(SpecPosition position, bool isFlow, SpecMapEntry[] uniqueEntries)
        : base(position)
    {
        this.entries = uniqueEntries;
        this.IsFlow = isFlow;
    }

    /// <summary>A map with no entries and no position.</summary>
    public static SpecMap Empty { get; } = new(default, isFlow: false, []);

    /// <inheritdoc/>
    public override SpecNodeKind Kind => SpecNodeKind.Map;

    /// <summary>The entries, in file order.</summary>
    public IReadOnlyList<SpecMapEntry> Entries => this.entries;

    /// <summary>How many keys the map has.</summary>
    public int Count => this.entries.Length;

    /// <summary>
    /// Whether the map was written in flow style (<c>{a: 1}</c>), which the writer keeps. It does
    /// not change what the map means.
    /// </summary>
    public bool IsFlow { get; }

    /// <summary>The entry at <paramref name="index"/>, in file order.</summary>
    /// <param name="index">The entry's 0-based place in the map.</param>
    public SpecMapEntry this[int index] => this.entries[index];

    /// <summary>
    /// The entries whose key starts with <c>-</c>, in file order: what the language leaves to tools
    /// and hosts.
    /// </summary>
    public IEnumerable<SpecMapEntry> ExtensionEntries
    {
        get
        {
            foreach (var entry in this.entries)
            {
                if (entry.IsExtension)
                {
                    yield return entry;
                }
            }
        }
    }

    /// <summary>A map whose entries the caller (the YAML reader) has already made unique.</summary>
    internal static SpecMap FromUniqueEntries(SpecMapEntry[] uniqueEntries, SpecPosition position, bool isFlow)
        => new(position, isFlow, uniqueEntries);

    /// <summary>Whether <paramref name="key"/> is an extension key - one starting with <c>-</c>.</summary>
    /// <param name="key">A key's text.</param>
    public static bool IsExtensionKey(string key) => key.Length > 0 && key[0] == '-';

    /// <summary>The entry for <paramref name="key"/>, or null when the map has no such key.</summary>
    /// <param name="key">The key's text, compared exactly.</param>
    public SpecMapEntry? FindEntry(string key)
    {
        var index = this.IndexOf(key);
        return index < 0 ? null : this.entries[index];
    }

    /// <summary>The node <paramref name="key"/> maps to, or null when the map has no such key.</summary>
    /// <param name="key">The key's text, compared exactly.</param>
    public SpecNode? Find(string key) => this.FindEntry(key)?.Content;

    /// <summary>
    /// The scalar <paramref name="key"/> maps to; null when the key is absent or maps to a map or
    /// a list.
    /// </summary>
    /// <param name="key">The key's text, compared exactly.</param>
    public SpecScalar? FindScalar(string key) => this.Find(key) as SpecScalar;

    /// <summary>Looks <paramref name="key"/> up, saying whether the map has it.</summary>
    /// <param name="key">The key's text, compared exactly.</param>
    /// <param name="content">The node the key maps to, when it is present.</param>
    public bool TryFind(string key, [NotNullWhen(true)] out SpecNode? content)
    {
        content = this.Find(key);
        return content is not null;
    }

    /// <inheritdoc/>
    public override bool SameContent(SpecNode? other)
    {
        if (other is not SpecMap map || map.entries.Length != this.entries.Length)
        {
            return false;
        }

        for (var i = 0; i < this.entries.Length; i++)
        {
            var mine = this.entries[i];
            var theirs = map.entries[i];
            if (!string.Equals(mine.Key.Text, theirs.Key.Text, StringComparison.Ordinal)
                || !mine.Content.SameContent(theirs.Content))
            {
                return false;
            }
        }

        return true;
    }

    private int IndexOf(string key)
    {
        if (this.entries.Length <= ScanLimit)
        {
            for (var i = 0; i < this.entries.Length; i++)
            {
                if (string.Equals(this.entries[i].Key.Text, key, StringComparison.Ordinal))
                {
                    return i;
                }
            }

            return -1;
        }

        var index = Volatile.Read(ref this.indexByKey);
        if (index is null)
        {
            index = new Dictionary<string, int>(this.entries.Length, StringComparer.Ordinal);
            for (var i = 0; i < this.entries.Length; i++)
            {
                index.TryAdd(this.entries[i].Key.Text, i);
            }

            Volatile.Write(ref this.indexByKey, index);
        }

        return index.TryGetValue(key, out var found) ? found : -1;
    }
}

/// <summary>One key of a <see cref="SpecMap"/> and the node it maps to.</summary>
public sealed class SpecMapEntry
{
    /// <summary>Makes an entry mapping <paramref name="key"/> to <paramref name="content"/>.</summary>
    /// <param name="key">The key, with its position and style.</param>
    /// <param name="content">The node the key maps to.</param>
    public SpecMapEntry(SpecScalar key, SpecNode content)
    {
        ArgumentNullException.ThrowIfNull(key);
        ArgumentNullException.ThrowIfNull(content);
        this.Key = key;
        this.Content = content;
    }

    /// <summary>Makes an entry with a plain key and no position, for a map built in code.</summary>
    /// <param name="key">The key's text.</param>
    /// <param name="content">The node the key maps to.</param>
    public SpecMapEntry(string key, SpecNode content)
        : this(SpecScalar.Plain(key), content)
    {
    }

    /// <summary>The key, which carries its own position - where diagnostics about the entry point.</summary>
    public SpecScalar Key { get; }

    /// <summary>The node the key maps to.</summary>
    public SpecNode Content { get; }

    /// <summary>Whether the key starts with <c>-</c>: a key the language leaves to tools and hosts.</summary>
    public bool IsExtension => SpecMap.IsExtensionKey(this.Key.Text);
}

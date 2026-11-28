using System.Collections.Generic;

namespace Ksyrt.Specs;

/// <summary>
/// A type's <c>meta</c>, read in full at load because every later step needs some of it. Each
/// key is checked for its form (a boolean is a boolean, <c>endian</c> is <c>le</c>, <c>be</c> or a
/// switch); a malformed one is a diagnostic and reads as absent here. How <c>meta</c> is inherited
/// by nested types is the types feature's; these are only what this map says.
/// </summary>
public sealed class SpecMeta
{
    internal SpecMeta(SpecMap map) => this.Map = map;

    /// <summary>The <c>meta</c> map, as written, <c>-</c> keys included.</summary>
    public SpecMap Map { get; }

    /// <summary>Where the <c>meta</c> map starts.</summary>
    public SpecPosition Position => this.Map.Position;

    /// <summary><c>id</c>: the format's identifier, which names the top-level type.</summary>
    public string? Id { get; internal set; }

    /// <summary><c>title</c>: the format's name for people.</summary>
    public string? Title { get; internal set; }

    /// <summary><c>application</c>: the applications associated with the format (one is a list of one).</summary>
    public IReadOnlyList<string> Applications { get; internal set; } = [];

    /// <summary><c>file-extension</c>: extensions without the dot, most popular first.</summary>
    public IReadOnlyList<string> FileExtensions { get; internal set; } = [];

    /// <summary><c>xref</c>: identifiers of the format elsewhere (<c>mime</c>, <c>wikidata</c>, <c>rfc</c>...), as written.</summary>
    public SpecMap? Xref { get; internal set; }

    /// <summary><c>tags</c>: the gallery's categories for the format.</summary>
    public IReadOnlyList<string> Tags { get; internal set; } = [];

    /// <summary><c>license</c>: the spec's own licence, as an SPDX expression.</summary>
    public string? License { get; internal set; }

    /// <summary><c>ks-version</c>: the minimum Kaitai version, as text (<c>0.9</c>, <c>"0.10"</c>).</summary>
    public string? KsVersion { get; internal set; }

    /// <summary><c>ks-debug</c>, or false when absent.</summary>
    public bool KsDebug { get; internal set; }

    /// <summary><c>ks-opaque-types</c>: whether types the spec does not define are supplied by the host; false when absent.</summary>
    public bool KsOpaqueTypes { get; internal set; }

    /// <summary><c>imports</c>: the paths imported (one is a list of one), each with its position, unresolved.</summary>
    public IReadOnlyList<SpecScalar> Imports { get; internal set; } = [];

    /// <summary><c>encoding</c>: the default for strings, as written (checking the name is the strings feature's).</summary>
    public string? Encoding { get; internal set; }

    /// <summary><c>endian</c>: fixed or switched; null when absent.</summary>
    public SpecEndian? Endian { get; internal set; }

    /// <summary><c>bit-endian</c>; null when absent (Kaitai's default is big-endian).</summary>
    public SpecByteOrder? BitEndian { get; internal set; }
}

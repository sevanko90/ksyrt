namespace Ksyrt.Specs;

/// <summary>
/// One problem found loading a spec, with where it is. Loading never throws for a malformed spec:
/// it collects these and loads everything the problem does not touch, so a host can show every
/// problem at once, each at its line, next to whatever did load.
/// </summary>
/// <param name="Problem">What kind of problem it is, for a host or a test to match on.</param>
/// <param name="Position">Where it is: the key, node or character at fault; unknown for a spec built in code.</param>
/// <param name="Message">A sentence describing it, naming the key or name involved.</param>
/// <param name="Source">The identity of the imported spec the problem is in (<see cref="Imports.KsyImport.Identity"/>); null for the spec that was loaded.</param>
public sealed record SpecDiagnostic(SpecProblem Problem, SpecPosition Position, string Message, string? Source = null)
{
    /// <summary>The diagnostic as <c>line:column: message</c>, led by the imported spec's identity when it is in one.</summary>
    public override string ToString() => this.Source is null ? $"{this.Position}: {this.Message}" : $"{this.Source}: {this.Position}: {this.Message}";
}

/// <summary>The kinds of problem a spec can have at load.</summary>
public enum SpecProblem
{
    /// <summary>The text is not valid YAML. Everything read before the error is kept.</summary>
    YamlSyntax,

    /// <summary>YAML the spec format has no use for: a second document, an alias to an unknown anchor, a key that is not a scalar.</summary>
    UnsupportedYaml,

    /// <summary>A key the language does not define at this place (one starting with <c>-</c> never is).</summary>
    UnknownKey,

    /// <summary>A key that must be present is missing, such as <c>meta/id</c> at the top level.</summary>
    MissingKey,

    /// <summary>A key appears twice in one map; the first is kept.</summary>
    DuplicateKey,

    /// <summary>Two attributes, parameters or instances of one type share a name, or two enum values share a number.</summary>
    DuplicateName,

    /// <summary>A node of the wrong kind: a map where a list belongs, a list where a scalar belongs.</summary>
    WrongNodeKind,

    /// <summary>A name that is not a Kaitai identifier (lower-case letters, digits and <c>_</c>, starting with a letter).</summary>
    InvalidName,

    /// <summary>A scalar of the right kind whose text is not allowed, such as <c>endian: middle</c>.</summary>
    MalformedValue,

    /// <summary>The spec is in Kaitai Struct 2.0's language (<c>ks-version</c> 2 or above, or an enum with <c>type</c> and <c>values</c>), which is not supported yet. Reported once, in place of the unknown-key errors it would otherwise give.</summary>
    UnsupportedLanguage,

    /// <summary>A <c>meta/imports</c> entry no spec could be found for: there is no resolver, or it has none by that name.</summary>
    ImportNotFound,
}

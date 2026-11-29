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
/// <param name="Severity">Whether the spec is wrong or only questionable. Loading only ever finds errors; <see cref="Types.KsSpecChecks.Check"/> also finds warnings.</param>
public sealed record SpecDiagnostic(SpecProblem Problem, SpecPosition Position, string Message, string? Source = null, SpecSeverity Severity = SpecSeverity.Error)
{
    /// <summary>The diagnostic as <c>line:column: message</c>, led by the imported spec's identity when it is in one.</summary>
    public override string ToString() => this.Source is null ? $"{this.Position}: {this.Message}" : $"{this.Source}: {this.Position}: {this.Message}";
}

/// <summary>How serious a <see cref="SpecDiagnostic"/> is.</summary>
public enum SpecSeverity
{
    /// <summary>The spec is wrong: something in it cannot be read as written.</summary>
    Error,

    /// <summary>The spec can be read, but says something Kaitai's compiler warns about: a name that is not canonical, an encoding it does not know.</summary>
    Warning,
}

/// <summary>The kinds of problem a spec can have, found at load or by <see cref="Types.KsSpecChecks.Check"/>.</summary>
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

    /// <summary>An expression that does not parse: a missing operand, an unclosed bracket or string, a stray character, a malformed number. Found by <see cref="Types.KsSpecChecks.Check"/>.</summary>
    ExpressionSyntax,

    /// <summary>A name that means nothing where it is written: an attribute, member or method that is not there. Found by <see cref="Types.KsSpecChecks.Check"/>.</summary>
    UnknownName,

    /// <summary>A type no type of that name is in scope for: in <c>type</c>, a cast, <c>sizeof</c> or a parameter. Found by <see cref="Types.KsSpecChecks.Check"/>.</summary>
    UnknownType,

    /// <summary>An enum, or an enum member, that is not there. Found by <see cref="Types.KsSpecChecks.Check"/>.</summary>
    UnknownEnum,

    /// <summary>A value of a type the place cannot take: an integer where a boolean is wanted, two operands that cannot be compared, an argument for a parameter of another type, an enum on something that is not a whole number. Found by <see cref="Types.KsSpecChecks.Check"/>.</summary>
    TypeMismatch,

    /// <summary>A call with the wrong number or kind of arguments: a method, <c>to_s</c>, a type's parameters. Found by <see cref="Types.KsSpecChecks.Check"/>.</summary>
    WrongArguments,

    /// <summary>A number outside what its key allows, such as a <c>terminator</c> that is not a byte. Found by <see cref="Types.KsSpecChecks.Check"/>.</summary>
    OutOfRange,

    /// <summary>A <c>sizeof</c> or <c>_sizeof</c> of something whose size depends on what is read. Found by <see cref="Types.KsSpecChecks.Check"/>.</summary>
    NoStaticSize,

    /// <summary>An encoding name the runtime cannot decode (a warning in Kaitai's compiler; reading a string with it fails its node), or one given as an expression. Found by <see cref="Types.KsSpecChecks.Check"/>.</summary>
    UnknownEncoding,

    /// <summary>An encoding name that is known but not spelt the canonical way (<c>utF-8</c> for <c>UTF-8</c>); a warning. Found by <see cref="Types.KsSpecChecks.Check"/>.</summary>
    NonCanonicalEncoding,

    /// <summary>An attribute named against Kaitai's style guide, such as <c>size_of_foo</c> where it is only ever the size of <c>foo</c>; a warning. Found by <see cref="Types.KsSpecChecks.Check"/>.</summary>
    StyleName,

    /// <summary>A feature Ksyrt does not support yet, used by the attribute the diagnostic is at. Found by <see cref="Types.KsSpecChecks.Check"/>.</summary>
    UnsupportedFeature,
}

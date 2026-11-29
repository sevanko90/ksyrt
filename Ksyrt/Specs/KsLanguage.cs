namespace Ksyrt.Specs;

/// <summary>
/// The language a spec is written in. Kaitai Struct 2.0 breaks the language in a few places
/// (enums declare an integer type and list their entries under <c>values</c>, integer typing in
/// expressions, bit fields' storage types); everything else it changes also goes into the next 1.x
/// release, so there are two languages and 0.x and 1.x are one of them.
/// </summary>
public enum KsLanguage
{
    /// <summary>Kaitai Struct 0.x and 1.x, which agree: the language the format gallery and every spec written so far uses.</summary>
    V1,

    /// <summary>Kaitai Struct 2.0. Not supported yet: a spec in it loads with a <see cref="SpecProblem.UnsupportedLanguage"/> diagnostic.</summary>
    V2,
}

/// <summary>Where <see cref="KsySpec.Language"/> came from.</summary>
public enum KsLanguageSource
{
    /// <summary>The spec says so: <c>meta/ks-version</c> is present.</summary>
    Declared,

    /// <summary>The spec's own syntax says so: an enum in the old form (a map of numbers to names) can only be 1.x, one in 2.0's form (a map with <c>type</c> and <c>values</c>) only 2.0.</summary>
    Inferred,

    /// <summary>Nothing in the spec says, so the language is the one assumed: <see cref="KsLanguage.V1"/>, because every spec written so far is.</summary>
    Assumed,
}

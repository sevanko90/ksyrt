using Ksyrt.Budgets;
using Ksyrt.Expressions;

namespace Ksyrt.Attributes;

/// <summary>Which <c>valid</c> key a check came from, which says what its failure is called.</summary>
internal enum ValidKind : byte
{
    /// <summary><c>eq</c>, or the short form.</summary>
    Equal,

    /// <summary><c>min</c>.</summary>
    AtLeast,

    /// <summary><c>max</c>.</summary>
    AtMost,

    /// <summary><c>any-of</c>.</summary>
    AnyOf,

    /// <summary><c>expr</c>.</summary>
    Expression,

    /// <summary><c>in-enum</c>.</summary>
    InEnum,
}

/// <summary>One <c>valid</c> check, compiled as a boolean expression over <c>_</c>, the element.</summary>
/// <param name="Kind">The key it came from.</param>
/// <param name="Holds">The boolean expression; null for <see cref="ValidKind.InEnum"/>.</param>
internal sealed record ValidCheck(ValidKind Kind, KsExpression? Holds);

/// <summary>An attribute's <c>valid</c> keys, and its <c>contents</c> compared as one more.</summary>
internal sealed class ValidationPlan
{
    /// <summary>The checks, in the order the keys are checked.</summary>
    public required ValidCheck[] Checks { get; init; }

    /// <summary>The enum <c>in-enum</c> tests membership of; null when it is not asked for.</summary>
    public EnumDefinition? InEnum { get; init; }

    /// <summary>
    /// The error for a failed check, named as Kaitai's runtimes name it, with the type of the
    /// value (<c>ValidationNotEqualError&lt;u1&gt;</c> becomes code <c>ValidationNotEqualError</c>
    /// and a message saying <c>u1</c>).
    /// </summary>
    public static KsError Failure(ValidKind kind, string typeText, string detail)
    {
        var code = kind switch
        {
            ValidKind.Equal => "ValidationNotEqualError",
            ValidKind.AtLeast => "ValidationLessThanError",
            ValidKind.AtMost => "ValidationGreaterThanError",
            ValidKind.AnyOf => "ValidationNotAnyOfError",
            ValidKind.InEnum => "ValidationNotInEnumError",
            _ => "ValidationExprError",
        };
        return new KsError(KsErrorKind.Validation, code, $"{code}<{typeText}>: {detail}");
    }
}

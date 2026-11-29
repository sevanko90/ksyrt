namespace Ksyrt.Budgets;

/// <summary>What kind of thing went wrong reading a node, for a host or a test to match on.</summary>
public enum KsErrorKind
{
    /// <summary>The bytes the node needs are past the end of its stream: Kaitai's <c>EndOfStreamError</c>. Final.</summary>
    EndOfStream,

    /// <summary>A <c>valid</c> check or a <c>contents</c> comparison failed: Kaitai's <c>Validation*Error</c>.</summary>
    Validation,

    /// <summary>A number is read in a type whose <c>meta/endian</c> switch matched no case: Kaitai's <c>UndecidedEndiannessError</c>.</summary>
    UndecidedEndianness,

    /// <summary>An expression of the node failed to evaluate: a division by zero, an index out of range, a failed conversion, a size that is negative.</summary>
    Expression,

    /// <summary>The node uses a feature Ksyrt does not support yet; <see cref="KsError.Message"/> names it.</summary>
    Unsupported,

    /// <summary>The spec itself is wrong where the node is: an unknown type, a type error in an expression, a missing encoding.</summary>
    Spec,

    /// <summary>The node cannot be placed because an attribute before it failed; the failure is on that node.</summary>
    Blocked,

    /// <summary>A limit stopped the read: a type that contains itself without end, nesting too deep for the stack.</summary>
    Limit,

    /// <summary>A processor could not decode the node's bytes: a corrupt zlib stream, a decoded size over the cap or the ratio guard, a host's processor that threw or is not registered.</summary>
    Decoding,

    /// <summary>The tree was disposed.</summary>
    Disposed,
}

/// <summary>
/// Why a node has no value: a kind to match on, Kaitai's name for the error where it has one
/// (<see cref="Code"/>), and a sentence. Errors are final - a value that failed to read fails
/// again - and never thrown out of the tree API; a read that only needs bytes still to arrive is
/// not an error at all but an incomplete result.
/// </summary>
public sealed class KsError
{
    /// <summary>An error of <paramref name="kind"/>.</summary>
    /// <param name="kind">What kind of error.</param>
    /// <param name="code">Kaitai's name for it (<c>EndOfStreamError</c>, <c>ValidationNotEqualError</c>), or a name of Ksyrt's own.</param>
    /// <param name="message">A sentence saying what went wrong.</param>
    public KsError(KsErrorKind kind, string code, string message)
        : this(kind, code, message, null)
    {
    }

    private KsError(KsErrorKind kind, string code, string message, KsError? cause)
    {
        this.Kind = kind;
        this.Code = code;
        this.Message = message;
        this.Cause = cause;
    }

    /// <summary>What kind of error it is.</summary>
    public KsErrorKind Kind { get; }

    /// <summary>
    /// Kaitai's name for the error where the language has one - <c>EndOfStreamError</c>,
    /// <c>UndecidedEndiannessError</c>, <c>ValidationNotEqualError</c> and its siblings - so a
    /// result can be compared with the reference runtimes'. Without the type argument the
    /// runtimes append (<c>ValidationNotEqualError&lt;u1&gt;</c>).
    /// </summary>
    public string Code { get; }

    /// <summary>A sentence saying what went wrong.</summary>
    public string Message { get; }

    /// <summary>For a <see cref="KsErrorKind.Blocked"/> node, the failure on the earlier node that blocks it; null otherwise.</summary>
    public KsError? Cause { get; }

    internal static KsError EndOfStream(string message) => new(KsErrorKind.EndOfStream, "EndOfStreamError", message);

    internal static KsError Expression(string message) => new(KsErrorKind.Expression, "ExpressionError", message);

    internal static KsError Spec(string message) => new(KsErrorKind.Spec, "SpecError", message);

    internal static KsError Unsupported(string feature) => new(KsErrorKind.Unsupported, "UnsupportedFeature", $"{feature} is not supported yet.");

    internal static KsError Blocked(string attribute, KsError cause)
    {
        var root = cause.Cause ?? cause;
        return new(KsErrorKind.Blocked, "PrecedingAttributeFailed", $"'{attribute}' cannot be placed: an attribute before it failed ({root.Message}).", root);
    }

    /// <summary>The code and message.</summary>
    public override string ToString() => $"{this.Code}: {this.Message}";
}

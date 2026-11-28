using System;

namespace Ksyrt.Expressions;

/// <summary>
/// What evaluating something gave: a value, or why there is none yet or at all. Evaluation never
/// throws for anything an expression or its input can do; division by zero, an index out of
/// range or a string <c>to_i</c> cannot read is <see cref="ExpressionStatus.Failed"/> with an
/// <see cref="ExpressionFailure"/>, and a value whose bytes have not arrived is
/// <see cref="ExpressionStatus.Incomplete"/>. Only a failure allocates (its message).
/// </summary>
public readonly struct KsEvaluation
{
    private KsEvaluation(ExpressionStatus status, KsValue result, ExpressionFailure? failure)
    {
        this.Status = status;
        this.Result = result;
        this.Failure = failure;
    }

    /// <summary>Whether there is a value, and if not, why.</summary>
    public ExpressionStatus Status { get; }

    /// <summary>The value, when <see cref="Status"/> is <see cref="ExpressionStatus.Done"/>; otherwise <c>default</c>.</summary>
    public KsValue Result { get; }

    /// <summary>What went wrong, when <see cref="Status"/> is <see cref="ExpressionStatus.Failed"/>; otherwise null.</summary>
    public ExpressionFailure? Failure { get; }

    /// <summary>Whether there is a value.</summary>
    public bool IsDone => this.Status == ExpressionStatus.Done;

    /// <summary>The evaluation gave <paramref name="result"/>.</summary>
    /// <param name="result">The value.</param>
    public static KsEvaluation Done(KsValue result) => new(ExpressionStatus.Done, result, null);

    /// <summary>The evaluation failed, for the reason <paramref name="failure"/> gives.</summary>
    /// <param name="failure">What went wrong.</param>
    public static KsEvaluation Failed(ExpressionFailure failure)
    {
        ArgumentNullException.ThrowIfNull(failure);
        return new(ExpressionStatus.Failed, default, failure);
    }

    /// <summary>The evaluation failed with <paramref name="message"/>, at no particular place in the expression.</summary>
    /// <param name="message">A sentence saying what went wrong.</param>
    public static KsEvaluation Failed(string message) => Failed(new ExpressionFailure(message, 0, 0));

    /// <summary>The value needs bytes that have not arrived yet; evaluating again after the input grows may give it.</summary>
    public static KsEvaluation Incomplete => new(ExpressionStatus.Incomplete, default, null);

    /// <summary>The value needs more work than the caller allowed; evaluating again with more budget, or after a settle, may give it.</summary>
    public static KsEvaluation Pending => new(ExpressionStatus.Pending, default, null);

    /// <summary>The status and value, for debugging.</summary>
    public override string ToString() => this.Status switch
    {
        ExpressionStatus.Done => this.Result.ToString(),
        ExpressionStatus.Failed => $"failed: {this.Failure}",
        _ => this.Status.ToString(),
    };
}

/// <summary>Whether an evaluation gave a value.</summary>
public enum ExpressionStatus : byte
{
    /// <summary>It did.</summary>
    Done,

    /// <summary>It never will: the expression cannot be evaluated over these bytes.</summary>
    Failed,

    /// <summary>Not yet: it needs bytes of an input still arriving.</summary>
    Incomplete,

    /// <summary>Not within the budget: the runtime stopped before working it out.</summary>
    Pending,
}

/// <summary>
/// Why an evaluation failed: a message, and where in the expression's text the failing part is
/// (<see cref="Offset"/> and <see cref="Length"/> in UTF-16 characters), so a host can point at it
/// through <see cref="ExpressionDiagnostic.PositionIn"/>'s mapping.
/// </summary>
/// <param name="Message">A sentence saying what went wrong.</param>
/// <param name="Offset">Where the failing part starts in the expression's text.</param>
/// <param name="Length">How long it is; 0 when the failure is not in the text (a runtime's own).</param>
public sealed record ExpressionFailure(string Message, int Offset, int Length)
{
    /// <summary>The message, with its offset.</summary>
    public override string ToString() => $"{this.Message} (at {this.Offset})";
}

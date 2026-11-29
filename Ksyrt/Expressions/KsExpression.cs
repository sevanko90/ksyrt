using System;
using System.Collections.Generic;

namespace Ksyrt.Expressions;

/// <summary>
/// An expression parsed and checked once, ready to evaluate any number of times. Compiling
/// resolves every name to a slot and every operator and method to its operands' types, so
/// <see cref="Evaluate"/> re-parses nothing, looks nothing up by name and, for an integer or
/// boolean result, allocates nothing - a <c>repeat-until</c> condition run a million times costs a
/// million walks of a small tree. Immutable, so one compiled expression serves every thread.
/// </summary>
public sealed class KsExpression
{
    private readonly BoundNode root;

    private KsExpression(ParsedExpression parsed, BoundNode root)
    {
        this.Parsed = parsed;
        this.root = root;
    }

    /// <summary>The expression's text.</summary>
    public string Text => this.Parsed.Text;

    /// <summary>The parsed expression, with its syntax tree.</summary>
    public ParsedExpression Parsed { get; }

    /// <summary>The syntax tree.</summary>
    public ExpressionSyntax Syntax => this.Parsed.Syntax!;

    /// <summary>
    /// The type every evaluation's value has: what an <c>if</c> checks is a boolean, a <c>size</c>
    /// an integer, and what a value instance's node shows.
    /// </summary>
    public KsType ResultType => this.root.Type;

    /// <summary>
    /// Whether the expression is a constant - a literal, an enum literal, <c>sizeof&lt;T&gt;</c>, a
    /// negated number - and so evaluates without asking a runtime anything.
    /// </summary>
    public bool IsConstant => this.root is ConstantNode;

    /// <summary>Parses <paramref name="text"/> and checks it in <paramref name="scope"/>.</summary>
    /// <param name="text">The expression.</param>
    /// <param name="scope">What names mean where it is written.</param>
    public static KsExpressionCompilation Compile(string text, IExpressionScope scope)
        => Compile(ExpressionParser.Parse(text), scope);

    /// <summary>Checks an already parsed expression in <paramref name="scope"/>; a parse that failed gives its own diagnostics back.</summary>
    /// <param name="parsed">The parsed expression.</param>
    /// <param name="scope">What names mean where it is written.</param>
    public static KsExpressionCompilation Compile(ParsedExpression parsed, IExpressionScope scope)
    {
        ArgumentNullException.ThrowIfNull(parsed);
        ArgumentNullException.ThrowIfNull(scope);
        if (parsed.Syntax is null)
        {
            return new KsExpressionCompilation(null, parsed.Diagnostics);
        }

        var diagnostics = new List<ExpressionDiagnostic>();
        var root = new ExpressionChecker(scope, diagnostics).Check(parsed.Syntax);
        return root is null || diagnostics.Count > 0
            ? new KsExpressionCompilation(null, diagnostics)
            : new KsExpressionCompilation(new KsExpression(parsed, root), diagnostics);
    }

    /// <summary>
    /// Evaluates the expression, reading names through <paramref name="runtime"/>. Never throws for
    /// anything the expression or its input can do: division by zero, an index out of range or a
    /// failed <c>to_i</c> is <see cref="ExpressionStatus.Failed"/>, and what the runtime answers
    /// incomplete or pending comes back as it was answered. Only the operands needed are
    /// evaluated: <c>and</c>, <c>or</c> and <c>? :</c> stop as soon as the result is decided.
    /// </summary>
    /// <param name="runtime">What names evaluate to; a constant expression never asks it anything.</param>
    public KsEvaluation Evaluate(IExpressionRuntime runtime)
    {
        ArgumentNullException.ThrowIfNull(runtime);
        return this.root.Evaluate(runtime);
    }

    /// <summary>
    /// The slot of every bare name the expression reads, in the scope it was compiled in: what a
    /// resolver uses to find which attributes depend on which. Names read through another object
    /// (<c>obj.member</c>) count for <c>obj</c> only.
    /// </summary>
    public IReadOnlyList<int> NamesRead()
    {
        var found = new List<int>();
        this.root.CollectNames(found);
        return found;
    }

    /// <summary>Every node of the checked expression, for the analyses that look at its shape.</summary>
    internal IEnumerable<BoundNode> Nodes() => this.root.Descendants();

    /// <summary>The expression's text and type, for debugging.</summary>
    public override string ToString() => $"{this.Text} : {this.ResultType}";
}

/// <summary>What compiling an expression gave: the compiled expression, or the diagnostics saying why there is none.</summary>
public sealed class KsExpressionCompilation
{
    internal KsExpressionCompilation(KsExpression? expression, IReadOnlyList<ExpressionDiagnostic> diagnostics)
    {
        this.Expression = expression;
        this.Diagnostics = diagnostics;
    }

    /// <summary>The compiled expression; null when it did not parse or check.</summary>
    public KsExpression? Expression { get; }

    /// <summary>Every problem found, parse or type; empty when it compiled.</summary>
    public IReadOnlyList<ExpressionDiagnostic> Diagnostics { get; }

    /// <summary>Whether it compiled.</summary>
    public bool Succeeded => this.Expression is not null;
}

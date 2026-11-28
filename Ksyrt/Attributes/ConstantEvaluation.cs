using Ksyrt.Expressions;

namespace Ksyrt.Attributes;

/// <summary>Evaluating an expression that names nothing: a literal size or count, known from the spec alone.</summary>
internal static class ConstantEvaluation
{
    private static readonly NoNames NoRuntime = new();

    /// <summary>The integer a constant expression evaluates to; false when it is not constant, not an integer, or does not fit a <see cref="long"/>.</summary>
    public static bool TryGetInteger(KsExpression expression, out long number)
    {
        number = 0;
        if (!expression.IsConstant)
        {
            return false;
        }

        var evaluation = expression.Evaluate(NoRuntime);
        return evaluation.IsDone && evaluation.Result.Kind == KsValueKind.Integer && evaluation.Result.TryGetInt64(out number);
    }

    private sealed class NoNames : IExpressionRuntime
    {
        public KsEvaluation ReadName(int slot) => KsEvaluation.Failed("A constant expression names nothing.");
    }
}

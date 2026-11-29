using Ksyrt.Budgets;
using Ksyrt.Expressions;
using Ksyrt.Input;
using Ksyrt.Specs;
using Ksyrt.Tests.Support;
using Ksyrt.Tree;
using Ksyrt.Types;

namespace Ksyrt.Tests.Conformance;

/// <summary>How a case came out, and if it did not pass, why in one word and in detail.</summary>
/// <param name="Id">The case.</param>
/// <param name="Passed">Whether every assertion held (or the expected error was met).</param>
/// <param name="Category">For a case that did not pass, what kind of reason: <c>unsupported</c>, <c>imports</c>, <c>mismatch</c>, <c>error</c>, <c>no error</c>, <c>crash</c>.</param>
/// <param name="Detail">The reason, in a sentence.</param>
public sealed record CaseResult(string Id, bool Passed, string Category, string Detail);

/// <summary>
/// Runs a case of Kaitai's test suite against Ksyrt: opens the case's spec over its input and
/// evaluates each <c>actual</c> in the top-level type, comparing it with its <c>expected</c> -
/// both in Ksyrt's own expression language, so a case passes only if the object graph, the
/// expression checker and the evaluator all agree with Kaitai's. A case that expects an error
/// walks every node of the tree (as the compiled parsers' constructors do) looking for it.
/// </summary>
public static class ConformanceRunner
{
    /// <summary>The most nodes a walk looking for an error visits, so an unbounded format cannot hang a case.</summary>
    private const int WalkLimit = 200_000;

    /// <summary>Runs the case <paramref name="id"/>; never throws.</summary>
    public static CaseResult Run(string id)
    {
        try
        {
            var kst = KstCase.Read(id);
            var spec = ConformanceSpecs.Formats.Load(id + ".ksy");
            if (spec.Diagnostics.Count > 0)
            {
                return new CaseResult(id, false, "error", "The spec has diagnostics: " + spec.Diagnostics[0]);
            }

            var input = new MemoryInput(KstCase.ReadInput(kst.Data));
            using var tree = spec.Open(input, new ReadOptions { Processors = SuiteProcessors.Registry });
            var result = kst.Exception is { } expected ? ExpectError(tree, id, expected) : CheckAsserts(tree, id, kst);
            return result.Passed ? result : Classify(tree, kst, result);
        }
        catch (Exception exception)
        {
            return new CaseResult(id, false, "crash", $"{exception.GetType().Name}: {exception.Message}");
        }
    }

    private static CaseResult Classify(KsTree tree, KstCase kst, CaseResult result)
    {
        if (kst.Imports.Count > 0 || tree.Compiled.HasImports)
        {
            return result with { Category = "imports" };
        }

        if (tree.Compiled.Source.Meta?.KsOpaqueTypes == true)
        {
            return result with { Category = "unsupported", Detail = "opaque types are not supported yet. " + result.Detail };
        }

        foreach (var problem in tree.Compiled.Source.Check())
        {
            if (problem.Problem == SpecProblem.UnsupportedFeature)
            {
                return result with { Category = "unsupported", Detail = problem.Message + " " + result.Detail };
            }
        }

        return result;
    }

    private static CaseResult CheckAsserts(KsTree tree, string id, KstCase kst)
    {
        var scope = new TypeScope(tree.Compiled.Root);
        foreach (var (actualText, expectedAnswer, expectedException) in kst.Asserts)
        {
            var expectedText = expectedAnswer ?? string.Empty;
            var actual = KsExpression.Compile(actualText, scope);
            if (!actual.Succeeded)
            {
                return new CaseResult(id, false, "error", $"'{actualText}' does not compile: {actual.Diagnostics[0].Message}");
            }

            var got = actual.Expression!.Evaluate(tree.RootObject);
            if (expectedException is not null)
            {
                // Kaitai's error here is a conversion failing; any failed evaluation is that.
                if (got.Status != ExpressionStatus.Failed)
                {
                    return new CaseResult(id, false, "no error", $"'{actualText}' should fail with {expectedException}; it is {got}.");
                }

                continue;
            }

            if (expectedText.Trim() == "null")
            {
                if (got.Status != ExpressionStatus.Failed || !ReferenceEquals(got.Failure, Absence.Failure))
                {
                    return new CaseResult(id, false, "mismatch", $"'{actualText}' should be null; it is {got}.");
                }

                continue;
            }

            var expected = KsExpression.Compile(expectedText, scope);
            if (!expected.Succeeded)
            {
                return new CaseResult(id, false, "error", $"Expected '{expectedText}' does not compile: {expected.Diagnostics[0].Message}");
            }

            var wanted = expected.Expression!.Evaluate(tree.RootObject);
            if (!got.IsDone)
            {
                return new CaseResult(id, false, "error", $"'{actualText}' gives {got}.");
            }

            if (!wanted.IsDone)
            {
                return new CaseResult(id, false, "error", $"Expected '{expectedText}' gives {wanted}.");
            }

            if (!Same(got.Result, wanted.Result))
            {
                return new CaseResult(id, false, "mismatch", $"'{actualText}' is {got.Result}; expected {wanted.Result}.");
            }
        }

        return new CaseResult(id, true, string.Empty, string.Empty);
    }

    /// <summary>Equal as Kaitai's tests mean it: an enum value against its number, a float against a float.</summary>
    private static bool Same(KsValue got, KsValue wanted)
    {
        if (got.Equals(wanted))
        {
            return true;
        }

        if (got.Kind == KsValueKind.Float && wanted.Kind == KsValueKind.Float)
        {
            // The suite compares floats with a delta: an f4 is not exactly the double the spec writes.
            return Math.Abs(got.AsDouble() - wanted.AsDouble()) <= 1e-6 * Math.Max(1, Math.Abs(wanted.AsDouble()));
        }

        if (got.Kind == KsValueKind.Array && wanted.Kind == KsValueKind.Array)
        {
            var left = got.AsArray();
            var right = wanted.AsArray();
            var leftCount = left.Count();
            var rightCount = right.Count();
            if (!leftCount.IsDone || !rightCount.IsDone || !leftCount.Result.Equals(rightCount.Result))
            {
                return false;
            }

            leftCount.Result.TryGetInt64(out var count);
            for (long i = 0; i < count; i++)
            {
                var a = left.ElementAt(i);
                var b = right.ElementAt(i);
                if (!a.IsDone || !b.IsDone || !Same(a.Result, b.Result))
                {
                    return false;
                }
            }

            return true;
        }

        return got.Kind is KsValueKind.Enum or KsValueKind.Integer && wanted.Kind is KsValueKind.Enum or KsValueKind.Integer
            && got.AsInt128() == wanted.AsInt128();
    }

    private static CaseResult ExpectError(KsTree tree, string id, string expected)
    {
        var errors = new List<KsError>();
        var visited = 0;
        Walk(tree.Root, errors, ref visited, depth: 0);
        foreach (var error in errors)
        {
            if (error.Code == expected)
            {
                return new CaseResult(id, true, string.Empty, string.Empty);
            }
        }

        return errors.Count == 0
            ? new CaseResult(id, false, "no error", $"Reading everything gave no error; expected {expected}.")
            : new CaseResult(id, false, "error", $"Expected {expected}; found {errors[0]}.");
    }

    /// <summary>Visits a node and everything under it, collecting the errors that are a node's own (not the ones that follow from another's).</summary>
    private static void Walk(KsNode node, List<KsError> errors, ref int visited, int depth)
    {
        if (visited++ > WalkLimit || depth > 60)
        {
            return;
        }

        if (node.Status == KsNodeStatus.Failed && node.Error is { Kind: not KsErrorKind.Blocked } own)
        {
            errors.Add(own);
            return;
        }

        var value = node.ReadValue();
        if (!value.IsDone)
        {
            if (value.Status == ExpressionStatus.Failed && !ReferenceEquals(value.Failure, Absence.Failure))
            {
                errors.Add(new KsError(KsErrorKind.Expression, "ExpressionError", value.Failure!.Message));
            }

            return;
        }

        if (node.Kind is KsNodeKind.Object or KsNodeKind.Array)
        {
            foreach (var child in node.Children)
            {
                Walk(child, errors, ref visited, depth + 1);
            }
        }
    }
}

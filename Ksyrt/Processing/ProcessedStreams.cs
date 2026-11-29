using Ksyrt.Attributes;
using Ksyrt.Budgets;
using Ksyrt.Expressions;
using Ksyrt.Input;
using Ksyrt.Streams;
using Ksyrt.Tree;
using Ksyrt.Types;

namespace Ksyrt.Processing;

/// <summary>
/// Finds the decoded bytes of a processed attribute: evaluates the processor's arguments where the
/// attribute is, makes the processor, and keeps what it gives where the attribute's own object is
/// kept, written once. Placing never gets here - an attribute is placed from its raw size alone - so
/// nothing is decoded until a value or an object of the attribute is asked for.
/// </summary>
internal static class ProcessedStreams
{
    /// <summary>
    /// The decoded bytes of the element at <paramref name="index"/> (0 for an attribute that does not
    /// repeat), as an input whose offsets count from its first byte, settled and complete.
    /// <see cref="ValueState.Incomplete"/> or <see cref="ValueState.Pending"/> says the answer is not
    /// there yet and nothing was kept; <see cref="ValueState.Failed"/> says why it never will be.
    /// </summary>
    /// <param name="owner">The object the attribute belongs to.</param>
    /// <param name="plan">The attribute, which has a <see cref="AttributePlan.Process"/>.</param>
    /// <param name="element">How its elements are placed.</param>
    /// <param name="shape">What the element is read as.</param>
    /// <param name="io">The stream the raw bytes are in.</param>
    /// <param name="placement">Where the element lies, raw.</param>
    /// <param name="context">Where the processor's arguments are evaluated: the attribute's, with its index.</param>
    /// <param name="children">Where the decoded bytes are kept.</param>
    /// <param name="index">The element's number (0 for an attribute that does not repeat).</param>
    /// <param name="decoded">The decoded input, when the state is done.</param>
    /// <param name="error">Why there is none, when the state is failed.</param>
    public static ValueState Resolve(KsObject owner, AttributePlan plan, ElementPlan element, Shape shape, KsStream io, in Placement placement, EvaluationContext context, IChildCache children, long index, out IBinaryInput? decoded, out KsError? error)
    {
        decoded = null;
        error = null;
        var kept = children.FindProcessed(index);
        if (kept is null)
        {
            var state = Make(owner, plan, element, shape, io, placement, context, children, index, out kept, out error);
            if (state != ValueState.Done)
            {
                return state;
            }
        }

        decoded = kept!.Decoded;
        error = kept.Error;
        return error is null ? ValueState.Done : ValueState.Failed;
    }

    private static ValueState Make(KsObject owner, AttributePlan plan, ElementPlan element, Shape shape, KsStream io, in Placement placement, EvaluationContext context, IChildCache children, long index, out ProcessedStream? made, out KsError? error)
    {
        made = null;
        var process = plan.Process!;
        var values = process.Arguments.Length == 0 ? [] : new KsValue[process.Arguments.Length];
        var cursor = context.CursorBits;

        // The arguments see the stream where Kaitai's parsers have it when they process: just past the raw bytes.
        context.CursorBits = placement.EndBits;
        try
        {
            for (var i = 0; i < values.Length; i++)
            {
                var evaluation = context.Evaluate(process.Arguments[i]);
                if (!evaluation.IsDone)
                {
                    error = evaluation.Status == ExpressionStatus.Failed ? KsObject.ErrorOf(evaluation, "An argument of 'process' could not be evaluated.") : null;
                    return evaluation.Status switch
                    {
                        ExpressionStatus.Incomplete => ValueState.Incomplete,
                        ExpressionStatus.Pending => ValueState.Pending,
                        _ => ValueState.Failed,
                    };
                }

                values[i] = evaluation.Result;
            }
        }
        finally
        {
            context.CursorBits = cursor;
        }

        process.Create(values, owner.Tree.Options.Processors, out var transform, out var decoder, out var failure);
        var source = SourceOf(owner, children.Attribute, index);
        if (failure is not null)
        {
            made = ProcessedStream.Failed(failure);
        }
        else if (transform is not null)
        {
            var rawLength = ElementReader.ValueLengthOf(element, shape, io.Input, placement);
            made = ProcessedStream.Of(new DecodingView(io.Input, placement.StartByte, rawLength, transform) { Source = source });
        }
        else if (!KsBudget.MayRunToCompletion)
        {
            // A budgeted query never starts a decode: it is pending until a settle (or an unbudgeted read) has made it.
            error = null;
            return ValueState.Pending;
        }
        else
        {
            var rawLength = ElementReader.ValueLengthOf(element, shape, io.Input, placement);
            made = BufferedDecoding.Decode(decoder!, io.Input, placement.StartByte, rawLength, owner.Tree.Options, source, KsBudget.StoppingNow);
            if (made is null)
            {
                error = null;
                return ValueState.Pending;
            }
        }

        var kept = children.KeepProcessed(index, made);
        if (made.Decoded is SpilledBuffer spilled)
        {
            // The decode that was kept hands its spill buffer to the tree; one that lost a race gives its own back.
            if (ReferenceEquals(kept, made))
            {
                owner.Tree.KeepSpill(spilled.Buffer);
            }
            else
            {
                spilled.Buffer.Dispose();
            }
        }

        made = kept;
        error = null;
        return ValueState.Done;
    }

    /// <summary>The node of the processed attribute (or its element), which its decoded bytes belong to.</summary>
    private static KsNode SourceOf(KsObject owner, AttributeDefinition attribute, long index)
    {
        if (attribute.GetPlan().Repeat == RepeatKind.None)
        {
            return new KsNode(owner.Tree, owner, attribute.IsInstance ? owner.Definition.Seq.Count + attribute.Index : attribute.Index);
        }

        return owner.MemoOf(attribute).Array is { } array ? KsNode.ElementOf(owner.Tree, array, index, null) : default;
    }
}

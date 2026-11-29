using System;
using System.Collections.Generic;
using Ksyrt.Budgets;
using Ksyrt.Expressions;

namespace Ksyrt.Processing;

/// <summary>Which processor a <c>process:</c> names.</summary>
internal enum ProcessorKind : byte
{
    /// <summary><c>xor(key)</c>: a one-byte key, or a byte array cycled.</summary>
    Xor,

    /// <summary><c>rol(n)</c>: each byte rotated left by <c>n</c> bits.</summary>
    RotateLeft,

    /// <summary><c>ror(n)</c>: each byte rotated right by <c>n</c> bits.</summary>
    RotateRight,

    /// <summary><c>zlib</c>: a zlib stream inflated.</summary>
    Zlib,

    /// <summary>Any other name, supplied by the host in a <see cref="KsProcessorRegistry"/>.</summary>
    Custom,
}

/// <summary>
/// What an attribute's <c>process:</c> says, compiled: which processor, and its arguments as
/// expressions checked in the attribute's scope (so <c>xor(_index)</c> and <c>_io.pos</c> work).
/// The arguments are evaluated per attribute, and per element of a repeat, when the decoded bytes
/// are first needed; this turns the values into something that decodes.
/// </summary>
internal sealed class ProcessPlan
{
    /// <summary>The processor.</summary>
    public required ProcessorKind Kind { get; init; }

    /// <summary>The name as written, dotted for a custom processor (<c>nested.deeply.custom_fx</c>).</summary>
    public required string Name { get; init; }

    /// <summary>The arguments, in order.</summary>
    public required KsExpression[] Arguments { get; init; }

    /// <summary>
    /// Makes the processor for one attribute from its evaluated arguments: a transform when each
    /// output byte depends on its input byte alone, otherwise a decoder. Never throws - host code
    /// that does is caught and its message becomes <paramref name="failure"/>.
    /// </summary>
    /// <param name="values">The arguments' values.</param>
    /// <param name="registry">The host's custom processors; null for none.</param>
    /// <param name="transform">The transform, when that is what it is.</param>
    /// <param name="decoder">The decoder, when that is what it is.</param>
    /// <param name="failure">Why there is neither; null when there is one.</param>
    public void Create(KsValue[] values, KsProcessorRegistry? registry, out IKsByteTransform? transform, out IKsDecoder? decoder, out KsError? failure)
    {
        transform = null;
        decoder = null;
        failure = null;
        try
        {
            switch (this.Kind)
            {
                case ProcessorKind.Xor:
                    transform = values[0].Kind == KsValueKind.Bytes
                        ? XorTransform.Create(values[0].ToByteArray(), out failure)
                        : new XorTransform([(byte)values[0].AsInt128()]);
                    break;
                case ProcessorKind.RotateLeft:
                    transform = new RotateLeftTransform(Rotation(values[0]));
                    break;
                case ProcessorKind.RotateRight:
                    transform = new RotateLeftTransform(8 - Rotation(values[0]));
                    break;
                case ProcessorKind.Zlib:
                    decoder = new ZlibDecoder();
                    break;
                default:
                    this.CreateCustom(values, registry, out transform, out decoder, out failure);
                    break;
            }
        }
        catch (Exception exception)
        {
            transform = null;
            decoder = null;
            failure = Failed($"'{this.Name}' could not be set up: {exception.Message}");
        }
    }

    internal static KsError Failed(string message) => new(KsErrorKind.Decoding, "DecodingError", message);

    private static int Rotation(KsValue amount)
    {
        // Rotating by 8 or more bits is rotating by the remainder: the C# runtime refuses more than 7.
        var bits = (int)(amount.AsInt128() % 8);
        return bits < 0 ? bits + 8 : bits;
    }

    private void CreateCustom(KsValue[] values, KsProcessorRegistry? registry, out IKsByteTransform? transform, out IKsDecoder? decoder, out KsError? failure)
    {
        transform = null;
        decoder = null;
        failure = null;
        IReadOnlyList<KsValue> arguments = values;
        if (registry is not null && registry.TryGetTransform(this.Name, out var makeTransform))
        {
            // A host's transform may throw, and a view's reads cannot report that: it is decoded into a buffer, where the exception fails the node.
            decoder = new TransformDecoder(makeTransform(arguments));
        }
        else if (registry is not null && registry.TryGetDecoder(this.Name, out var makeDecoder))
        {
            decoder = makeDecoder(arguments);
        }
        else
        {
            failure = KsError.Spec($"the custom processor '{this.Name}' is not registered");
        }
    }
}

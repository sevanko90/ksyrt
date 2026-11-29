using System;
using System.Collections.Generic;
using Ksyrt.Streams;

namespace Ksyrt.Expressions;

/// <summary>
/// The type checker: resolves every name through an <see cref="IExpressionScope"/>, every
/// operator and method against its operands' types, and builds the evaluating tree, each node
/// specialised for those types. A problem is a diagnostic at the offending node; checking carries
/// on past it into the expression's other parts, so one pass reports every independent problem.
/// </summary>
internal sealed class ExpressionChecker(IExpressionScope scope, List<ExpressionDiagnostic> diagnostics)
{
    public BoundNode? Check(ExpressionSyntax syntax) => syntax switch
    {
        IntegerLiteralSyntax integer => new ConstantNode(KsType.Integer, integer.Offset, integer.Length, KsValue.FromInt128(integer.Number)),
        FloatLiteralSyntax number => new ConstantNode(KsType.Float, number.Offset, number.Length, KsValue.FromDouble(number.Number)),
        StringLiteralSyntax text => new ConstantNode(KsType.String, text.Offset, text.Length, KsValue.FromString(text.Text)),
        BooleanLiteralSyntax flag => new ConstantNode(KsType.Boolean, flag.Offset, flag.Length, KsValue.FromBoolean(flag.IsTrue)),
        ArrayLiteralSyntax array => this.CheckArray(array),
        EnumLiteralSyntax literal => this.CheckEnumLiteral(literal),
        InterpolatedStringSyntax interpolated => this.CheckInterpolated(interpolated),
        NameSyntax name => this.CheckName(name),
        MemberSyntax member => this.CheckMember(member),
        CallSyntax call => this.CheckCall(call),
        SubscriptSyntax subscript => this.CheckSubscript(subscript),
        CastSyntax cast => this.CheckCast(cast),
        SizeOfSyntax size => this.CheckSizeOf(size),
        UnarySyntax unary => this.CheckUnary(unary),
        BinarySyntax binary => this.CheckBinary(binary),
        ConditionalSyntax conditional => this.CheckConditional(conditional),
        _ => throw new InvalidOperationException($"No check for {syntax.Kind}."),
    };

    private BoundNode? CheckArray(ArrayLiteralSyntax array)
    {
        if (IsByteLiteral(array))
        {
            var bytes = new byte[array.Elements.Count];
            for (var i = 0; i < bytes.Length; i++)
            {
                bytes[i] = (byte)((IntegerLiteralSyntax)array.Elements[i]).Number;
            }

            return new ConstantNode(KsType.Bytes, array.Offset, array.Length, KsValue.FromBytes(bytes));
        }

        var elements = new BoundNode[array.Elements.Count];
        KsType? common = null;
        var failed = false;
        for (var i = 0; i < elements.Length; i++)
        {
            var element = this.Check(array.Elements[i]);
            if (element is null)
            {
                failed = true;
                continue;
            }

            elements[i] = element;
            if (common is null)
            {
                common = element.Type;
            }
            else if (Combine(common, element.Type) is { } combined)
            {
                common = combined;
            }
            else
            {
                failed = true;
                this.Report(ExpressionProblem.TypeMismatch, array.Elements[i], $"An array's elements must all be of one type: this one is {element.Type}, the ones before it {common}.");
            }
        }

        if (failed)
        {
            return null;
        }

        var allConstant = true;
        for (var i = 0; i < elements.Length; i++)
        {
            elements[i] = Convert(elements[i], common!);
            allConstant &= elements[i] is ConstantNode;
        }

        var type = KsType.ArrayOf(common!);
        if (!allConstant)
        {
            return new ArrayLiteralNode(type, array.Offset, array.Length, elements);
        }

        var values = new KsValue[elements.Length];
        for (var i = 0; i < values.Length; i++)
        {
            values[i] = ((ConstantNode)elements[i]).Constant;
        }

        return new ConstantNode(type, array.Offset, array.Length, KsValue.FromArray(new KsValueArray(values)));
    }

    /// <summary>A literal of integer literals, each 0..255 (and the empty literal), is a byte array, as Kaitai types it.</summary>
    private static bool IsByteLiteral(ArrayLiteralSyntax array)
    {
        foreach (var element in array.Elements)
        {
            if (element is not IntegerLiteralSyntax literal || literal.Number > 255)
            {
                return false;
            }
        }

        return true;
    }

    private BoundNode? CheckEnumLiteral(EnumLiteralSyntax literal)
    {
        var definition = scope.FindEnum(literal.EnumPath);
        if (definition is null)
        {
            return this.Report(ExpressionProblem.UnknownEnum, literal, $"There is no enum '{string.Join("::", literal.EnumPath)}' here.");
        }

        if (!definition.TryFindMember(literal.MemberName, out var number))
        {
            return this.Report(ExpressionProblem.UnknownEnumMember, literal, $"The enum '{definition.Name}' has no member '{literal.MemberName}'.");
        }

        return new ConstantNode(KsType.EnumOf(definition), literal.Offset, literal.Length, KsValue.FromEnum(definition, KsValue.FromInt128(number)));
    }

    private BoundNode? CheckInterpolated(InterpolatedStringSyntax interpolated)
    {
        var parts = new BoundNode[interpolated.Parts.Count];
        var failed = false;
        for (var i = 0; i < parts.Length; i++)
        {
            var part = this.Check(interpolated.Parts[i]);
            if (part is null)
            {
                failed = true;
                continue;
            }

            if (part.Type.Kind is not (KsTypeKind.String or KsTypeKind.Integer or KsTypeKind.Boolean))
            {
                failed = true;
                this.Report(ExpressionProblem.TypeMismatch, interpolated.Parts[i], $"An f-string can hold strings, integers and booleans, not {part.Type}.");
            }

            parts[i] = part;
        }

        return failed ? null : new InterpolatedNode(interpolated.Offset, interpolated.Length, parts);
    }

    private BoundNode? CheckName(NameSyntax name)
    {
        if (!scope.TryResolveName(name.Name, out var binding))
        {
            return this.Report(ExpressionProblem.UnknownName, name, $"'{name.Name}' is not an attribute, instance, parameter or special name here.");
        }

        return new NameNode(binding.Type, name.Offset, name.Length, name.Name, binding.Slot, binding.SizeSlot);
    }

    private BoundNode? CheckMember(MemberSyntax member)
    {
        var target = this.Check(member.Target);
        if (target is null)
        {
            return null;
        }

        if (member.MemberName == "_sizeof")
        {
            switch (target)
            {
                case NameNode { SizeSlot: >= 0 } name:
                    return new NameNode(KsType.Integer, member.Offset, member.Length, member.MemberName, name.SizeSlot, -1);
                case MemberNode { SizeSlot: >= 0 } owned:
                    return new MemberNode(KsType.Integer, member.Offset, member.Length, owned.Target, member.MemberName, owned.SizeSlot, -1);
                case { Type.Kind: not KsTypeKind.UserType }:
                    return this.Report(ExpressionProblem.NoStaticSize, member, "'_sizeof' is the size of an attribute or object, and this has none.");
            }
        }

        switch (target.Type.Kind)
        {
            case KsTypeKind.UserType:
                if (target.Type.UserType!.TryResolveMember(member.MemberName, out var binding))
                {
                    return new MemberNode(binding.Type, member.Offset, member.Length, target, member.MemberName, binding.Slot, binding.SizeSlot);
                }

                return this.Report(ExpressionProblem.UnknownMember, member.MemberOffset, member.MemberName.Length, $"The type '{target.Type.UserType.Name}' has no member '{member.MemberName}'.");
            case KsTypeKind.Any when member.MemberName is "_io":
                return new MemberNode(KsType.Stream, member.Offset, member.Length, target, member.MemberName, KsUniversalMembers.Io, -1);
            case KsTypeKind.Any when member.MemberName is "_root" or "_parent":
                return new MemberNode(KsType.Any, member.Offset, member.Length, target, member.MemberName, member.MemberName == "_root" ? KsUniversalMembers.Root : KsUniversalMembers.Parent, -1);
            case KsTypeKind.Any:
                return this.Report(ExpressionProblem.UnknownMember, member.MemberOffset, member.MemberName.Length, $"The type of this value is not known, so it has no member '{member.MemberName}': cast it first, with '.as<type>'.");
            default:
                return this.CheckMethod(member, target, member.MemberName, member.MemberOffset, []);
        }
    }

    private BoundNode? CheckCall(CallSyntax call)
    {
        var target = this.Check(call.Target);
        var arguments = new BoundNode[call.Arguments.Count];
        var failed = target is null;
        for (var i = 0; i < arguments.Length; i++)
        {
            var argument = this.Check(call.Arguments[i]);
            failed |= argument is null;
            arguments[i] = argument!;
        }

        if (failed)
        {
            return null;
        }

        if (target!.Type.Kind is KsTypeKind.UserType or KsTypeKind.Any)
        {
            return this.Report(ExpressionProblem.UnknownMember, call.MethodOffset, call.MethodName.Length, $"{BoundNode.Describe(target.Type)} has no method '{call.MethodName}'.");
        }

        return this.CheckMethod(call, target, call.MethodName, call.MethodOffset, arguments, call.Arguments);
    }

    private BoundNode? CheckMethod(ExpressionSyntax at, BoundNode target, string name, int nameOffset, BoundNode[] arguments, IReadOnlyList<ExpressionSyntax>? argumentSyntax = null)
    {
        var type = target.Type;
        var count = arguments.Length;
        (BuiltInMethod Method, KsType Result, string Signature)? found = (type.Kind, name) switch
        {
            (KsTypeKind.Integer, "to_s") => (BuiltInMethod.IntegerToString, KsType.String, "()"),
            (KsTypeKind.Float, "to_i") => (BuiltInMethod.FloatToInteger, KsType.Integer, "()"),
            (KsTypeKind.Boolean, "to_i") => (BuiltInMethod.BooleanToInteger, KsType.Integer, "()"),
            (KsTypeKind.Enum, "to_i") => (BuiltInMethod.EnumToInteger, KsType.Integer, "()"),
            (KsTypeKind.String, "length") => (BuiltInMethod.StringLength, KsType.Integer, "()"),
            (KsTypeKind.String, "reverse") => (BuiltInMethod.StringReverse, KsType.String, "()"),
            (KsTypeKind.String, "substring") => (BuiltInMethod.StringSubstring, KsType.String, "(from: integer, to: integer)"),
            (KsTypeKind.String, "to_i") => (BuiltInMethod.StringToInteger, KsType.Integer, "() or (radix: integer)"),
            (KsTypeKind.Bytes, "length" or "size") => (BuiltInMethod.BytesLength, KsType.Integer, "()"),
            (KsTypeKind.Bytes, "first") => (BuiltInMethod.BytesFirst, KsType.Unsigned(1), "()"),
            (KsTypeKind.Bytes, "last") => (BuiltInMethod.BytesLast, KsType.Unsigned(1), "()"),
            (KsTypeKind.Bytes, "min") => (BuiltInMethod.BytesMin, KsType.Unsigned(1), "()"),
            (KsTypeKind.Bytes, "max") => (BuiltInMethod.BytesMax, KsType.Unsigned(1), "()"),
            (KsTypeKind.Bytes, "to_s") => (BuiltInMethod.BytesToString, KsType.String, "(encoding: a string literal)"),
            (KsTypeKind.Array, "size") => (BuiltInMethod.ArraySize, KsType.Integer, "()"),
            (KsTypeKind.Array, "first") => (BuiltInMethod.ArrayFirst, type.Element!, "()"),
            (KsTypeKind.Array, "last") => (BuiltInMethod.ArrayLast, type.Element!, "()"),
            (KsTypeKind.Array, "min") => (BuiltInMethod.ArrayMin, type.Element!, "()"),
            (KsTypeKind.Array, "max") => (BuiltInMethod.ArrayMax, type.Element!, "()"),
            (KsTypeKind.Stream, "pos") => (BuiltInMethod.StreamPos, KsType.Integer, "()"),
            (KsTypeKind.Stream, "size") => (BuiltInMethod.StreamSize, KsType.Integer, "()"),
            (KsTypeKind.Stream, "eof") => (BuiltInMethod.StreamEof, KsType.Boolean, "()"),
            _ => null,
        };

        if (found is not { } method)
        {
            return this.Report(ExpressionProblem.UnknownMember, nameOffset, name.Length, $"{Capitalised(BoundNode.Describe(type))} has no method '{name}'.");
        }

        var fits = method.Method switch
        {
            BuiltInMethod.StringSubstring => count == 2 && IsInteger(arguments[0]) && IsInteger(arguments[1]),
            BuiltInMethod.StringToInteger => count == 0 || (count == 1 && IsInteger(arguments[0])),
            BuiltInMethod.BytesToString => count == 1 && arguments[0].Type.Kind == KsTypeKind.String,
            _ => count == 0,
        };

        if (!fits)
        {
            var given = new string[count];
            for (var i = 0; i < count; i++)
            {
                given[i] = arguments[i].Type.ToString();
            }

            return this.Report(ExpressionProblem.WrongArguments, at, $"'{name}' on {BoundNode.Describe(type)} takes {method.Signature}, not ({string.Join(", ", given)}).");
        }

        if (method.Method is BuiltInMethod.ArrayMin or BuiltInMethod.ArrayMax
            && type.Element!.Kind is not (KsTypeKind.Integer or KsTypeKind.Float or KsTypeKind.String or KsTypeKind.Bytes))
        {
            return this.Report(ExpressionProblem.TypeMismatch, nameOffset, name.Length, $"'{name}' needs elements that can be ordered; these are {type.Element}.");
        }

        KsEncoding? encoding = null;
        if (method.Method == BuiltInMethod.BytesToString)
        {
            if (arguments[0] is not ConstantNode { Constant.Kind: KsValueKind.String } literal || argumentSyntax![0] is not StringLiteralSyntax)
            {
                return this.Report(ExpressionProblem.UnknownEncoding, argumentSyntax![0], "'to_s' takes its encoding as a string literal, such as \"UTF-8\".");
            }

            encoding = KsEncoding.Find(literal.Constant.AsString());
            if (encoding is null)
            {
                return this.Report(ExpressionProblem.UnknownEncoding, argumentSyntax[0], $"'{literal.Constant.AsString()}' is not an encoding this runtime can decode.");
            }
        }

        return new MethodNode(method.Result, at.Offset, at.Length, method.Method, target, count > 0 ? arguments[0] : null, count > 1 ? arguments[1] : null, encoding);
    }

    private BoundNode? CheckSubscript(SubscriptSyntax subscript)
    {
        var target = this.Check(subscript.Target);
        var index = this.Check(subscript.Index);
        if (target is null || index is null)
        {
            return null;
        }

        if (!IsInteger(index))
        {
            return this.Report(ExpressionProblem.TypeMismatch, subscript.Index, $"An index is an integer, not {index.Type}.");
        }

        var element = target.Type.Kind switch
        {
            KsTypeKind.Bytes => KsType.Unsigned(1),
            KsTypeKind.Array => target.Type.Element,
            _ => null,
        };

        return element is null
            ? this.Report(ExpressionProblem.TypeMismatch, subscript, $"Only arrays and byte arrays can be indexed, not {target.Type}.")
            : new SubscriptNode(element, subscript.Offset, subscript.Length, target, index);
    }

    private BoundNode? CheckCast(CastSyntax cast)
    {
        var type = this.ResolveType(cast.TargetType);
        var target = this.Check(cast.Target);
        if (target is null || type is null)
        {
            return null;
        }

        var from = target.Type;
        if (from.Equals(type))
        {
            return target;
        }

        CastKind? kind = (from.Kind, type.Kind) switch
        {
            (KsTypeKind.Any, _) => CastKind.Check,
            (KsTypeKind.UserType, KsTypeKind.UserType) => CastKind.Check,
            (KsTypeKind.Integer, KsTypeKind.Integer) => type.Bits == 0 ? null : CastKind.WrapInteger,
            (KsTypeKind.Array, KsTypeKind.Bytes) when from.Element!.Kind == KsTypeKind.Integer => CastKind.ArrayToBytes,
            _ => null,
        };

        if (kind is { } change)
        {
            return new CastNode(type, cast.Offset, cast.Length, change, target);
        }

        // Retyping without any change: an integer to plain 'integer', a float of one width to another, int to float.
        if (from.Kind == type.Kind && type.Kind is KsTypeKind.Integer or KsTypeKind.Float or KsTypeKind.Array)
        {
            return Retyped(target, type, cast);
        }

        if (from.Kind == KsTypeKind.Integer && type.Kind == KsTypeKind.Float)
        {
            return new UnaryNode(type, cast.Offset, cast.Length, UnaryKind.IntegerToFloat, target);
        }

        return this.Report(ExpressionProblem.TypeMismatch, cast, $"{Capitalised(BoundNode.Describe(from))} cannot be cast to {type}.");
    }

    private static BoundNode Retyped(BoundNode target, KsType type, CastSyntax cast)
        => new CastNode(type, cast.Offset, cast.Length, CastKind.Check, target);

    private BoundNode? CheckSizeOf(SizeOfSyntax size)
    {
        var reference = size.Measured;
        long? bits = null;
        if (reference.IsArray)
        {
            return this.Report(ExpressionProblem.NoStaticSize, reference.Offset, reference.Length, $"An array type ({reference}) has no static size.");
        }

        if (reference.Path.Count == 1 && KsType.FindBuiltIn(reference.Path[0]) is { } builtIn)
        {
            bits = builtIn.Kind switch
            {
                KsTypeKind.Integer or KsTypeKind.Float => builtIn.Bits,
                KsTypeKind.Boolean => 1,
                _ => null,
            };
        }
        else
        {
            var type = scope.FindType(reference.Path);
            if (type is null)
            {
                return this.Report(ExpressionProblem.UnknownType, reference.Offset, reference.Length, $"There is no type '{reference}' here.");
            }

            bits = type.StaticBitSize;
        }

        if (bits is not { } known)
        {
            return this.Report(ExpressionProblem.NoStaticSize, reference.Offset, reference.Length, $"The type '{reference}' has no static size: it depends on what is read.");
        }

        var result = size.InBits ? known : (known + 7) / 8;
        return new ConstantNode(KsType.Integer, size.Offset, size.Length, KsValue.FromInt64(result));
    }

    private BoundNode? CheckUnary(UnarySyntax unary)
    {
        var operand = this.Check(unary.Operand);
        if (operand is null)
        {
            return null;
        }

        var kind = (unary.Operator, operand.Type.Kind) switch
        {
            (UnaryOperator.Negate, KsTypeKind.Integer) => UnaryKind.NegateInteger,
            (UnaryOperator.Negate, KsTypeKind.Float) => UnaryKind.NegateFloat,
            (UnaryOperator.Complement, KsTypeKind.Integer) => UnaryKind.Complement,
            (UnaryOperator.Not, KsTypeKind.Boolean) => UnaryKind.Not,
            _ => (UnaryKind?)null,
        };

        if (kind is null)
        {
            var symbol = unary.Operator switch
            {
                UnaryOperator.Negate => "-",
                UnaryOperator.Complement => "~",
                _ => "not",
            };
            return this.Report(ExpressionProblem.TypeMismatch, unary, $"'{symbol}' cannot be applied to {BoundNode.Describe(operand.Type)}.");
        }

        var type = kind == UnaryKind.NegateFloat ? KsType.Float : kind == UnaryKind.Not ? KsType.Boolean : KsType.Integer;

        // A negated literal is a literal: '-1' is a constant, as it is in every target language.
        if (operand is ConstantNode constant && kind is UnaryKind.NegateInteger or UnaryKind.NegateFloat)
        {
            var negated = kind == UnaryKind.NegateInteger ? KsIntegers.Negate(constant.Constant) : KsValue.FromDouble(-constant.Constant.DoubleOf());
            return new ConstantNode(type, unary.Offset, unary.Length, negated);
        }

        return new UnaryNode(type, unary.Offset, unary.Length, kind.Value, operand);
    }

    private BoundNode? CheckBinary(BinarySyntax binary)
    {
        var left = this.Check(binary.Left);
        var right = this.Check(binary.Right);
        if (left is null || right is null)
        {
            return null;
        }

        var a = left.Type;
        var b = right.Type;
        var op = binary.Operator;
        switch (op)
        {
            case BinaryOperator.And or BinaryOperator.Or:
                if (a.Kind == KsTypeKind.Boolean && b.Kind == KsTypeKind.Boolean)
                {
                    return new LogicalNode(binary.Offset, binary.Length, op == BinaryOperator.And, left, right);
                }

                break;
            case BinaryOperator.Add when a.Kind == b.Kind && a.Kind is KsTypeKind.String or KsTypeKind.Bytes:
                return new ConcatenationNode(a.Kind == KsTypeKind.String ? KsType.String : KsType.Bytes, binary.Offset, binary.Length, left, right);
            case BinaryOperator.Add when a.Kind == KsTypeKind.Array && b.Kind == KsTypeKind.Array:
                if (Combine(a.Element!, b.Element!) is { } element && !NeedsConversion(a.Element!, element) && !NeedsConversion(b.Element!, element))
                {
                    return new ConcatenationNode(KsType.ArrayOf(element), binary.Offset, binary.Length, left, right);
                }

                break;
            case BinaryOperator.Add or BinaryOperator.Subtract or BinaryOperator.Multiply or BinaryOperator.Divide or BinaryOperator.Modulo:
                if (a.IsNumeric && b.IsNumeric)
                {
                    var onFloats = a.Kind == KsTypeKind.Float || b.Kind == KsTypeKind.Float;
                    return new ArithmeticNode(onFloats ? KsType.Float : KsType.Integer, binary.Offset, binary.Length, op, left, right);
                }

                break;
            case BinaryOperator.ShiftLeft or BinaryOperator.ShiftRight or BinaryOperator.BitAnd or BinaryOperator.BitOr or BinaryOperator.BitXor:
                if (a.Kind == KsTypeKind.Integer && b.Kind == KsTypeKind.Integer)
                {
                    return new ArithmeticNode(KsType.Integer, binary.Offset, binary.Length, op, left, right);
                }

                break;
            default:
                return this.CheckComparison(binary, left, right);
        }

        return this.Report(ExpressionProblem.TypeMismatch, binary.OperatorOffset, SymbolOf(op).Length, $"'{SymbolOf(op)}' cannot be applied to {BoundNode.Describe(a)} and {BoundNode.Describe(b)}.");
    }

    /// <summary>Whether a value of type <paramref name="a"/> can be tested equal to one of type <paramref name="b"/>, as a switch's case keys are against what it switches on.</summary>
    /// <param name="a">The type switched on.</param>
    /// <param name="b">The type of a case key.</param>
    internal static bool CanBeEqual(KsType a, KsType b)
        => a.Kind == KsTypeKind.Any || b.Kind == KsTypeKind.Any || DomainOf(a, b, ordering: false) is not null;

    private static ComparisonDomain? DomainOf(KsType a, KsType b, bool ordering) => (a.Kind, b.Kind) switch
    {
        (KsTypeKind.Integer, KsTypeKind.Integer) => ComparisonDomain.Integers,
        (KsTypeKind.Integer or KsTypeKind.Float, KsTypeKind.Integer or KsTypeKind.Float) => ComparisonDomain.Floats,
        (KsTypeKind.String, KsTypeKind.String) => ComparisonDomain.Strings,
        (KsTypeKind.Bytes, KsTypeKind.Bytes) => ComparisonDomain.Bytes,
        (KsTypeKind.Boolean, KsTypeKind.Boolean) when !ordering => ComparisonDomain.Booleans,
        (KsTypeKind.Enum, KsTypeKind.Enum) when !ordering && ReferenceEquals(a.EnumDefinition, b.EnumDefinition) => ComparisonDomain.Enums,
        _ => null,
    };

    private BoundNode? CheckComparison(BinarySyntax binary, BoundNode left, BoundNode right)
    {
        var a = left.Type;
        var b = right.Type;
        var op = binary.Operator;
        var ordering = op is not (BinaryOperator.Equal or BinaryOperator.NotEqual);
        if (DomainOf(a, b, ordering) is { } chosen)
        {
            return new ComparisonNode(binary.Offset, binary.Length, op, chosen, left, right);
        }

        var message = a.Kind == KsTypeKind.Enum && b.Kind == KsTypeKind.Enum && ordering
            ? $"'{SymbolOf(op)}' cannot be used on enums: they are only equal or not."
            : $"{Capitalised(BoundNode.Describe(a))} and {BoundNode.Describe(b)} cannot be compared{(ordering ? $" with '{SymbolOf(op)}'" : string.Empty)}.";
        return this.Report(ExpressionProblem.TypeMismatch, binary.OperatorOffset, SymbolOf(op).Length, message);
    }

    private BoundNode? CheckConditional(ConditionalSyntax conditional)
    {
        var condition = this.Check(conditional.Condition);
        var whenTrue = this.Check(conditional.WhenTrue);
        var whenFalse = this.Check(conditional.WhenFalse);
        if (condition is null || whenTrue is null || whenFalse is null)
        {
            return null;
        }

        if (condition.Type.Kind != KsTypeKind.Boolean)
        {
            return this.Report(ExpressionProblem.TypeMismatch, conditional.Condition, $"A condition is a boolean, not {condition.Type}.");
        }

        if (Combine(whenTrue.Type, whenFalse.Type) is not { } type)
        {
            return this.Report(ExpressionProblem.TypeMismatch, conditional, $"The two branches must be of compatible types; they are {whenTrue.Type} and {whenFalse.Type}.");
        }

        return new ConditionalNode(type, conditional.Offset, conditional.Length, condition, Convert(whenTrue, type), Convert(whenFalse, type));
    }

    private KsType? ResolveType(TypeReferenceSyntax reference)
    {
        KsType? type = reference.Path.Count == 1 ? KsType.FindBuiltIn(reference.Path[0]) : null;
        if (type is null)
        {
            var userType = scope.FindType(reference.Path);
            if (userType is null)
            {
                this.Report(ExpressionProblem.UnknownType, reference.Offset, reference.Length, $"There is no type '{string.Join("::", reference.Path)}' here.");
                return null;
            }

            type = KsType.UserTypeOf(userType);
        }

        return reference.IsArray ? KsType.ArrayOf(type) : type;
    }

    /// <summary>
    /// The type two values combine to - a ternary's two branches, an array literal's elements: the
    /// same type; any two integers make <see cref="KsType.Integer"/>; an integer and a float make a
    /// float; two different user types make <see cref="KsType.Any"/>; arrays combine by element.
    /// Null when they do not combine.
    /// </summary>
    internal static KsType? Combine(KsType a, KsType b)
    {
        if (a.Equals(b))
        {
            return a;
        }

        switch (a.Kind, b.Kind)
        {
            case (KsTypeKind.Integer, KsTypeKind.Integer):
                return KsType.Integer;
            case (KsTypeKind.Integer or KsTypeKind.Float, KsTypeKind.Integer or KsTypeKind.Float):
                return KsType.Float;
            case (KsTypeKind.UserType or KsTypeKind.Any, KsTypeKind.UserType or KsTypeKind.Any):
                return KsType.Any;
            case (KsTypeKind.Array, KsTypeKind.Array):
                var element = Combine(a.Element!, b.Element!);
                return element is null || NeedsConversion(a.Element!, element) || NeedsConversion(b.Element!, element) ? null : KsType.ArrayOf(element);
            case (KsTypeKind.Boolean or KsTypeKind.String or KsTypeKind.Bytes or KsTypeKind.Stream, _) when a.Kind == b.Kind:
                return a.Kind switch
                {
                    KsTypeKind.Boolean => KsType.Boolean,
                    KsTypeKind.String => KsType.String,
                    KsTypeKind.Bytes => KsType.Bytes,
                    _ => KsType.Stream,
                };
            default:
                return null;
        }
    }

    private static bool NeedsConversion(KsType from, KsType to) => from.Kind == KsTypeKind.Integer && to.Kind == KsTypeKind.Float;

    /// <summary>The node, converted to a float when it is an integer combined into one.</summary>
    private static BoundNode Convert(BoundNode node, KsType to)
    {
        if (!NeedsConversion(node.Type, to))
        {
            return node;
        }

        return node is ConstantNode constant
            ? new ConstantNode(KsType.Float, node.Offset, node.Length, KsValue.FromDouble(KsIntegers.ToDouble(constant.Constant)))
            : new UnaryNode(KsType.Float, node.Offset, node.Length, UnaryKind.IntegerToFloat, node);
    }

    private static bool IsInteger(BoundNode node) => node.Type.Kind == KsTypeKind.Integer;

    private static string Capitalised(string text) => string.Concat(char.ToUpperInvariant(text[0]).ToString(), text.AsSpan(1));

    private static string SymbolOf(BinaryOperator op) => op switch
    {
        BinaryOperator.Multiply => "*",
        BinaryOperator.Divide => "/",
        BinaryOperator.Modulo => "%",
        BinaryOperator.Add => "+",
        BinaryOperator.Subtract => "-",
        BinaryOperator.ShiftLeft => "<<",
        BinaryOperator.ShiftRight => ">>",
        BinaryOperator.BitAnd => "&",
        BinaryOperator.BitXor => "^",
        BinaryOperator.BitOr => "|",
        BinaryOperator.Equal => "==",
        BinaryOperator.NotEqual => "!=",
        BinaryOperator.Less => "<",
        BinaryOperator.LessOrEqual => "<=",
        BinaryOperator.Greater => ">",
        BinaryOperator.GreaterOrEqual => ">=",
        BinaryOperator.And => "and",
        _ => "or",
    };

    private BoundNode? Report(ExpressionProblem problem, ExpressionSyntax at, string message)
        => this.Report(problem, at.Offset, at.Length, message);

    private BoundNode? Report(ExpressionProblem problem, int offset, int length, string message)
    {
        diagnostics.Add(new ExpressionDiagnostic(problem, offset, length, message));
        return null;
    }
}

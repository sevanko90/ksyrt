using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using Ksyrt.Budgets;
using Ksyrt.Expressions;
using Ksyrt.Processing;
using Ksyrt.Specs;
using Ksyrt.Streams;
using Ksyrt.Types;

namespace Ksyrt.Attributes;

/// <summary>
/// Reads an attribute's keys into an <see cref="AttributePlan"/>: parses and type-checks every
/// expression in the scope the attribute sits in, resolves its type, enum and encoding, and
/// finds what it does not support. It never throws and never half-compiles: the first problem
/// found is the plan's, and a plan with a problem is not used for placing.
/// </summary>
internal static class AttributeCompiler
{
    /// <summary>The type an attribute has for expressions; see <see cref="AttributeDefinition.GetMemberType"/>.</summary>
    public static KsType? MemberTypeOf(AttributeDefinition attribute)
    {
        if (attribute.IsValueInstance)
        {
            var compiled = attribute.GetValueCompilation();
            if (compiled.Expression is null)
            {
                return KsType.Any;
            }

            var type = compiled.Expression.ResultType;
            if (type.Kind == KsTypeKind.Integer && FindEnum(attribute) is { } enumDefinition)
            {
                type = KsType.EnumOf(enumDefinition);
            }

            return type;
        }

        var element = ElementTypeOf(attribute);
        return attribute.Source.Map.FindScalar("repeat") is { } repeat && repeat.Text is "expr" or "until" or "eos"
            ? KsType.ArrayOf(element)
            : element;
    }

    /// <summary>Compiles a value instance's <c>value</c> expression in its type's scope.</summary>
    public static ValueInstanceCompilation CompileValue(AttributeDefinition attribute)
    {
        if (attribute.Source.Map.Find("value") is not SpecScalar text)
        {
            return new(null, "'value' must be a single expression.");
        }

        var compiled = KsExpression.Compile(text.Text, new AttributeScope(attribute.Owner, hasIndex: false));
        return compiled.Succeeded
            ? new(compiled.Expression, null)
            : new(null, $"'value: {text.Text}' of '{attribute.Name}': {EndianPlan.Describe(compiled.Diagnostics)}");
    }

    /// <summary>Compiles <paramref name="attribute"/>; never throws.</summary>
    public static AttributePlan Compile(AttributeDefinition attribute) => new Builder(attribute).Build();

    /// <summary>The type of one element of <paramref name="attribute"/>, with its enum applied.</summary>
    private static KsType ElementTypeOf(AttributeDefinition attribute)
    {
        var owner = attribute.Owner;
        KsType type;
        switch (attribute.Source.Map.Find("type"))
        {
            case null:
                type = KsType.Bytes;
                break;
            case SpecScalar reference:
                type = TypeOfReference(owner, reference.Text);
                break;
            case SpecMap switched when switched.Find("cases") is SpecMap cases:
                var types = new List<KsType>();
                foreach (var entry in cases.Entries)
                {
                    if (entry.Content is SpecScalar caseType)
                    {
                        types.Add(TypeOfReference(owner, caseType.Text));
                    }
                }

                type = Combine(types);
                break;
            default:
                type = KsType.Any;
                break;
        }

        if (type.Kind is KsTypeKind.Integer or KsTypeKind.Boolean && FindEnum(attribute) is { } enumDefinition)
        {
            // A one-bit number with an enum is an integer, not the boolean b1 is without one.
            type = KsType.EnumOf(enumDefinition);
        }

        return type;
    }

    private static EnumDefinition? FindEnum(AttributeDefinition attribute)
        => attribute.Source.Map.FindScalar("enum")?.Text is { } text ? attribute.Owner.LookUpEnum(text.Split("::")) : null;

    /// <summary>The type a <c>type:</c> text means: a built-in, a user type, or <c>any</c> when it names nothing known (the plan reports that).</summary>
    private static KsType TypeOfReference(TypeDefinition owner, string text)
    {
        var parsed = ExpressionParser.ParseReference(text);
        if (!parsed.Succeeded)
        {
            return KsType.Any;
        }

        if (parsed.Path.Count == 1 && parsed.Arguments is null && KsType.FindBuiltIn(parsed.Path[0]) is { } builtIn)
        {
            return builtIn;
        }

        return owner.LookUpType(parsed.Path) is { } user ? KsType.UserTypeOf(user) : KsType.Any;
    }

    /// <summary>The one type a switch's cases have between them: their type when they agree, an integer when all are integers, otherwise <c>any</c>.</summary>
    private static KsType Combine(List<KsType> types)
    {
        if (types.Count == 0)
        {
            return KsType.Any;
        }

        var first = types[0];
        var allSame = true;
        var allIntegers = true;
        foreach (var type in types)
        {
            allSame &= type.Equals(first);
            allIntegers &= type.Kind == KsTypeKind.Integer;
        }

        return allSame ? first : allIntegers ? KsType.Integer : KsType.Any;
    }

    private sealed class Builder(AttributeDefinition attribute)
    {
        private readonly TypeDefinition owner = attribute.Owner;
        private readonly SpecMap map = attribute.Source.Map;
        private KsError? problem;
        private KsError? unsupported;
        private bool hasRepeat;

        public AttributePlan Build()
        {
            var repeat = this.ReadRepeat(out var repeatCount, out var repeatUntil, out var staticCount);
            var memberType = attribute.GetMemberType() ?? KsType.Any;
            var elementType = repeat == RepeatKind.None ? memberType : memberType.Element ?? KsType.Any;
            var attributeScope = new AttributeScope(this.owner, this.hasRepeat);

            var ifExpression = this.Expression("if", this.map.Find("if"), attributeScope, KsTypeKind.Boolean);
            if (this.map.Find("pos") is null && this.map.Find("io") is null && attribute.IsInstance && !attribute.IsValueInstance)
            {
                // Read at wherever the stream happens to be: a position that depends on what was read
                // before, which a lazy read has no answer to.
                this.unsupported ??= KsError.Unsupported("an instance with no 'pos' (it would read wherever the stream was left)");
            }

            if (attribute.IsValueInstance)
            {
                foreach (var key in new[] { "size", "size-eos", "type", "pos", "io", "contents", "terminator", "process" })
                {
                    if (this.map.Find(key) is not null)
                    {
                        this.Fail($"A value instance is computed, not read: it cannot have '{key}'.");
                    }
                }

                var compiled = attribute.GetValueCompilation();
                this.problem ??= compiled.Problem is { } message ? KsError.Spec(message) : null;
                return new AttributePlan
                {
                    Problem = this.problem,
                    Unsupported = this.unsupported,
                    If = ifExpression,
                    Repeat = RepeatKind.None,
                    ValueExpression = compiled.Expression,
                    NeedsContext = true,
                    Enum = FindEnum(attribute),
                    ElementType = memberType,
                    MemberType = memberType,
                    Valid = null,
                };
            }

            var element = this.BuildElement(elementType, attributeScope, out var enumDefinition);
            var position = this.Expression("pos", this.map.Find("pos"), attributeScope, KsTypeKind.Integer);
            var stream = this.Expression("io", this.map.Find("io"), attributeScope, KsTypeKind.Stream);
            var valid = this.BuildValidation(elementType);
            var process = this.BuildProcess(attributeScope);

            if (element is not null)
            {
                element.FixedBits = FixedBitsOf(element);
            }

            return new AttributePlan
            {
                NeedsContext = ifExpression is not null || repeat != RepeatKind.None || valid is not null || position is not null
                    || stream is not null || process is not null || element is null || UsesExpressions(element),
                Problem = this.problem,
                Unsupported = this.unsupported,
                If = ifExpression,
                Repeat = repeat,
                RepeatCount = repeatCount,
                RepeatUntil = repeatUntil,
                StaticCount = staticCount,
                Element = element,
                Position = position,
                Stream = stream,
                Enum = enumDefinition,
                Valid = valid,
                Process = process,
                ElementType = elementType,
                MemberType = memberType,
            };
        }

        private static bool UsesExpressions(ElementPlan element)
        {
            if (element.Switch is not null || element.SizeMode == SizeMode.Expression || element.ParentExpression is not null)
            {
                return true;
            }

            return element.Shape is { Arguments.Length: > 0 };
        }

        private static long FixedBitsOf(ElementPlan element)
        {
            if (element.Switch is { } choice)
            {
                // A switch whose every case, and a default, is one fixed size is fixed; one with no
                // default may match nothing, which is no bytes at all. Bit-sized cases would make the
                // start of the next element depend on the case, so they are not.
                if (choice.Else is null || choice.Else.Kind == ShapeKind.Bits)
                {
                    return -1;
                }

                var size = FixedBitsOfShape(element, choice.Else);
                foreach (var shape in choice.Shapes)
                {
                    if (shape.Kind == ShapeKind.Bits || FixedBitsOfShape(element, shape) != size)
                    {
                        return -1;
                    }
                }

                return size;
            }

            return element.Shape is { } single ? FixedBitsOfShape(element, single) : -1;
        }

        private static long FixedBitsOfShape(ElementPlan element, Shape shape)
        {
            if (element.Contents is { } contents)
            {
                return contents.Length * 8L;
            }

            switch (shape.Kind)
            {
                case ShapeKind.Integer or ShapeKind.Float:
                    return shape.Width * 8L;
                case ShapeKind.Bits:
                    return shape.Bits;
                case ShapeKind.Bytes or ShapeKind.Str:
                    return element is { SizeMode: SizeMode.Expression, StaticSize: >= 0 } ? element.StaticSize * 8 : -1;
                case ShapeKind.User:
                    if (element is { SizeMode: SizeMode.Expression, StaticSize: >= 0 })
                    {
                        return element.StaticSize * 8;
                    }

                    return element.SizeMode == SizeMode.None && shape.User!.StaticBitSize is { } bits && bits % 8 == 0 && shape.Arguments.Length == 0 ? bits : -1;
                default:
                    return -1;
            }
        }

        private RepeatKind ReadRepeat(out KsExpression? count, out KsExpression? until, out long staticCount)
        {
            count = null;
            until = null;
            staticCount = -1;
            if (this.map.Find("repeat") is not { } node)
            {
                if (this.map.Find("repeat-expr") is not null || this.map.Find("repeat-until") is not null)
                {
                    this.Fail("'repeat-expr' and 'repeat-until' need 'repeat' to say which kind of repeat it is.");
                }

                return RepeatKind.None;
            }

            if (node is not SpecScalar kind)
            {
                this.Fail("'repeat' must be expr, until or eos.");
                return RepeatKind.None;
            }

            this.hasRepeat = true;
            var scope = new AttributeScope(this.owner, hasIndex: true);
            switch (kind.Text)
            {
                case "expr":
                    count = this.Expression("repeat-expr", this.map.Find("repeat-expr"), scope, KsTypeKind.Integer);
                    if (this.map.Find("repeat-expr") is null)
                    {
                        this.Fail("'repeat: expr' needs a 'repeat-expr'.");
                    }

                    if (count is not null && ConstantEvaluation.TryGetInteger(count, out var constant))
                    {
                        staticCount = constant;
                    }

                    return RepeatKind.Count;
                case "until":
                    var elementType = this.ElementTypeForCondition();
                    until = this.Expression(
                        "repeat-until",
                        this.map.Find("repeat-until"),
                        new AttributeScope(this.owner, hasIndex: true, currentType: elementType),
                        KsTypeKind.Boolean);
                    if (this.map.Find("repeat-until") is null)
                    {
                        this.Fail("'repeat: until' needs a 'repeat-until'.");
                    }

                    return RepeatKind.Until;
                case "eos":
                    return RepeatKind.ToEnd;
                default:
                    this.Fail($"'repeat: {kind.Text}' is not expr, until or eos.");
                    return RepeatKind.None;
            }
        }

        private KsType ElementTypeForCondition()
        {
            var memberType = attribute.GetMemberType();
            return memberType?.Element ?? KsType.Any;
        }

        private ElementPlan? BuildElement(KsType elementType, AttributeScope scope, out EnumDefinition? enumDefinition)
        {
            enumDefinition = FindEnum(attribute);
            if (this.map.FindScalar("enum") is { } enumKey)
            {
                if (enumDefinition is null)
                {
                    this.Fail($"The enum '{enumKey.Text}' is not defined here (imports are not supported yet).");
                }
                else if (elementType.Kind != KsTypeKind.Enum)
                {
                    this.Fail($"An enum applies to a whole number, and '{attribute.Name}' is not one.");
                }
            }

            Shape? shape = null;
            SwitchPlan? switched = null;
            switch (this.map.Find("type"))
            {
                case null:
                    shape = new Shape { Kind = ShapeKind.Bytes, Type = KsType.Bytes, Text = "bytes" };
                    break;
                case SpecScalar reference:
                    shape = this.BuildShape(reference.Text, scope);
                    break;
                case SpecMap switchMap:
                    switched = this.BuildSwitch(switchMap, scope);
                    break;
                default:
                    this.Fail("'type' must be a type name or a switch-on with cases.");
                    break;
            }

            if (shape is { Kind: ShapeKind.Integer or ShapeKind.Float, Endian: Endian.Inherit, Width: > 1 } && this.owner.Endianness.Spec is null)
            {
                this.Fail($"'{shape.Text}' has no byte order: give 'meta/endian', or write '{shape.Text}le' or '{shape.Text}be'.");
            }

            // size, size-eos
            var sizeMode = SizeMode.None;
            KsExpression? sizeExpression = null;
            var staticSize = -1L;
            if (this.map.Find("size") is { } size)
            {
                sizeExpression = this.Expression("size", size, scope, KsTypeKind.Integer);
                sizeMode = SizeMode.Expression;
                if (sizeExpression is not null && ConstantEvaluation.TryGetInteger(sizeExpression, out var constant) && constant >= 0)
                {
                    staticSize = constant;
                }
            }

            if (this.map.FindScalar("size-eos") is { } sizeEos && sizeEos.TryGetBoolean(out var toEnd) && toEnd)
            {
                if (sizeMode == SizeMode.Expression)
                {
                    this.Fail("'size' and 'size-eos' cannot both be given.");
                }

                sizeMode = SizeMode.ToEnd;
            }

            var contents = this.ReadContents();
            var isString = shape is { Kind: ShapeKind.Str or ShapeKind.Strz } || switched is not null && AnyShape(switched, ShapeKind.Str, ShapeKind.Strz);
            KsEncoding? encoding = null;
            string? encodingProblem = null;
            if (isString)
            {
                var name = this.map.FindScalar("encoding")?.Text ?? this.owner.DefaultEncoding;
                if (name is null)
                {
                    encodingProblem = "A string needs an encoding: give 'encoding' on the attribute or 'meta/encoding'.";
                }
                else
                {
                    encoding = KsEncoding.Find(name);
                    encodingProblem = encoding is null ? $"The encoding '{name}' is not known." : null;
                }
            }

            this.ReadSizeless(shape, switched, sizeMode, contents);

            return new ElementPlan
            {
                Shape = shape,
                Switch = switched,
                SizeMode = sizeMode,
                SizeExpression = sizeExpression,
                StaticSize = contents is null ? staticSize : contents.Length,
                Terminator = this.ReadByte("terminator"),
                IncludeTerminator = this.ReadFlag("include", false),
                ConsumeTerminator = this.ReadFlag("consume", true),
                EndOfStreamIsError = this.ReadFlag("eos-error", true),
                PadRight = this.ReadByte("pad-right"),
                Encoding = encoding,
                EncodingProblem = encodingProblem,
                Contents = contents,
                ParentExpression = this.ReadParent(scope, out var noParent),
                HasNoParent = noParent,
            };
        }

        private static bool AnyShape(SwitchPlan plan, ShapeKind first, ShapeKind second)
        {
            foreach (var shape in plan.Shapes)
            {
                if (shape.Kind == first || shape.Kind == second)
                {
                    return true;
                }
            }

            return plan.Else is { } other && (other.Kind == first || other.Kind == second);
        }

        /// <summary>Checks that an attribute whose length nothing gives can still be placed.</summary>
        private void ReadSizeless(Shape? shape, SwitchPlan? switched, SizeMode sizeMode, byte[]? contents)
        {
            if (sizeMode != SizeMode.None || contents is not null || switched is not null || shape is null)
            {
                return;
            }

            if (shape.Kind == ShapeKind.Bytes && this.map.Find("terminator") is null)
            {
                this.Fail("'bytes' needs 'size', 'size-eos' or a 'terminator'.");
            }

            if (shape.Kind == ShapeKind.Str && this.map.Find("terminator") is null)
            {
                this.Fail("'str' needs 'size', 'size-eos' or a 'terminator'; 'strz' is a string up to a zero.");
            }
        }

        private Shape? BuildShape(string text, AttributeScope scope)
        {
            var parsed = ExpressionParser.ParseReference(text);
            if (!parsed.Succeeded)
            {
                this.Fail($"The type '{text}' does not parse: {EndianPlan.Describe(parsed.Diagnostics)}");
                return null;
            }

            if (parsed.Path.Count == 1 && parsed.Arguments is null)
            {
                var name = parsed.Path[0];
                switch (name)
                {
                    case "str":
                        return new Shape { Kind = ShapeKind.Str, Type = KsType.String, Text = name };
                    case "strz":
                        return new Shape { Kind = ShapeKind.Strz, Type = KsType.String, Text = name };
                    case "bytes":
                        return new Shape { Kind = ShapeKind.Bytes, Type = KsType.Bytes, Text = name };
                }

                if (this.TryNumber(name) is { } number)
                {
                    return number;
                }
            }

            var user = this.owner.LookUpType(parsed.Path);
            if (user is null)
            {
                var imports = this.owner.Compiled.HasImports ? " (imports are not supported yet)"
                    : this.owner.Compiled.Source.Meta?.KsOpaqueTypes == true ? " (opaque types are not supported yet)"
                    : string.Empty;
                this.Fail($"The type '{text}' is not defined here{imports}.");
                return null;
            }

            var arguments = new List<KsExpression>();
            if (parsed.Arguments is not null)
            {
                foreach (var argument in parsed.Arguments)
                {
                    var compiled = KsExpression.Compile(ExpressionParser.Parse(text.Substring(argument.Offset, argument.Length)), scope);
                    if (!compiled.Succeeded)
                    {
                        this.Fail($"An argument of '{text}' does not compile: {EndianPlan.Describe(compiled.Diagnostics)}");
                        return null;
                    }

                    arguments.Add(compiled.Expression!);
                }
            }

            if (arguments.Count != user.Params.Count)
            {
                this.Fail($"The type '{user.Name}' takes {user.Params.Count} parameter(s) and '{text}' gives {arguments.Count}.");
                return null;
            }

            return new Shape { Kind = ShapeKind.User, Type = KsType.UserTypeOf(user), User = user, Arguments = [.. arguments], Text = text };
        }

        private Shape? TryNumber(string name)
        {
            if (KsType.FindBuiltIn(name) is not { } type || name.Length < 2)
            {
                return null;
            }

            var endian = Endian.Inherit;
            var core = name.AsSpan();
            if (core.EndsWith("le", StringComparison.Ordinal))
            {
                endian = Endian.Little;
                core = core[..^2];
            }
            else if (core.EndsWith("be", StringComparison.Ordinal))
            {
                endian = Endian.Big;
                core = core[..^2];
            }

            if (!int.TryParse(core[1..], NumberStyles.None, CultureInfo.InvariantCulture, out var width))
            {
                return null;
            }

            switch (core[0])
            {
                case 'u':
                    return new Shape { Kind = ShapeKind.Integer, Type = type, Width = width, Signed = false, Endian = endian, Text = name };
                case 's':
                    return new Shape { Kind = ShapeKind.Integer, Type = type, Width = width, Signed = true, Endian = endian, Text = name };
                case 'f':
                    return new Shape { Kind = ShapeKind.Float, Type = type, Width = width, Endian = endian, Text = name };
                case 'b':
                    var little = endian == Endian.Inherit ? this.owner.BitsAreLittleEndian : endian == Endian.Little;
                    return new Shape { Kind = ShapeKind.Bits, Type = type, Bits = width, BitsLittleEndian = little, Text = name };
                default:
                    return null;
            }
        }

        private SwitchPlan? BuildSwitch(SpecMap switchMap, AttributeScope scope)
        {
            var on = this.Expression("switch-on", switchMap.Find("switch-on"), scope, kind: null);
            if (switchMap.Find("switch-on") is null)
            {
                this.Fail("A switch needs a 'switch-on'.");
                return null;
            }

            if (switchMap.Find("cases") is not SpecMap cases)
            {
                this.Fail("A switch needs 'cases'.");
                return null;
            }

            if (on is null)
            {
                return null;
            }

            var caseScope = new AttributeScope(this.owner, this.hasRepeat, onType: on.ResultType);
            var keys = new List<KsExpression>();
            var shapes = new List<Shape>();
            Shape? other = null;
            foreach (var entry in cases.Entries)
            {
                if (entry.Content is not SpecScalar caseType)
                {
                    this.Fail($"The case '{entry.Key.Text}' must name a type.");
                    return null;
                }

                var shape = this.BuildShape(caseType.Text, scope);
                if (shape is null)
                {
                    return null;
                }

                if (entry.Key.Text == "_" && entry.Key.Style == SpecScalarStyle.Plain)
                {
                    other = shape;
                    continue;
                }

                var key = this.Expression("a case key", entry.Key, caseScope, kind: null);
                if (key is null)
                {
                    return null;
                }

                keys.Add(key);
                shapes.Add(shape);
            }

            return new SwitchPlan { On = on, Keys = [.. keys], Shapes = [.. shapes], Else = other };
        }

        private byte[]? ReadContents()
        {
            if (this.map.Find("contents") is not { } node)
            {
                return null;
            }

            var bytes = new List<byte>();
            IEnumerable<SpecNode> elements = node is SpecList list ? list.Elements : [node];
            foreach (var element in elements)
            {
                if (element is not SpecScalar scalar)
                {
                    this.Fail("'contents' holds bytes and strings.");
                    return null;
                }

                if (scalar.TryGetInteger(out var number))
                {
                    if (number < 0 || number > 255)
                    {
                        this.Fail($"'contents' holds bytes, and {number} is not one.");
                        return null;
                    }

                    bytes.Add((byte)number);
                }
                else
                {
                    bytes.AddRange(Encoding.UTF8.GetBytes(scalar.Text));
                }
            }

            return [.. bytes];
        }

        private ValidationPlan? BuildValidation(KsType elementType)
        {
            if (this.map.Find("valid") is not { } node)
            {
                return null;
            }

            var scope = new AttributeScope(this.owner, this.hasRepeat, currentType: elementType);
            var checks = new List<ValidCheck>();
            EnumDefinition? inEnum = null;
            switch (node)
            {
                case SpecScalar shortForm:
                    this.AddCheck(checks, ValidKind.Equal, "_ == ({0})", shortForm.Text, scope);
                    break;
                case SpecMap valid:
                    foreach (var entry in valid.Entries)
                    {
                        switch (entry.Key.Text)
                        {
                            case "eq" when entry.Content is SpecScalar eq:
                                this.AddCheck(checks, ValidKind.Equal, "_ == ({0})", eq.Text, scope);
                                break;
                            case "min" when entry.Content is SpecScalar min:
                                this.AddCheck(checks, ValidKind.AtLeast, "_ >= ({0})", min.Text, scope);
                                break;
                            case "max" when entry.Content is SpecScalar max:
                                this.AddCheck(checks, ValidKind.AtMost, "_ <= ({0})", max.Text, scope);
                                break;
                            case "expr" when entry.Content is SpecScalar expr:
                                this.AddCheck(checks, ValidKind.Expression, "({0})", expr.Text, scope);
                                break;
                            case "any-of" when entry.Content is SpecList anyOf:
                                var alternatives = new StringBuilder();
                                foreach (var option in anyOf.Elements)
                                {
                                    if (option is not SpecScalar alternative)
                                    {
                                        this.Fail("'valid/any-of' holds expressions.");
                                        continue;
                                    }

                                    alternatives.Append(alternatives.Length == 0 ? string.Empty : " or ");
                                    alternatives.Append(CultureInfo.InvariantCulture, $"(_ == ({alternative.Text}))");
                                }

                                this.AddCheck(checks, ValidKind.AnyOf, "{0}", alternatives.ToString(), scope);
                                break;
                            case "in-enum" when entry.Content is SpecScalar flag && flag.TryGetBoolean(out var wanted):
                                if (wanted)
                                {
                                    inEnum = elementType.EnumDefinition as EnumDefinition;
                                    if (inEnum is null)
                                    {
                                        this.Fail("'valid/in-enum' applies to an attribute with an enum.");
                                    }
                                    else
                                    {
                                        checks.Add(new ValidCheck(ValidKind.InEnum, null));
                                    }
                                }

                                break;
                            default:
                                if (!entry.IsExtension)
                                {
                                    this.Fail($"'valid/{entry.Key.Text}' is not a check ('eq', 'min', 'max', 'any-of', 'expr' or 'in-enum').");
                                }

                                break;
                        }
                    }

                    break;
                default:
                    this.Fail("'valid' is an expression or a map of checks.");
                    break;
            }

            return new ValidationPlan { Checks = [.. checks], InEnum = inEnum };
        }

        private void AddCheck(List<ValidCheck> checks, ValidKind kind, string template, string text, AttributeScope scope)
        {
            var source = template.Replace("{0}", text, StringComparison.Ordinal);
            var compiled = KsExpression.Compile(source, scope);
            if (!compiled.Succeeded)
            {
                this.Fail($"'valid' ({text}): {EndianPlan.Describe(compiled.Diagnostics)}");
                return;
            }

            if (compiled.Expression!.ResultType.Kind != KsTypeKind.Boolean)
            {
                this.Fail($"'valid' ({text}) must be a boolean.");
                return;
            }

            checks.Add(new ValidCheck(kind, compiled.Expression));
        }

        private ProcessPlan? BuildProcess(AttributeScope scope)
        {
            if (this.map.Find("process") is not { } node)
            {
                return null;
            }

            if (node is not SpecScalar text)
            {
                this.Fail("'process' is the name of a processor, with its arguments in brackets.");
                return null;
            }

            var parsed = ExpressionParser.ParseReference(text.Text);
            if (!parsed.Succeeded)
            {
                this.Fail($"'process: {text.Text}' does not parse: {EndianPlan.Describe(parsed.Diagnostics)}");
                return null;
            }

            var arguments = new List<KsExpression>();
            foreach (var argument in parsed.Arguments ?? [])
            {
                var compiled = KsExpression.Compile(ExpressionParser.Parse(text.Text.Substring(argument.Offset, argument.Length)), scope);
                if (!compiled.Succeeded)
                {
                    this.Fail($"An argument of 'process: {text.Text}' does not compile: {EndianPlan.Describe(compiled.Diagnostics)}");
                    return null;
                }

                arguments.Add(compiled.Expression!);
            }

            var name = string.Join('.', parsed.Path);
            var kind = name switch
            {
                "xor" => ProcessorKind.Xor,
                "rol" => ProcessorKind.RotateLeft,
                "ror" => ProcessorKind.RotateRight,
                "zlib" => ProcessorKind.Zlib,
                _ => ProcessorKind.Custom,
            };
            if (!this.CheckProcessArguments(name, kind, arguments))
            {
                return null;
            }

            return new ProcessPlan { Kind = kind, Name = name, Arguments = [.. arguments] };
        }

        private bool CheckProcessArguments(string name, ProcessorKind kind, List<KsExpression> arguments)
        {
            var wanted = kind switch
            {
                ProcessorKind.Xor or ProcessorKind.RotateLeft or ProcessorKind.RotateRight => 1,
                ProcessorKind.Zlib => 0,
                _ => arguments.Count,
            };
            if (arguments.Count != wanted)
            {
                this.Fail($"'process: {name}' takes {wanted} argument(s), not {arguments.Count}.");
                return false;
            }

            if (kind == ProcessorKind.Xor && arguments[0].ResultType.Kind is not (KsTypeKind.Integer or KsTypeKind.Bytes))
            {
                this.Fail($"The key of 'process: xor' is an integer or a byte array, not {arguments[0].ResultType}.");
                return false;
            }

            if (kind is ProcessorKind.RotateLeft or ProcessorKind.RotateRight && arguments[0].ResultType.Kind != KsTypeKind.Integer)
            {
                this.Fail($"The amount of 'process: {name}' is an integer, not {arguments[0].ResultType}.");
                return false;
            }

            return true;
        }

        private KsExpression? ReadParent(AttributeScope scope, out bool noParent)
        {
            noParent = false;
            if (this.map.Find("parent") is not SpecScalar parent)
            {
                return null;
            }

            if (parent.TryGetBoolean(out var flag))
            {
                noParent = !flag;
                return null;
            }

            return this.Expression("parent", parent, scope, kind: null);
        }

        private int ReadByte(string key)
        {
            if (this.map.Find(key) is not SpecScalar scalar)
            {
                return -1;
            }

            if (!scalar.TryGetInteger(out var number) || number < 0 || number > 255)
            {
                this.Fail($"'{key}' is a byte (0..255).");
                return -1;
            }

            return (int)number;
        }

        private bool ReadFlag(string key, bool otherwise)
        {
            if (this.map.Find(key) is not SpecScalar scalar)
            {
                return otherwise;
            }

            if (scalar.TryGetBoolean(out var flag))
            {
                return flag;
            }

            this.Fail($"'{key}' is true or false.");
            return otherwise;
        }

        private KsExpression? Expression(string what, SpecNode? node, IExpressionScope scope, KsTypeKind? kind)
        {
            if (node is null)
            {
                return null;
            }

            if (node is not SpecScalar scalar)
            {
                this.Fail($"'{what}' must be a single expression.");
                return null;
            }

            var compiled = KsExpression.Compile(scalar.Text, scope);
            if (!compiled.Succeeded)
            {
                this.Fail($"'{what}' ({scalar.Text}) of '{attribute.Name}': {EndianPlan.Describe(compiled.Diagnostics)}");
                return null;
            }

            var expression = compiled.Expression!;
            if (kind is { } expected && expression.ResultType.Kind != expected)
            {
                this.Fail($"'{what}' ({scalar.Text}) of '{attribute.Name}' must be {Describe(expected)}, not {expression.ResultType}.");
                return null;
            }

            return expression;
        }

        private static string Describe(KsTypeKind kind) => kind switch
        {
            KsTypeKind.Boolean => "a boolean",
            KsTypeKind.Integer => "an integer",
            KsTypeKind.Stream => "a stream",
            _ => kind.ToString(),
        };

        private void Fail(string message) => this.problem ??= KsError.Spec(message);
    }
}

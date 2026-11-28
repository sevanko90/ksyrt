using Ksyrt.Expressions;

namespace Ksyrt.Tests.Support;

/// <summary>
/// A scope and runtime in one, built in a test: names bound to values, or to other expressions
/// (as a value instance is), enums, and user types. Step 4 implements the same two interfaces over
/// a resolved spec and its object graph; this one is the smallest thing that answers them.
/// </summary>
public sealed class TestExpressionScope : IExpressionScope, IExpressionRuntime
{
    private readonly Dictionary<string, int> slotByName = new(StringComparer.Ordinal);
    private readonly List<Entry> entries = [];
    private readonly Dictionary<string, IExpressionEnum> enums = new(StringComparer.Ordinal);
    private readonly Dictionary<string, IExpressionUserType> types = new(StringComparer.Ordinal);

    /// <summary>How many times a name has been read, by name: what laziness tests count.</summary>
    public Dictionary<string, int> Reads { get; } = new(StringComparer.Ordinal);

    /// <summary>Binds <paramref name="name"/> to <paramref name="value"/> of <paramref name="type"/>.</summary>
    public TestExpressionScope With(string name, KsType type, KsValue value, long? size = null)
    {
        this.Add(name, new Entry(name, type, KsEvaluation.Done(value), null, size));
        return this;
    }

    /// <summary>Binds <paramref name="name"/> to an evaluation that is not a value (failed, incomplete, pending).</summary>
    public TestExpressionScope WithEvaluation(string name, KsType type, KsEvaluation evaluation)
    {
        this.Add(name, new Entry(name, type, evaluation, null, null));
        return this;
    }

    /// <summary>An integer <paramref name="name"/> of <paramref name="type"/> (default <c>integer</c>).</summary>
    public TestExpressionScope WithInteger(string name, long number, KsType? type = null)
        => this.With(name, type ?? KsType.Integer, KsValue.FromInt64(number));

    /// <summary>A string <paramref name="name"/>.</summary>
    public TestExpressionScope WithString(string name, string text) => this.With(name, KsType.String, KsValue.FromString(text));

    /// <summary>A byte array <paramref name="name"/>, held as an array.</summary>
    public TestExpressionScope WithBytes(string name, params byte[] bytes) => this.With(name, KsType.Bytes, KsValue.FromBytes(bytes), bytes.Length);

    /// <summary>
    /// Binds <paramref name="name"/> to <paramref name="expression"/>, compiled in this scope when
    /// first asked for - a value instance.
    /// </summary>
    public TestExpressionScope WithExpression(string name, string expression)
    {
        this.Add(name, new Entry(name, null, default, expression, null));
        return this;
    }

    /// <summary>Adds an enum, found by its name, or by <paramref name="path"/> (<c>outer::animal</c>) when given.</summary>
    public TestExpressionScope WithEnum(IExpressionEnum definition, string? path = null)
    {
        this.enums[path ?? definition.Name] = definition;
        return this;
    }

    /// <summary>Adds a user type, found by its name (and by a path ending in it).</summary>
    public TestExpressionScope WithType(IExpressionUserType definition)
    {
        this.types[definition.Name] = definition;
        return this;
    }

    /// <summary>Compiles <paramref name="text"/> here, failing the test with its diagnostics if it does not compile.</summary>
    public KsExpression Compile(string text)
    {
        var compiled = KsExpression.Compile(text, this);
        Assert.True(compiled.Succeeded, $"'{text}': {string.Join("; ", compiled.Diagnostics)}");
        return compiled.Expression!;
    }

    /// <summary>Compiles and evaluates <paramref name="text"/> here.</summary>
    public KsEvaluation Evaluate(string text) => this.Compile(text).Evaluate(this);

    /// <summary>Compiles and evaluates <paramref name="text"/> here, failing the test unless it gives a value.</summary>
    public KsValue Value(string text)
    {
        var evaluation = this.Evaluate(text);
        Assert.True(evaluation.IsDone, $"'{text}': {evaluation}");
        return evaluation.Result;
    }

    /// <summary>The diagnostics compiling <paramref name="text"/> here gives.</summary>
    public IReadOnlyList<ExpressionDiagnostic> Problems(string text) => KsExpression.Compile(text, this).Diagnostics;

    /// <inheritdoc/>
    public bool TryResolveName(string name, out KsNameBinding binding)
    {
        if (!this.slotByName.TryGetValue(name, out var slot))
        {
            binding = default;
            return false;
        }

        var entry = this.entries[slot];
        var type = entry.Type ?? this.CompileEntry(entry).ResultType;
        binding = new KsNameBinding(type, slot, entry.Size is null ? -1 : slot + 1_000_000);
        return true;
    }

    /// <inheritdoc/>
    public IExpressionEnum? FindEnum(IReadOnlyList<string> path)
        => this.enums.GetValueOrDefault(string.Join("::", path)) ?? this.enums.GetValueOrDefault(path[^1]);

    /// <inheritdoc/>
    public IExpressionUserType? FindType(IReadOnlyList<string> path) => this.types.GetValueOrDefault(path[^1]);

    /// <inheritdoc/>
    public KsEvaluation ReadName(int slot)
    {
        if (slot >= 1_000_000)
        {
            return KsEvaluation.Done(KsValue.FromInt64(this.entries[slot - 1_000_000].Size!.Value));
        }

        var entry = this.entries[slot];
        this.Reads[entry.Name] = this.Reads.GetValueOrDefault(entry.Name) + 1;
        return entry.Expression is null ? entry.Evaluation : this.CompileEntry(entry).Evaluate(this);
    }

    private KsExpression CompileEntry(Entry entry) => entry.Compiled ??= this.Compile(entry.Expression!);

    private void Add(string name, Entry entry)
    {
        this.slotByName[name] = this.entries.Count;
        this.entries.Add(entry);
    }

    private sealed class Entry(string name, KsType? type, KsEvaluation evaluation, string? expression, long? size)
    {
        public string Name { get; } = name;

        public KsType? Type { get; } = type;

        public KsEvaluation Evaluation { get; } = evaluation;

        public string? Expression { get; } = expression;

        public long? Size { get; } = size;

        public KsExpression? Compiled { get; set; }
    }
}

/// <summary>An enum built in a test.</summary>
public sealed class TestEnum(string name, params (string Member, long Number)[] members) : IExpressionEnum
{
    /// <inheritdoc/>
    public string Name { get; } = name;

    /// <inheritdoc/>
    public bool TryFindMember(string memberName, out Int128 number)
    {
        foreach (var (member, value) in members)
        {
            if (member == memberName)
            {
                number = value;
                return true;
            }
        }

        number = 0;
        return false;
    }

    /// <summary>The value of <paramref name="memberName"/>, for building runtime values.</summary>
    public KsValue ValueOf(string memberName)
    {
        Assert.True(this.TryFindMember(memberName, out var number));
        return KsValue.FromEnum(this, KsValue.FromInt128(number));
    }
}

/// <summary>A user type built in a test: members with types, and objects holding their values.</summary>
public sealed class TestUserType(string name, long? staticBitSize = null) : IExpressionUserType
{
    private readonly List<(string Name, KsType Type)> members = [];

    /// <inheritdoc/>
    public string Name { get; } = name;

    /// <inheritdoc/>
    public long? StaticBitSize { get; } = staticBitSize;

    /// <summary>Declares a member.</summary>
    public TestUserType WithMember(string memberName, KsType type)
    {
        this.members.Add((memberName, type));
        return this;
    }

    /// <inheritdoc/>
    public bool TryResolveMember(string name, out KsNameBinding binding)
    {
        for (var i = 0; i < this.members.Count; i++)
        {
            if (this.members[i].Name == name)
            {
                binding = new KsNameBinding(this.members[i].Type, i);
                return true;
            }
        }

        binding = default;
        return false;
    }

    /// <summary>An object of this type whose members have <paramref name="values"/>, in declaration order.</summary>
    public KsValue NewObject(params KsValue[] values) => KsValue.FromObject(new TestObject(this, values));

    private sealed class TestObject(TestUserType type, KsValue[] values) : IExpressionObject
    {
        public IExpressionUserType Type => type;

        public KsEvaluation ReadMember(int slot) => KsEvaluation.Done(values[slot]);
    }
}

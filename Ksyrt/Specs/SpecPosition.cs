namespace Ksyrt.Specs;

/// <summary>
/// Where something sits in a <c>.ksy</c> file, so every problem and every later error can point at
/// its line. Both numbers start at 1. A spec built in code has no file, and its positions are the
/// default value, which <see cref="IsKnown"/> reports as unknown.
/// </summary>
/// <param name="Line">The 1-based line, or 0 when the position is unknown.</param>
/// <param name="Column">The 1-based column (in UTF-16 characters), or 0 when the position is unknown.</param>
public readonly record struct SpecPosition(int Line, int Column)
{
    /// <summary>Whether this is a place in a file; false for a spec built in code.</summary>
    public bool IsKnown => this.Line > 0;

    /// <summary>The position as <c>line:column</c>, or a note that it was built in code.</summary>
    public override string ToString()
        => this.IsKnown ? $"{this.Line}:{this.Column}" : "(built in code)";
}

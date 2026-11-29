using System.Globalization;
using ModelContextProtocol;

namespace Ksyrt.Mcp.Listing;

/// <summary>The arguments a query takes, checked: a bad one is an error that says what is accepted.</summary>
internal static class Limits
{
    /// <summary>The deepest listing.</summary>
    public const int MaxDepth = 16;

    /// <summary>How many elements of an array a listing shows when the client does not say.</summary>
    public const int DefaultTake = 50;

    /// <summary>The most elements of an array one listing shows.</summary>
    public const int MaxTake = 1000;

    /// <summary>The most bytes <c>hex</c> shows, and the most <c>get</c> shows of a node's bytes.</summary>
    public const int MaxBytes = 4096;

    /// <summary>Checks the arguments of a listing.</summary>
    /// <param name="depth">How many levels under the node to list.</param>
    /// <param name="skip">The first element of an array to show.</param>
    /// <param name="take">How many elements to show.</param>
    /// <exception cref="McpException">An argument is out of range.</exception>
    public static void CheckListing(int depth, long skip, int take)
    {
        InRange(depth, 0, MaxDepth, "depth");
        InRange(skip, 0, long.MaxValue, "skip");
        InRange(take, 1, MaxTake, "take");
    }

    /// <summary>Checks a count of bytes to show.</summary>
    /// <param name="count">The count.</param>
    /// <param name="argument">The argument's name, for the message.</param>
    /// <exception cref="McpException">The count is out of range.</exception>
    public static void CheckBytes(long count, string argument) => InRange(count, 1, MaxBytes, argument);

    /// <summary>An offset written in decimal or as <c>0x</c> and hexadecimal digits.</summary>
    /// <param name="text">The text from the client.</param>
    /// <param name="argument">The argument's name, for the message.</param>
    /// <exception cref="McpException">The text is not a non-negative number.</exception>
    public static long ParseOffset(string? text, string argument)
    {
        var digits = text?.Trim() ?? string.Empty;
        var parsed = digits.StartsWith("0x", StringComparison.OrdinalIgnoreCase)
            ? long.TryParse(digits.AsSpan(2), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var hex) ? hex : -1
            : long.TryParse(digits, NumberStyles.None, CultureInfo.InvariantCulture, out var decimalNumber) ? decimalNumber : -1;
        return parsed >= 0
            ? parsed
            : throw new McpException($"'{argument}' is '{text}', which is not an offset: write a non-negative number in decimal or as 0x and hexadecimal digits.");
    }

    private static void InRange(long number, long least, long most, string argument)
    {
        if (number < least || number > most)
        {
            throw new McpException($"'{argument}' is {number.ToString(CultureInfo.InvariantCulture)}, which is not accepted: use {(most == long.MaxValue ? $"{least} or more" : $"{least} to {most}")}.");
        }
    }
}

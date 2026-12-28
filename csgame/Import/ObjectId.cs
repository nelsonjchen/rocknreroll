using System;
using System.Globalization;

namespace KatamariReroll.Import;

/// A Unity object's id as text in converted data: a plain number, whatever the computer's region. Until December 2026
/// the import wrote it as the region does, which can be another minus sign (U+2212) or one with a direction mark.
/// Such data is still read.
public static class ObjectId
{
    public static string Text(long id) => id.ToString(CultureInfo.InvariantCulture);

    public static long Parse(ReadOnlySpan<char> text) => TryParse(text, out long id) ? id
        : throw new FormatException($"'{text}' is not an object id");

    public static bool TryParse(ReadOnlySpan<char> text, out long id) =>
        long.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out id)
        || text.IndexOfAny(Others) >= 0 && long.TryParse(Plain(text.ToString()), NumberStyles.Integer, CultureInfo.InvariantCulture, out id);

    /// An id, or a name that ends in one ("file:id"), as Text writes it.
    public static string Plain(string text) => text.AsSpan().IndexOfAny(Others) < 0 ? text
        : text.Replace('\u2212', '-').Replace("\u200e", "").Replace("\u200f", "").Replace("\u061c", "");

    const string Others = "\u2212\u200e\u200f\u061c";
}

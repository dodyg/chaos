using Chaos.Domain.Views;

namespace Chaos.Infrastructure.Search;

/// <summary>
/// Text normalization shared by the index writer and query parser (PLAN §5 FTS rules). FTS5
/// is lexical, so both sides fold the same way: compatibility normalization, combining marks
/// removed (Latin accents and Arabic harakat), the Arabic tatweel dropped, and Arabic-Indic
/// and Persian digits mapped to ASCII digits. Case folding is left to the unicode61 tokenizer.
/// </summary>
public static class SearchText
{
    /// <summary>Bump when normalization changes; startup then rebuilds the index.</summary>
    public const int NormalizationVersion = 1;

    public static string Normalize(string? text) => ViewSearchText.Normalize(text);

    /// <summary>
    /// Turns free text into a safe FTS5 MATCH expression: the normalized input is split into
    /// letter/digit runs, each run becomes a quoted prefix term, and terms are ANDed. Quotes,
    /// operators and punctuation therefore can never form FTS syntax or crash a query.
    /// </summary>
    /// <returns>The expression, or null when the input has no searchable word.</returns>
    public static string? ToMatchExpression(string? text)
    {
        var terms = Terms(Normalize(text));
        return terms.Count == 0 ? null : string.Join(" AND ", terms.Select(term => $"\"{term}\"*"));
    }

    public static IReadOnlyList<string> Terms(string normalized) => ViewSearchText.Terms(normalized);
}

using System.Globalization;
using System.Text;

namespace Chaos.Domain.Views;

/// <summary>Normalization and word boundaries shared by task search and saved views.</summary>
public static class ViewSearchText
{
    private const char ArabicTatweel = 'ـ';

    public static string Normalize(string? text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return string.Empty;
        }

        var decomposed = text.Normalize(NormalizationForm.FormKD);
        var builder = new StringBuilder(decomposed.Length);
        foreach (var character in decomposed)
        {
            switch (character)
            {
                case ArabicTatweel:
                    continue;
                case >= '٠' and <= '٩':
                    builder.Append((char)('0' + (character - '٠')));
                    continue;
                case >= '۰' and <= '۹':
                    builder.Append((char)('0' + (character - '۰')));
                    continue;
            }

            if (CharUnicodeInfo.GetUnicodeCategory(character) is UnicodeCategory.NonSpacingMark or UnicodeCategory.EnclosingMark)
            {
                continue;
            }

            builder.Append(character);
        }

        return builder.ToString().Normalize(NormalizationForm.FormKC);
    }

    /// <summary>Letter/digit runs of already-normalized text (surrogate pairs kept whole).</summary>
    public static IReadOnlyList<string> Terms(string normalized)
    {
        var terms = new List<string>();
        var current = new StringBuilder();
        for (var index = 0; index < normalized.Length; index++)
        {
            var isPair = char.IsHighSurrogate(normalized[index]) && index + 1 < normalized.Length && char.IsLowSurrogate(normalized[index + 1]);
            var isWordCharacter = isPair
                ? char.IsLetterOrDigit(normalized, index)
                : char.IsLetterOrDigit(normalized[index]);
            if (isWordCharacter)
            {
                current.Append(normalized[index]);
                if (isPair)
                {
                    current.Append(normalized[++index]);
                }

                continue;
            }

            if (isPair)
            {
                index++;
            }

            Flush();
        }

        Flush();
        return terms;

        void Flush()
        {
            if (current.Length > 0)
            {
                terms.Add(current.ToString());
                current.Clear();
            }
        }
    }
}

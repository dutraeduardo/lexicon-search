namespace Lexicon.Core.Analysis;

/// <summary>
/// Deterministic lightweight suffix stemmer supporting common English and Portuguese inflections.
/// Designed to improve recall without heavy morphological dictionaries or external dependencies.
/// </summary>
public static class LightStemmer
{
    private static readonly (string Suffix, string Replacement, int MinStemLength)[] Rules =
    [
        // Portuguese nominal and verbal suffixes (diacritic-folded)
        ("acoes", "acao", 3),
        ("icoes", "icao", 3),
        ("mente", "", 4),
        ("ando", "", 4),
        ("endo", "", 4),
        ("indo", "", 4),
        ("ados", "", 4),
        ("adas", "", 4),
        ("idos", "", 4),
        ("idas", "", 4),
        ("adores", "ador", 3),
        ("amento", "ar", 4),
        ("imento", "ir", 4),
        ("acao", "ar", 4),
        ("icao", "ir", 4),

        // English suffixes
        ("ations", "at", 3),
        ("ation", "at", 3),
        ("ments", "", 4),
        ("ment", "", 4),
        ("ness", "", 4),
        ("ities", "it", 3),
        ("icity", "ic", 3),
        ("ingly", "", 4),
        ("edly", "", 4),
        ("ing", "", 4),
        ("ies", "y", 3),
        ("ied", "y", 3),
        ("ers", "er", 3),
        ("es", "", 4),
        ("ed", "", 4),
        ("ly", "", 4),
        ("s", "", 3)
    ];

    /// <summary>
    /// Applies a single conservative suffix-stripping step to a normalized lowercase token.
    /// </summary>
    /// <param name="term">Normalized lowercase, diacritic-free token.</param>
    /// <returns>The stemmed token, or the original token if no safe rule applies.</returns>
    public static string Stem(string term)
    {
        if (term.Length <= 3 || ContainsDigit(term))
        {
            return term;
        }

        // Preserve trailing double-s words like "class" or "process".
        if (term.EndsWith("ss", StringComparison.Ordinal))
        {
            return term;
        }

        foreach (var (suffix, replacement, minStemLength) in Rules)
        {
            if (term.EndsWith(suffix, StringComparison.Ordinal))
            {
                var stemLength = term.Length - suffix.Length;
                if (stemLength >= minStemLength)
                {
                    var stem = term[..stemLength];
                    if (suffix == "ing" && stem.Length >= 2 && stem[^1] == stem[^2] && IsConsonant(stem[^1]))
                    {
                        stem = stem[..^1];
                    }
                    else if (suffix == "ed" && stem.Length >= 2 && stem[^1] == stem[^2] && IsConsonant(stem[^1]))
                    {
                        stem = stem[..^1];
                    }

                    return replacement.Length == 0 ? stem : string.Concat(stem, replacement);
                }
            }
        }

        return term;
    }

    private static bool ContainsDigit(string term)
    {
        foreach (var c in term)
        {
            if (char.IsDigit(c))
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsConsonant(char c) =>
        c is >= 'a' and <= 'z' && c is not ('a' or 'e' or 'i' or 'o' or 'u');
}

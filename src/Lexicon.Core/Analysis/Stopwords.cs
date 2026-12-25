namespace Lexicon.Core.Analysis;

/// <summary>
/// Built-in English and Portuguese (PT-BR) stopword list stored in normalized ASCII-folded form.
/// </summary>
public static class Stopwords
{
    private static readonly HashSet<string> Words = new(StringComparer.Ordinal)
    {
        // English
        "a", "an", "and", "are", "as", "at", "be", "but", "by", "for", "from",
        "had", "has", "have", "he", "her", "hers", "him", "his", "how", "i",
        "if", "in", "into", "is", "it", "its", "me", "my", "no", "not", "of",
        "on", "or", "our", "ours", "she", "so", "such", "than", "that", "the",
        "their", "theirs", "them", "then", "there", "these", "they", "this",
        "those", "to", "too", "up", "us", "very", "was", "we", "were", "what",
        "when", "where", "which", "while", "who", "whom", "why", "will", "with",
        "you", "your", "yours",

        // Portuguese (PT-BR, diacritics already removed)
        "ao", "aos", "aquela", "aquelas", "aquele", "aqueles", "aquilo", "as",
        "ate", "com", "como", "da", "das", "de", "dela", "delas", "dele",
        "deles", "depois", "do", "dos", "e", "ela", "elas", "ele", "eles",
        "em", "entre", "era", "eram", "essa", "essas", "esse", "esses", "esta",
        "estao", "estas", "estava", "este", "estes", "eu", "foi", "fomos",
        "for", "foram", "ha", "isso", "isto", "ja", "lhe", "lhes", "mais",
        "mas", "me", "mesmo", "meu", "meus", "minha", "minhas", "muito", "na",
        "nao", "nas", "nem", "no", "nos", "nossa", "nossas", "nosso", "nossos",
        "num", "numa", "o", "os", "ou", "para", "pela", "pelas", "pelo",
        "pelos", "por", "qual", "quando", "que", "quem", "sao", "se", "seja",
        "sem", "ser", "seu", "seus", "so", "sua", "suas", "tambem", "te",
        "tem", "tenho", "ter", "teu", "teus", "toda", "todas", "todo", "todos",
        "tu", "tua", "tuas", "um", "uma", "umas", "uns", "voce", "voces", "vos"
    };

    /// <summary>
    /// Determines whether the provided normalized term is a stopword.
    /// </summary>
    /// <param name="normalizedTerm">A lowercase, diacritic-free token.</param>
    /// <returns><see langword="true"/> if the token is a stopword; otherwise <see langword="false"/>.</returns>
    public static bool Contains(string normalizedTerm) => Words.Contains(normalizedTerm);
}

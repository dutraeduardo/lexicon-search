namespace Lexicon.Api;

/// <summary>
/// Server-side configuration options bound from <c>Lexicon</c> config section or environment variables.
/// </summary>
public sealed class LexiconApiOptions
{
    /// <summary>
    /// Configuration section name.
    /// </summary>
    public const string SectionName = "Lexicon";

    /// <summary>
    /// Gets or sets the sole allowed directory root that <c>POST /api/v1/index</c> may index.
    /// Clients cannot override this path via HTTP requests.
    /// </summary>
    public string RootPath { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the optional binary <c>.lex</c> index file loaded at startup and persisted after reindexing.
    /// </summary>
    public string IndexPath { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets optional allowed file extensions (empty uses engine defaults).
    /// </summary>
    public string[] Extensions { get; set; } = [];

    /// <summary>
    /// Gets or sets a value indicating whether <see cref="IndexWatchService"/> monitors
    /// <see cref="RootPath"/> in real time via <see cref="FileSystemWatcher"/>.
    /// Activated when <c>LEXICON_WATCH=true</c>, <c>Lexicon:Watch=true</c>, or <c>--watch</c>.
    /// </summary>
    public bool Watch { get; set; }

    /// <summary>
    /// Gets or sets the debounce interval in milliseconds used by <see cref="IndexWatchService"/>
    /// to coalesce rapid filesystem events before triggering incremental reindexing.
    /// </summary>
    public int WatchDebounceMs { get; set; } = 500;
}

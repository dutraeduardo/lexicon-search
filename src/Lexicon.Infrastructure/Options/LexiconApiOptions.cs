namespace Lexicon.Infrastructure.Options;

public sealed class LexiconApiOptions
{
    public const string SectionName = "Lexicon";

    public string RootPath { get; set; } = string.Empty;

    public string IndexPath { get; set; } = string.Empty;

    public string[] Extensions { get; set; } = [];

    public string[] WatchedFolders { get; set; } = [];

    public bool Watch { get; set; }

    public int WatchDebounceMs { get; set; } = 500;

    public int RateLimitPerMinute { get; set; } = 600;
}

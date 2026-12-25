using System.Text;

namespace Lexicon.Core.Indexing;

/// <summary>
/// Parses Markdown and source-code files into structured title, heading, and body fields
/// while skipping binary files, oversized files (&gt; 2 MiB), and heavy build/dependency directories.
/// </summary>
public static class DocumentParser
{
    /// <summary>
    /// Maximum allowed source file size in bytes (2 MiB).
    /// </summary>
    public const long MaxFileSizeBytes = 2 * 1024 * 1024;

    /// <summary>
    /// Maximum preview text retained per document for snippet generation (32 KiB).
    /// </summary>
    public const int MaxSnippetSourceChars = 32 * 1024;

    /// <summary>
    /// Default ignored directory names skipped during recursive directory traversal.
    /// </summary>
    public static IReadOnlySet<string> IgnoredDirectories { get; } = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        ".git",
        ".hg",
        ".svn",
        "node_modules",
        "bin",
        "obj",
        "target",
        ".godot",
        "dist",
        "build",
        "__pycache__",
        ".venv",
        "venv",
        ".idea",
        ".vs",
        "TestResults"
    };

    /// <summary>
    /// Default file extensions indexed when none are specified.
    /// </summary>
    public static IReadOnlySet<string> DefaultExtensions { get; } = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        ".md", ".markdown", ".cs", ".rs", ".py", ".ts", ".tsx", ".js", ".jsx",
        ".txt", ".json", ".yml", ".yaml", ".toml", ".sql", ".sh"
    };

    /// <summary>
    /// Attempts to read and parse a file into a <see cref="ParsedDocument"/>.
    /// </summary>
    /// <param name="rootDirectory">Base directory used to compute the relative path.</param>
    /// <param name="filePath">Full path to the file on disk.</param>
    /// <param name="document">Resulting parsed document when successful; otherwise <see langword="null"/>.</param>
    /// <returns><see langword="true"/> when parsed; <see langword="false"/> if skipped as binary, oversized, or unreadable.</returns>
    public static bool TryParse(string rootDirectory, string filePath, out ParsedDocument? document)
    {
        document = null;
        var fullRoot = Path.GetFullPath(rootDirectory);
        if (!IsContainedInRoot(fullRoot, filePath))
        {
            return false;
        }

        try
        {
            var info = new FileInfo(filePath);
            if (!info.Exists || !IsSafeFileInRoot(fullRoot, info) || info.Length > MaxFileSizeBytes)
            {
                return false;
            }

            var bytes = File.ReadAllBytes(filePath);
            if (IsBinary(bytes))
            {
                return false;
            }

            var content = Encoding.UTF8.GetString(bytes);
            var relativePath = Path.GetRelativePath(fullRoot, Path.GetFullPath(filePath)).Replace('\\', '/');
            var hash = HashUtility.Fnv1a64(bytes);

            document = ParseContent(relativePath, content, info.Length, info.LastWriteTimeUtc.Ticks, hash);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or DecoderFallbackException)
        {
            return false;
        }
    }

    /// <summary>
    /// Parses already-loaded text content into a <see cref="ParsedDocument"/>.
    /// </summary>
    /// <param name="relativePath">Forward-slash relative document path.</param>
    /// <param name="content">Decoded text content.</param>
    /// <param name="fileSizeBytes">Source byte size.</param>
    /// <param name="lastWriteUtcTicks">UTC modification timestamp in ticks.</param>
    /// <param name="contentHash">Precomputed FNV-1a 64-bit content hash.</param>
    /// <returns>Structured <see cref="ParsedDocument"/>.</returns>
    public static ParsedDocument ParseContent(
        string relativePath,
        string content,
        long fileSizeBytes,
        long lastWriteUtcTicks,
        ulong contentHash)
    {
        var ext = Path.GetExtension(relativePath);
        var isMarkdown = ext.Equals(".md", StringComparison.OrdinalIgnoreCase) ||
                         ext.Equals(".markdown", StringComparison.OrdinalIgnoreCase);

        var fileNameStem = Path.GetFileNameWithoutExtension(relativePath);
        string? firstH1 = null;
        var headings = new StringBuilder();

        if (isMarkdown)
        {
            using var reader = new StringReader(content);
            string? line;
            while ((line = reader.ReadLine()) is not null)
            {
                var trimmed = line.TrimStart();
                if (trimmed.StartsWith("# ", StringComparison.Ordinal))
                {
                    var headingText = trimmed[2..].Trim();
                    if (firstH1 is null && headingText.Length > 0)
                    {
                        firstH1 = headingText;
                    }
                    else if (headingText.Length > 0)
                    {
                        headings.Append(headingText).Append(' ');
                    }
                }
                else if (trimmed.StartsWith("##", StringComparison.Ordinal))
                {
                    var hashes = 0;
                    while (hashes < trimmed.Length && trimmed[hashes] == '#')
                    {
                        hashes++;
                    }

                    if (hashes <= 6 && hashes < trimmed.Length && trimmed[hashes] == ' ')
                    {
                        var headingText = trimmed[(hashes + 1)..].Trim();
                        if (headingText.Length > 0)
                        {
                            headings.Append(headingText).Append(' ');
                        }
                    }
                }
            }
        }
        else
        {
            // For source files, surface the filename and directory segments as lightweight headings.
            headings.Append(relativePath.Replace('/', ' '));
        }

        var title = firstH1 ?? (string.IsNullOrWhiteSpace(fileNameStem) ? relativePath : fileNameStem);
        return new ParsedDocument(
            relativePath,
            title,
            headings.ToString().Trim(),
            content,
            fileSizeBytes,
            lastWriteUtcTicks,
            contentHash);
    }

    /// <summary>
    /// Returns <see langword="true"/> when <paramref name="candidatePath"/> resolves inside
    /// <paramref name="rootDirectory"/> (safe against sibling-prefix collisions such as
    /// <c>/tmp/app</c> vs. <c>/tmp/app2</c>).
    /// </summary>
    /// <param name="rootDirectory">Base root directory path.</param>
    /// <param name="candidatePath">Candidate file or directory path to test.</param>
    /// <returns><see langword="true"/> if contained within or equal to the root directory.</returns>
    public static bool IsContainedInRoot(string rootDirectory, string candidatePath)
    {
        if (string.IsNullOrWhiteSpace(rootDirectory) || string.IsNullOrWhiteSpace(candidatePath))
        {
            return false;
        }

        string fullRoot;
        string fullCandidate;
        try
        {
            fullRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(rootDirectory));
            fullCandidate = Path.TrimEndingDirectorySeparator(Path.GetFullPath(candidatePath));
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return false;
        }

        var comparison = OperatingSystem.IsWindows()
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;

        if (fullCandidate.Equals(fullRoot, comparison))
        {
            return true;
        }

        var rootWithSep = fullRoot + Path.DirectorySeparatorChar;
        return fullCandidate.StartsWith(rootWithSep, comparison);
    }

    /// <summary>
    /// Validates that a file entry is contained within <paramref name="rootDirectory"/> and,
    /// if it is a symbolic link, that its final target also resolves inside <paramref name="rootDirectory"/>.
    /// </summary>
    /// <param name="rootDirectory">Normalized root directory path.</param>
    /// <param name="info">File metadata to validate.</param>
    /// <returns><see langword="true"/> if safe to read; otherwise <see langword="false"/>.</returns>
    public static bool IsSafeFileInRoot(string rootDirectory, FileInfo info)
    {
        if (!IsContainedInRoot(rootDirectory, info.FullName))
        {
            return false;
        }

        if (info.LinkTarget is null && (info.Attributes & FileAttributes.ReparsePoint) == 0)
        {
            return true;
        }

        try
        {
            var resolved = info.ResolveLinkTarget(returnFinalTarget: true);
            if (resolved is null || !resolved.Exists)
            {
                return false;
            }

            if (IsContainedInRoot(rootDirectory, resolved.FullName))
            {
                return true;
            }

            // Handle cases where rootDirectory itself traverses a symlink (e.g. /var -> /private/var).
            var rootInfo = new DirectoryInfo(rootDirectory);
            var resolvedRoot = rootInfo.ResolveLinkTarget(returnFinalTarget: true);
            return resolvedRoot is not null && IsContainedInRoot(resolvedRoot.FullName, resolved.FullName);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return false;
        }
    }

    /// <summary>
    /// Detects binary files by scanning up to the first 8 KiB for a NUL byte.
    /// </summary>
    /// <param name="bytes">Raw file bytes.</param>
    /// <returns><see langword="true"/> if a NUL byte is found.</returns>
    public static bool IsBinary(ReadOnlySpan<byte> bytes)
    {
        var scanLen = Math.Min(bytes.Length, 8192);
        return bytes[..scanLen].IndexOf((byte)0) >= 0;
    }

    /// <summary>
    /// Normalizes a comma-separated list of extensions into a case-insensitive set with leading dots.
    /// </summary>
    /// <param name="extensions">Extension strings such as <c>.md</c> or <c>cs</c>.</param>
    /// <returns>Normalized extension set.</returns>
    public static HashSet<string> NormalizeExtensions(IEnumerable<string>? extensions)
    {
        if (extensions is null)
        {
            return new HashSet<string>(DefaultExtensions, StringComparer.OrdinalIgnoreCase);
        }

        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var raw in extensions)
        {
            var trimmed = raw.Trim();
            if (trimmed.Length == 0)
            {
                continue;
            }

            set.Add(trimmed.StartsWith('.') ? trimmed : "." + trimmed);
        }

        return set.Count > 0 ? set : new HashSet<string>(DefaultExtensions, StringComparer.OrdinalIgnoreCase);
    }
}

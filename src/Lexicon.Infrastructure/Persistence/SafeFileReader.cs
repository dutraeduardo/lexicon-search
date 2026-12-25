using System.Text;
using Lexicon.Application.Common.Exceptions;
using Lexicon.Application.Common.Models;
using Lexicon.Core.Indexing;

namespace Lexicon.Infrastructure.Persistence;

public static class SafeFileReader
{
    public static string ResolveContainedPath(
        IReadOnlyList<string> allowedRoots,
        string requestedPath,
        out string matchedRoot,
        out string relativePath)
    {
        if (string.IsNullOrWhiteSpace(requestedPath))
        {
            throw new LexiconSecurityException("Document path must not be empty.");
        }

        if (allowedRoots.Count == 0)
        {
            throw new LexiconNotFoundException("No allowed root directory is configured on the server.");
        }

        var trimmed = requestedPath.Trim().Replace('\\', '/');
        if (trimmed.Contains('\0'))
        {
            throw new LexiconSecurityException("Document path contains forbidden null byte.");
        }

        // Check if multi-folder prefixed path like "<folder-index>:<relative>"
        if (allowedRoots.Count > 1 && TryParseMultiRootPrefix(trimmed, allowedRoots, out var rootIdx, out var innerRel))
        {
            var root = Path.GetFullPath(allowedRoots[rootIdx]);
            var full = ValidateAgainstRoot(root, innerRel, out var normalizedRel);
            matchedRoot = root;
            relativePath = trimmed.Split(':', 2)[0] + ":" + normalizedRel;
            return full;
        }

        // Check if an absolute path is explicitly contained in any allowed root.
        if (Path.IsPathFullyQualified(requestedPath.Trim()))
        {
            var absCandidate = Path.GetFullPath(requestedPath.Trim());
            foreach (var rootRaw in allowedRoots)
            {
                var root = Path.GetFullPath(rootRaw);
                if (DocumentParser.IsContainedInRoot(root, absCandidate))
                {
                    var normalizedRel = Path.GetRelativePath(root, absCandidate).Replace('\\', '/');
                    EnsureNotEscapingSymlink(root, absCandidate);
                    matchedRoot = root;
                    relativePath = allowedRoots.Count > 1
                        ? $"{FindRootIndex(allowedRoots, root)}:{normalizedRel}"
                        : normalizedRel;
                    return absCandidate;
                }
            }

            throw new LexiconSecurityException("Requested path escapes server-configured root directories.");
        }

        // Relative path: reject explicit traversal segments early.
        var segments = trimmed.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (segments.Any(s => s == ".."))
        {
            throw new LexiconSecurityException("Path traversal segments ('..') are forbidden.");
        }

        // Try each allowed root.
        foreach (var rootRaw in allowedRoots)
        {
            var root = Path.GetFullPath(rootRaw);
            var combined = Path.GetFullPath(Path.Combine(root, trimmed));
            if (!DocumentParser.IsContainedInRoot(root, combined))
            {
                continue;
            }

            if (File.Exists(combined))
            {
                EnsureNotEscapingSymlink(root, combined);
                matchedRoot = root;
                relativePath = Path.GetRelativePath(root, combined).Replace('\\', '/');
                return combined;
            }
        }

        // Validate against the primary root so traversal throws security error vs missing throws not found.
        var primaryRoot = Path.GetFullPath(allowedRoots[0]);
        var primaryCombined = Path.GetFullPath(Path.Combine(primaryRoot, trimmed));
        if (!DocumentParser.IsContainedInRoot(primaryRoot, primaryCombined))
        {
            throw new LexiconSecurityException("Requested path escapes server-configured root directories.");
        }

        matchedRoot = primaryRoot;
        relativePath = Path.GetRelativePath(primaryRoot, primaryCombined).Replace('\\', '/');
        return primaryCombined;
    }

    public static DocumentPreviewResult ReadPreview(
        IReadOnlyList<string> allowedRoots,
        string requestedPath,
        int maxBytes = 65_536)
    {
        var fullPath = ResolveContainedPath(allowedRoots, requestedPath, out var root, out var relativePath);

        if (!File.Exists(fullPath))
        {
            throw new LexiconNotFoundException($"Document not found: {relativePath}");
        }

        var info = new FileInfo(fullPath);
        if (!DocumentParser.IsSafeFileInRoot(root, info))
        {
            throw new LexiconSecurityException($"Access denied for unsafe or symlinked document: {relativePath}");
        }

        var clampedMax = Math.Clamp(maxBytes, 256, 512_000);
        var bytesToRead = (int)Math.Min(info.Length, clampedMax);
        var buffer = new byte[bytesToRead];
        using (var fs = new FileStream(fullPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
        {
            var offset = 0;
            while (offset < bytesToRead)
            {
                var read = fs.Read(buffer, offset, bytesToRead - offset);
                if (read == 0)
                {
                    break;
                }

                offset += read;
            }

            if (offset < bytesToRead)
            {
                buffer = buffer[..offset];
            }
        }

        if (IsBinary(buffer))
        {
            throw new LexiconSecurityException("Binary files cannot be previewed as text.");
        }

        var content = Encoding.UTF8.GetString(buffer);
        var totalLines = 1;
        foreach (var ch in content)
        {
            if (ch == '\n')
            {
                totalLines++;
            }
        }

        var title = Path.GetFileName(fullPath);
        if (title.EndsWith(".md", StringComparison.OrdinalIgnoreCase) ||
            title.EndsWith(".markdown", StringComparison.OrdinalIgnoreCase))
        {
            using var reader = new StringReader(content);
            string? line;
            while ((line = reader.ReadLine()) is not null)
            {
                var t = line.TrimStart();
                if (t.StartsWith("# ", StringComparison.Ordinal) && t.Length > 2)
                {
                    title = t[2..].Trim();
                    break;
                }
            }
        }

        return new DocumentPreviewResult(
            Path: relativePath,
            FullPath: fullPath,
            Title: title,
            SizeBytes: info.Length,
            TotalLines: totalLines,
            Truncated: info.Length > clampedMax,
            Content: content);
    }

    private static string ValidateAgainstRoot(string root, string innerRelative, out string normalizedRel)
    {
        var segments = innerRelative.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (segments.Any(s => s == ".."))
        {
            throw new LexiconSecurityException("Path traversal segments ('..') are forbidden.");
        }

        var combined = Path.GetFullPath(Path.Combine(root, innerRelative));
        if (!DocumentParser.IsContainedInRoot(root, combined))
        {
            throw new LexiconSecurityException("Requested path escapes configured folder.");
        }

        if (File.Exists(combined))
        {
            EnsureNotEscapingSymlink(root, combined);
        }

        normalizedRel = Path.GetRelativePath(root, combined).Replace('\\', '/');
        return combined;
    }

    private static void EnsureNotEscapingSymlink(string root, string fullPath)
    {
        if (File.Exists(fullPath))
        {
            var info = new FileInfo(fullPath);
            if (!DocumentParser.IsSafeFileInRoot(root, info))
            {
                throw new LexiconSecurityException("Symlink or reparse point escaping root is forbidden.");
            }
        }
    }

    private static bool TryParseMultiRootPrefix(string value, IReadOnlyList<string> roots, out int index, out string inner)
    {
        index = -1;
        inner = string.Empty;
        var colon = value.IndexOf(':');
        if (colon <= 0 || colon >= value.Length - 1)
        {
            return false;
        }

        var prefix = value[..colon];
        if (!int.TryParse(prefix, out var parsed) || parsed < 0 || parsed >= roots.Count)
        {
            return false;
        }

        index = parsed;
        inner = value[(colon + 1)..];
        return true;
    }

    private static int FindRootIndex(IReadOnlyList<string> roots, string fullRoot)
    {
        var cmp = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        for (var i = 0; i < roots.Count; i++)
        {
            if (Path.GetFullPath(roots[i]).Equals(fullRoot, cmp))
            {
                return i;
            }
        }

        return 0;
    }

    private static bool IsBinary(ReadOnlySpan<byte> bytes)
    {
        var checkLen = Math.Min(bytes.Length, 4096);
        for (var i = 0; i < checkLen; i++)
        {
            if (bytes[i] == 0)
            {
                return true;
            }
        }

        return false;
    }
}

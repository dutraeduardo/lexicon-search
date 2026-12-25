using System.Text;

namespace Lexicon.Core.Indexing;

/// <summary>
/// Lightweight non-cryptographic FNV-1a 64-bit hash helper for content change detection
/// and binary index integrity verification.
/// </summary>
public static class HashUtility
{
    private const ulong FnvOffsetBasis = 14695981039346656037UL;
    private const ulong FnvPrime = 1099511628211UL;

    /// <summary>
    /// Computes the FNV-1a 64-bit hash of the given byte span.
    /// </summary>
    /// <param name="data">Input bytes.</param>
    /// <returns>64-bit FNV-1a digest.</returns>
    public static ulong Fnv1a64(ReadOnlySpan<byte> data)
    {
        var hash = FnvOffsetBasis;
        foreach (var b in data)
        {
            hash ^= b;
            hash *= FnvPrime;
        }

        return hash;
    }

    /// <summary>
    /// Computes the FNV-1a 64-bit hash of a UTF-8 string.
    /// </summary>
    /// <param name="text">Input string.</param>
    /// <returns>64-bit FNV-1a digest.</returns>
    public static ulong Fnv1a64(string text) => Fnv1a64(Encoding.UTF8.GetBytes(text));
}

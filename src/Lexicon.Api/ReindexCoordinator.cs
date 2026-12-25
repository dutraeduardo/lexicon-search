namespace Lexicon.Api;

/// <summary>
/// Coordinates mutually exclusive incremental reindex and persistence cycles
/// shared between <see cref="IndexWatchService"/> and <c>POST /api/v1/index</c>.
/// </summary>
public sealed class ReindexCoordinator : IDisposable
{
    private readonly SemaphoreSlim _gate = new(1, 1);

    /// <summary>
    /// Attempts to enter the reindex gate immediately without blocking.
    /// </summary>
    /// <returns><see langword="true"/> if acquired; otherwise <see langword="false"/>.</returns>
    public bool TryEnter() => _gate.Wait(0);

    /// <summary>
    /// Asynchronously waits to enter the reindex gate.
    /// </summary>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>A task that completes when the gate has been acquired.</returns>
    public Task EnterAsync(CancellationToken cancellationToken) => _gate.WaitAsync(cancellationToken);

    /// <summary>
    /// Releases the reindex gate after an acquired cycle completes.
    /// </summary>
    public void Release() => _gate.Release();

    /// <summary>
    /// Releases underlying synchronization resources.
    /// </summary>
    public void Dispose() => _gate.Dispose();
}

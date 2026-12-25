using Lexicon.Application.Abstractions;

namespace Lexicon.Infrastructure.Concurrency;

public sealed class ReindexCoordinator : IReindexCoordinator
{
    private readonly SemaphoreSlim _gate = new(1, 1);

    public bool TryEnter() => _gate.Wait(0);

    public Task EnterAsync(CancellationToken cancellationToken) => _gate.WaitAsync(cancellationToken);

    public void Release() => _gate.Release();

    public void Dispose() => _gate.Dispose();
}

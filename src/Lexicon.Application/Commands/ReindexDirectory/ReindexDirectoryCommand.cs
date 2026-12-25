using FluentValidation;
using Lexicon.Application.Abstractions;
using Lexicon.Application.Common.Exceptions;
using Lexicon.Core.Indexing;
using Lexicon.Core.Storage;
using MediatR;

namespace Lexicon.Application.Commands.ReindexDirectory;

public sealed record ReindexDirectoryCommand(string? RootOverride = null) : IRequest<IncrementalUpdateReport>;

public sealed class ReindexDirectoryCommandValidator : AbstractValidator<ReindexDirectoryCommand>
{
    public ReindexDirectoryCommandValidator()
    {
        When(x => !string.IsNullOrWhiteSpace(x.RootOverride), () =>
        {
            RuleFor(x => x.RootOverride!)
                .MaximumLength(1024)
                .Must(p => !p.Any(char.IsControl))
                .WithMessage("RootOverride must not contain control characters.");
        });
    }
}

public sealed class ReindexDirectoryCommandHandler : IRequestHandler<ReindexDirectoryCommand, IncrementalUpdateReport>
{
    private readonly ISearchIndexPort _indexPort;
    private readonly IWatchedFoldersStore _watchedFolders;
    private readonly IReindexCoordinator _coordinator;

    public ReindexDirectoryCommandHandler(
        ISearchIndexPort indexPort,
        IWatchedFoldersStore watchedFolders,
        IReindexCoordinator coordinator)
    {
        _indexPort = indexPort;
        _watchedFolders = watchedFolders;
        _coordinator = coordinator;
    }

    public async Task<IncrementalUpdateReport> Handle(ReindexDirectoryCommand request, CancellationToken cancellationToken)
    {
        IReadOnlyList<string> folders;
        if (!string.IsNullOrWhiteSpace(request.RootOverride))
        {
            var candidate = Path.GetFullPath(request.RootOverride.Trim());
            var allowedRoots = _indexPort.GetAllowedRoots();
            if (!allowedRoots.Any(root => DocumentParser.IsContainedInRoot(root, candidate)))
            {
                throw new LexiconSecurityException("Requested root path is outside server-configured allowed roots.");
            }

            folders = [candidate];
        }
        else
        {
            folders = _watchedFolders.GetFolders();
            if (folders.Count == 0)
            {
                folders = _indexPort.GetAllowedRoots();
            }
        }

        await _coordinator.EnterAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var report = _indexPort.ReindexConfiguredFolders(folders, cancellationToken);
            _indexPort.PersistIfConfigured();
            return report;
        }
        finally
        {
            _coordinator.Release();
        }
    }
}

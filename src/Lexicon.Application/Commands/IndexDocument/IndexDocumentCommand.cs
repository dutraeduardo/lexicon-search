using FluentValidation;
using Lexicon.Application.Abstractions;
using Lexicon.Application.Common.Models;
using MediatR;

namespace Lexicon.Application.Commands.IndexDocument;

public sealed record IndexDocumentCommand(string Path) : IRequest<IndexDocumentResult>;

public sealed class IndexDocumentCommandValidator : AbstractValidator<IndexDocumentCommand>
{
    public IndexDocumentCommandValidator()
    {
        RuleFor(x => x.Path)
            .NotEmpty()
            .MaximumLength(1024)
            .Must(p => !p.Any(char.IsControl))
            .WithMessage("Document path must not contain control characters.");
    }
}

public sealed class IndexDocumentCommandHandler : IRequestHandler<IndexDocumentCommand, IndexDocumentResult>
{
    private readonly ISearchIndexPort _indexPort;
    private readonly IReindexCoordinator _coordinator;

    public IndexDocumentCommandHandler(ISearchIndexPort indexPort, IReindexCoordinator coordinator)
    {
        _indexPort = indexPort;
        _coordinator = coordinator;
    }

    public async Task<IndexDocumentResult> Handle(IndexDocumentCommand request, CancellationToken cancellationToken)
    {
        await _coordinator.EnterAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var result = _indexPort.IndexFile(request.Path.Trim());
            _indexPort.PersistIfConfigured();
            return result;
        }
        finally
        {
            _coordinator.Release();
        }
    }
}

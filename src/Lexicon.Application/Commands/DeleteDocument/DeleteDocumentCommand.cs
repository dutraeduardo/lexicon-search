using FluentValidation;
using Lexicon.Application.Abstractions;
using Lexicon.Application.Common.Models;
using MediatR;

namespace Lexicon.Application.Commands.DeleteDocument;

public sealed record DeleteDocumentCommand(string Path) : IRequest<DeleteDocumentResult>;

public sealed class DeleteDocumentCommandValidator : AbstractValidator<DeleteDocumentCommand>
{
    public DeleteDocumentCommandValidator()
    {
        RuleFor(x => x.Path)
            .NotEmpty()
            .MaximumLength(1024)
            .Must(p => !p.Any(char.IsControl))
            .WithMessage("Document path must not contain control characters.");
    }
}

public sealed class DeleteDocumentCommandHandler : IRequestHandler<DeleteDocumentCommand, DeleteDocumentResult>
{
    private readonly ISearchIndexPort _indexPort;
    private readonly IReindexCoordinator _coordinator;

    public DeleteDocumentCommandHandler(ISearchIndexPort indexPort, IReindexCoordinator coordinator)
    {
        _indexPort = indexPort;
        _coordinator = coordinator;
    }

    public async Task<DeleteDocumentResult> Handle(DeleteDocumentCommand request, CancellationToken cancellationToken)
    {
        await _coordinator.EnterAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var result = _indexPort.DeleteDocument(request.Path.Trim());
            if (result.Deleted)
            {
                _indexPort.PersistIfConfigured();
            }

            return result;
        }
        finally
        {
            _coordinator.Release();
        }
    }
}

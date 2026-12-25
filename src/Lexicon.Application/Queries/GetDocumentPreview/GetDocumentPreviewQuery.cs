using FluentValidation;
using Lexicon.Application.Abstractions;
using Lexicon.Application.Common.Models;
using MediatR;

namespace Lexicon.Application.Queries.GetDocumentPreview;

public sealed record GetDocumentPreviewQuery(string Path, int MaxBytes = 65_536) : IRequest<DocumentPreviewResult>;

public sealed class GetDocumentPreviewQueryValidator : AbstractValidator<GetDocumentPreviewQuery>
{
    public GetDocumentPreviewQueryValidator()
    {
        RuleFor(x => x.Path)
            .NotEmpty()
            .MaximumLength(1024)
            .Must(p => !p.Any(char.IsControl))
            .WithMessage("Document path must not contain control characters.");

        RuleFor(x => x.MaxBytes)
            .InclusiveBetween(256, 512_000)
            .WithMessage("MaxBytes must be between 256 and 512000.");
    }
}

public sealed class GetDocumentPreviewQueryHandler : IRequestHandler<GetDocumentPreviewQuery, DocumentPreviewResult>
{
    private readonly IDocumentStorePort _documentStore;

    public GetDocumentPreviewQueryHandler(IDocumentStorePort documentStore)
    {
        _documentStore = documentStore;
    }

    public Task<DocumentPreviewResult> Handle(GetDocumentPreviewQuery request, CancellationToken cancellationToken)
    {
        var preview = _documentStore.GetPreview(request.Path.Trim(), request.MaxBytes);
        return Task.FromResult(preview);
    }
}

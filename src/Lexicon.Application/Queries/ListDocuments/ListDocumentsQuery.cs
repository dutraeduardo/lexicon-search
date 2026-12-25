using FluentValidation;
using Lexicon.Application.Abstractions;
using Lexicon.Application.Common.Models;
using MediatR;

namespace Lexicon.Application.Queries.ListDocuments;

public sealed record ListDocumentsQuery(int Limit = 50) : IRequest<DocumentListResult>;

public sealed class ListDocumentsQueryValidator : AbstractValidator<ListDocumentsQuery>
{
    public ListDocumentsQueryValidator()
    {
        RuleFor(x => x.Limit)
            .InclusiveBetween(1, 200)
            .WithMessage("Query parameter 'limit' must be a single integer between 1 and 200.");
    }
}

public sealed class ListDocumentsQueryHandler : IRequestHandler<ListDocumentsQuery, DocumentListResult>
{
    private readonly ISearchIndexPort _indexPort;

    public ListDocumentsQueryHandler(ISearchIndexPort indexPort)
    {
        _indexPort = indexPort;
    }

    public Task<DocumentListResult> Handle(ListDocumentsQuery request, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(_indexPort.ListDocuments(request.Limit));
    }
}

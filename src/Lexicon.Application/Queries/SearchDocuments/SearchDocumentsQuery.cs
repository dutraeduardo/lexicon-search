using FluentValidation;
using Lexicon.Application.Abstractions;
using Lexicon.Application.Common.Models;
using Lexicon.Core.Search;
using MediatR;

namespace Lexicon.Application.Queries.SearchDocuments;

public sealed record SearchDocumentsQuery(
    string Query,
    int Limit = 10,
    SearchMode Mode = SearchMode.Smart,
    IReadOnlyList<string>? Extensions = null) : IRequest<SearchResult>;

public sealed class SearchDocumentsQueryValidator : AbstractValidator<SearchDocumentsQuery>
{
    public SearchDocumentsQueryValidator()
    {
        RuleFor(x => x.Query)
            .NotEmpty()
            .Must(q => q.Trim().Length is >= 1 and <= 256)
            .WithMessage("Query parameter 'q' is required and must be 1..256 characters.")
            .Must(q => !q.Any(char.IsControl))
            .WithMessage("Query parameter 'q' must not contain control characters.");

        RuleFor(x => x.Limit)
            .InclusiveBetween(1, 50)
            .WithMessage("Query parameter 'limit' must be between 1 and 50.");

        RuleFor(x => x.Extensions)
            .Must(exts => exts is null || (exts.Count <= 16 && exts.All(e => !string.IsNullOrWhiteSpace(e) && e.Length <= 24 && !e.Any(char.IsControl))))
            .WithMessage("Query parameter 'ext' contains invalid extension filters.");
    }
}

public sealed class SearchDocumentsQueryHandler : IRequestHandler<SearchDocumentsQuery, SearchResult>
{
    private readonly ISearchIndexPort _indexPort;

    public SearchDocumentsQueryHandler(ISearchIndexPort indexPort)
    {
        _indexPort = indexPort;
    }

    public Task<SearchResult> Handle(SearchDocumentsQuery request, CancellationToken cancellationToken)
    {
        var query = request.Query.Trim();
        var result = _indexPort.Search(query, new SearchOptions
        {
            Limit = request.Limit,
            Smart = request.Mode == SearchMode.Smart,
            Fuzzy = request.Mode == SearchMode.Fuzzy,
            Prefix = request.Mode == SearchMode.Prefix,
            Extensions = request.Extensions
        });

        return Task.FromResult(result);
    }
}

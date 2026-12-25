using FluentValidation;
using Lexicon.Application.Abstractions;
using Lexicon.Application.Common.Models;
using Lexicon.Core.Search;
using MediatR;

namespace Lexicon.Application.Queries.SearchDocuments;

public sealed record SearchDocumentsQuery(
    string Query,
    int Limit = 10,
    SearchMode Mode = SearchMode.Fuzzy) : IRequest<SearchResult>;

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
        if (request.Mode == SearchMode.Prefix)
        {
            var suggestions = _indexPort.Suggest(query, 6);
            if (suggestions.Suggestions.Count > 0)
            {
                var expandedTerms = suggestions.Suggestions
                    .Select(s => s.Term)
                    .ToArray();

                var merged = new Dictionary<string, SearchHit>(StringComparer.Ordinal);
                var totalLatency = suggestions.LatencyMs;

                foreach (var term in expandedTerms)
                {
                    var partial = _indexPort.Search(term, new SearchOptions
                    {
                        Limit = request.Limit,
                        Fuzzy = false
                    });
                    totalLatency += partial.LatencyMs;
                    foreach (var hit in partial.Hits)
                    {
                        if (!merged.TryGetValue(hit.Path, out var existing) || hit.Score > existing.Score)
                        {
                            merged[hit.Path] = hit;
                        }
                    }
                }

                var ordered = merged.Values
                    .OrderByDescending(h => h.Score)
                    .ThenBy(h => h.Path, StringComparer.Ordinal)
                    .Take(request.Limit)
                    .ToArray();

                var corrections = expandedTerms
                    .Where(t => !t.Equals(query, StringComparison.OrdinalIgnoreCase))
                    .Take(3)
                    .Select(t => new FuzzyCorrection(query, t, 0))
                    .ToArray();

                return Task.FromResult(new SearchResult(
                    query,
                    merged.Count,
                    ordered,
                    corrections,
                    expandedTerms[0],
                    Math.Round(totalLatency, 3)));
            }
        }

        var result = _indexPort.Search(query, new SearchOptions
        {
            Limit = request.Limit,
            Fuzzy = request.Mode == SearchMode.Fuzzy
        });

        return Task.FromResult(result);
    }
}

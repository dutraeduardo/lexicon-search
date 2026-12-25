using FluentValidation;
using Lexicon.Application.Abstractions;
using Lexicon.Core.Search;
using MediatR;

namespace Lexicon.Application.Queries.Autocomplete;

public sealed record AutocompleteQuery(string Prefix, int Limit = 8) : IRequest<SuggestResult>;

public sealed class AutocompleteQueryValidator : AbstractValidator<AutocompleteQuery>
{
    public AutocompleteQueryValidator()
    {
        RuleFor(x => x.Prefix)
            .NotEmpty()
            .Must(p => p.Trim().Length is >= 1 and <= 256)
            .WithMessage("Query parameter 'prefix' is required and must be 1..256 characters.")
            .Must(p => !p.Any(char.IsControl))
            .WithMessage("Query parameter 'prefix' must not contain control characters.");

        RuleFor(x => x.Limit)
            .InclusiveBetween(1, 50)
            .WithMessage("Query parameter 'limit' must be between 1 and 50.");
    }
}

public sealed class AutocompleteQueryHandler : IRequestHandler<AutocompleteQuery, SuggestResult>
{
    private readonly ISearchIndexPort _indexPort;

    public AutocompleteQueryHandler(ISearchIndexPort indexPort)
    {
        _indexPort = indexPort;
    }

    public Task<SuggestResult> Handle(AutocompleteQuery request, CancellationToken cancellationToken)
    {
        var result = _indexPort.Suggest(request.Prefix.Trim(), request.Limit);
        return Task.FromResult(result);
    }
}

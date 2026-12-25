using Lexicon.Application.Abstractions;
using Lexicon.Application.Common.Models;
using MediatR;

namespace Lexicon.Application.Queries.GetIndexStats;

public sealed record GetIndexStatsQuery : IRequest<IndexStatsSnapshot>;

public sealed class GetIndexStatsQueryHandler : IRequestHandler<GetIndexStatsQuery, IndexStatsSnapshot>
{
    private readonly ISearchIndexPort _indexPort;
    private readonly IWatchedFoldersStore _watchedFolders;

    public GetIndexStatsQueryHandler(ISearchIndexPort indexPort, IWatchedFoldersStore watchedFolders)
    {
        _indexPort = indexPort;
        _watchedFolders = watchedFolders;
    }

    public Task<IndexStatsSnapshot> Handle(GetIndexStatsQuery request, CancellationToken cancellationToken)
    {
        var status = _watchedFolders.GetStatus();
        var stats = _indexPort.GetStats(status);
        return Task.FromResult(stats);
    }
}

using System.Diagnostics;
using MediatR;
using Microsoft.Extensions.Logging;

namespace Lexicon.Application.Common.Behaviors;

public sealed class LoggingBehavior<TRequest, TResponse> : IPipelineBehavior<TRequest, TResponse>
    where TRequest : notnull
{
    private readonly ILogger<LoggingBehavior<TRequest, TResponse>> _logger;

    public LoggingBehavior(ILogger<LoggingBehavior<TRequest, TResponse>> logger)
    {
        _logger = logger;
    }

    public async Task<TResponse> Handle(
        TRequest request,
        RequestHandlerDelegate<TResponse> next,
        CancellationToken cancellationToken)
    {
        var requestName = typeof(TRequest).Name;
        var startTs = Stopwatch.GetTimestamp();

        try
        {
            var response = await next().ConfigureAwait(false);
            var elapsedMs = Stopwatch.GetElapsedTime(startTs).TotalMilliseconds;
            _logger.LogDebug("Handled {RequestName} in {ElapsedMs:F2} ms", requestName, elapsedMs);
            return response;
        }
        catch (Exception ex)
        {
            var elapsedMs = Stopwatch.GetElapsedTime(startTs).TotalMilliseconds;
            _logger.LogWarning(ex, "Request {RequestName} failed after {ElapsedMs:F2} ms", requestName, elapsedMs);
            throw;
        }
    }
}

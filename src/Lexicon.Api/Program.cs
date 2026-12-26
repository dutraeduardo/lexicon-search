using System.Text.Json;
using System.Threading.RateLimiting;
using FluentValidation;
using Lexicon.Api;
using Lexicon.Application;
using Lexicon.Application.Commands.DeleteDocument;
using Lexicon.Application.Commands.IndexDocument;
using Lexicon.Application.Commands.ReindexDirectory;
using Lexicon.Application.Commands.UpdateWatchedFolders;
using Lexicon.Application.Common.Exceptions;
using Lexicon.Application.Common.Models;
using Lexicon.Application.Queries.Autocomplete;
using Lexicon.Application.Queries.GetDocumentPreview;
using Lexicon.Application.Queries.GetIndexStats;
using Lexicon.Application.Queries.ListDocuments;
using Lexicon.Application.Queries.SearchDocuments;
using Lexicon.Infrastructure;
using Lexicon.Infrastructure.Options;
using MediatR;
using Microsoft.AspNetCore.RateLimiting;

var builder = WebApplication.CreateBuilder(args);

builder.Services.ConfigureHttpJsonOptions(options =>
{
    options.SerializerOptions.PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower;
});

var apiOptions = new LexiconApiOptions();
builder.Configuration.GetSection(LexiconApiOptions.SectionName).Bind(apiOptions);

var envRoot = Environment.GetEnvironmentVariable("LEXICON_ROOT_PATH");
if (!string.IsNullOrWhiteSpace(envRoot))
{
    apiOptions.RootPath = envRoot;
}

var envIndex = Environment.GetEnvironmentVariable("LEXICON_INDEX_PATH");
if (!string.IsNullOrWhiteSpace(envIndex))
{
    apiOptions.IndexPath = envIndex;
}

var envExt = Environment.GetEnvironmentVariable("LEXICON_EXTENSIONS");
if (!string.IsNullOrWhiteSpace(envExt))
{
    apiOptions.Extensions = envExt.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
}

var envWatch = Environment.GetEnvironmentVariable("LEXICON_WATCH");
if (!string.IsNullOrWhiteSpace(envWatch) && bool.TryParse(envWatch, out var watchFlag))
{
    apiOptions.Watch = watchFlag;
}

var envDebounce = Environment.GetEnvironmentVariable("LEXICON_WATCH_DEBOUNCE_MS");
if (!string.IsNullOrWhiteSpace(envDebounce) && int.TryParse(envDebounce, out var debounceMs))
{
    apiOptions.WatchDebounceMs = Math.Clamp(debounceMs, 50, 10_000);
}

var envRateLimit = Environment.GetEnvironmentVariable("LEXICON_RATE_LIMIT_PER_MIN");
if (!string.IsNullOrWhiteSpace(envRateLimit) && int.TryParse(envRateLimit, out var rateLimitPerMin))
{
    apiOptions.RateLimitPerMinute = Math.Clamp(rateLimitPerMin, 30, 10_000);
}

foreach (var arg in args)
{
    if (arg.Equals("--watch", StringComparison.OrdinalIgnoreCase))
    {
        apiOptions.Watch = true;
    }
    else if (arg.StartsWith("--watch=", StringComparison.OrdinalIgnoreCase) &&
             bool.TryParse(arg["--watch=".Length..], out var cliWatch))
    {
        apiOptions.Watch = cliWatch;
    }
}

// Keep RootPath normalized before wiring Clean Architecture layers.
apiOptions.RootPath = string.IsNullOrWhiteSpace(apiOptions.RootPath)
    ? string.Empty
    : Path.GetFullPath(apiOptions.RootPath);

var permitLimit = Math.Clamp(apiOptions.RateLimitPerMinute, 30, 10_000);

builder.Services.AddLexiconApplication();
builder.Services.AddLexiconInfrastructure(apiOptions);

builder.Services.AddRateLimiter(options =>
{
    options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    options.OnRejected = async (context, cancellationToken) =>
    {
        context.HttpContext.Response.ContentType = "application/json; charset=utf-8";
        await context.HttpContext.Response.WriteAsJsonAsync(new
        {
            schema_version = 1,
            error = "Rate limit exceeded. Please retry shortly."
        }, cancellationToken);
    };

    options.AddPolicy("api", httpContext =>
        RateLimitPartition.GetFixedWindowLimiter(
            partitionKey: httpContext.Connection.RemoteIpAddress?.ToString() ?? "local",
            factory: _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = permitLimit,
                Window = TimeSpan.FromMinutes(1),
                QueueLimit = 0,
                AutoReplenishment = true
            }));
});

var app = builder.Build();

// Security hardening headers on every response.
app.Use(async (context, next) =>
{
    var headers = context.Response.Headers;
    headers["X-Content-Type-Options"] = "nosniff";
    headers["Referrer-Policy"] = "no-referrer";
    headers["X-Frame-Options"] = "DENY";
    headers["Permissions-Policy"] = "camera=(), microphone=(), geolocation=(), interest-cohort=()";
    headers["Cross-Origin-Opener-Policy"] = "same-origin";
    headers["Cross-Origin-Resource-Policy"] = "same-origin";
    headers["Content-Security-Policy"] = PlaygroundHtml.ContentSecurityPolicy;
    if (context.Request.Path.StartsWithSegments("/api"))
    {
        headers["Cache-Control"] = "no-store";
    }

    await next();
});

// Global exception handling middleware translating CQRS/domain exceptions cleanly.
app.Use(async (context, next) =>
{
    try
    {
        await next();
    }
    catch (ValidationException ex)
    {
        context.Response.StatusCode = StatusCodes.Status400BadRequest;
        await context.Response.WriteAsJsonAsync(new
        {
            schema_version = 1,
            error = ex.Errors.FirstOrDefault()?.ErrorMessage ?? "Validation failed.",
            details = ex.Errors.Select(e => new { field = e.PropertyName, message = e.ErrorMessage })
        });
    }
    catch (LexiconSecurityException ex)
    {
        context.Response.StatusCode = StatusCodes.Status403Forbidden;
        await context.Response.WriteAsJsonAsync(new
        {
            schema_version = 1,
            error = ex.Message
        });
    }
    catch (LexiconNotFoundException ex)
    {
        context.Response.StatusCode = StatusCodes.Status404NotFound;
        await context.Response.WriteAsJsonAsync(new
        {
            schema_version = 1,
            error = ex.Message
        });
    }
    catch (OperationCanceledException) when (context.RequestAborted.IsCancellationRequested)
    {
        context.Response.StatusCode = 499;
    }
    catch (Exception ex)
    {
        var logger = context.RequestServices.GetRequiredService<ILogger<Program>>();
        logger.LogError(ex, "Unhandled exception while processing {Method} {Path}", context.Request.Method, context.Request.Path);
        if (!context.Response.HasStarted)
        {
            context.Response.StatusCode = StatusCodes.Status500InternalServerError;
            await context.Response.WriteAsJsonAsync(new
            {
                schema_version = 1,
                error = "An unexpected internal error occurred."
            });
        }
    }
});

app.UseRateLimiter();

app.MapGet("/", () => Results.Content(PlaygroundHtml.Page, "text/html; charset=utf-8"));

app.MapGet("/health", async (ISender sender, CancellationToken ct) =>
{
    var stats = await sender.Send(new GetIndexStatsQuery(), ct);
    return Results.Ok(new
    {
        schema_version = 1,
        status = "ok",
        version = "1.2.0",
        documents = stats.TotalDocuments,
        unique_terms = stats.UniqueTerms
    });
});

app.MapGet("/openapi.json", () => Results.Ok(OpenApiSpec.Build()));

var api = app.MapGroup("/api/v1").RequireRateLimiting("api");

api.MapGet("/search", async (HttpRequest request, ISender sender, CancellationToken ct) =>
{
    if (!TryReadSingleQueryParam(request, "q", out var qRaw))
    {
        return BadRequest("Query parameter 'q' must be provided at most once.");
    }

    if (!TryReadSingleQueryParam(request, "limit", out var limitRaw) ||
        !TryParseLimit(limitRaw, defaultValue: 10, out var limit))
    {
        return BadRequest("Query parameter 'limit' must be a single integer between 1 and 50.");
    }

    var fuzzy = true;
    if (!TryReadSingleQueryParam(request, "fuzzy", out var fuzzyRaw) ||
        (!string.IsNullOrWhiteSpace(fuzzyRaw) && !bool.TryParse(fuzzyRaw, out fuzzy)))
    {
        return BadRequest("Query parameter 'fuzzy' must be a single 'true' or 'false' value.");
    }

    var hasExplicitFuzzy = !string.IsNullOrWhiteSpace(fuzzyRaw);
    if (!TryReadSingleQueryParam(request, "mode", out var modeRaw))
    {
        return BadRequest("Query parameter 'mode' must be provided at most once.");
    }

    if (!TryReadSingleQueryParam(request, "ext", out var extRaw) ||
        !TryParseExtensions(extRaw, out var extensions))
    {
        return BadRequest("Query parameter 'ext' must be a single comma-separated list of extensions.");
    }

    SearchMode mode;
    if (string.IsNullOrWhiteSpace(modeRaw))
    {
        mode = hasExplicitFuzzy
            ? (fuzzy ? SearchMode.Fuzzy : SearchMode.Exact)
            : SearchMode.Smart;
    }
    else if (!TryParseMode(modeRaw, out mode))
    {
        return BadRequest("Query parameter 'mode' must be one of: smart, exact, fuzzy, prefix.");
    }

    var result = await sender.Send(new SearchDocumentsQuery(qRaw, limit, mode, extensions), ct);
    return Results.Ok(new
    {
        schema_version = 1,
        query = result.Query,
        mode = mode.ToString().ToLowerInvariant(),
        total_hits = result.TotalHits,
        did_you_mean = result.DidYouMean,
        corrections = result.Corrections,
        latency_ms = result.LatencyMs,
        hits = result.Hits
    });
});

api.MapGet("/suggest", async (HttpRequest request, ISender sender, CancellationToken ct) =>
{
    if (!TryReadSingleQueryParam(request, "prefix", out var prefixRaw))
    {
        return BadRequest("Query parameter 'prefix' must be provided at most once.");
    }

    if (!TryReadSingleQueryParam(request, "limit", out var limitRaw) ||
        !TryParseLimit(limitRaw, defaultValue: 8, out var limit))
    {
        return BadRequest("Query parameter 'limit' must be a single integer between 1 and 50.");
    }

    var result = await sender.Send(new AutocompleteQuery(prefixRaw, limit), ct);
    return Results.Ok(new
    {
        schema_version = 1,
        prefix = result.Prefix,
        latency_ms = result.LatencyMs,
        suggestions = result.Suggestions
    });
});

api.MapGet("/stats", async (ISender sender, CancellationToken ct) =>
{
    var stats = await sender.Send(new GetIndexStatsQuery(), ct);
    return Results.Ok(new
    {
        schema_version = 1,
        total_documents = stats.TotalDocuments,
        unique_terms = stats.UniqueTerms,
        avg_title_length = stats.AvgTitleLength,
        avg_heading_length = stats.AvgHeadingLength,
        avg_body_length = stats.AvgBodyLength,
        total_bytes_indexed = stats.TotalBytesIndexed,
        last_indexed_utc = stats.LastIndexedUtc,
        rss_mb = stats.RssMb,
        root_path = stats.RootPath,
        watcher = new
        {
            enabled = stats.Watcher.Enabled,
            running = stats.Watcher.Running,
            reindex_runs = stats.Watcher.ReindexRuns,
            debounce_ms = stats.Watcher.DebounceMs,
            watched_folders = stats.Watcher.WatchedFolders,
            last_reindex_utc = stats.Watcher.LastReindexUtc,
            last_latency_ms = stats.Watcher.LastLatencyMs
        }
    });
});

api.MapPost("/index", async (ISender sender, CancellationToken ct) =>
{
    var report = await sender.Send(new ReindexDirectoryCommand(), ct);
    return Results.Ok(new
    {
        schema_version = 1,
        added = report.Added,
        updated = report.Updated,
        removed = report.Removed,
        unchanged = report.Unchanged,
        skipped = report.Skipped,
        total_documents = report.TotalDocuments,
        unique_terms = report.UniqueTerms,
        elapsed_ms = report.ElapsedMs
    });
});

api.MapGet("/documents", async (HttpRequest request, ISender sender, CancellationToken ct) =>
{
    if (!TryReadSingleQueryParam(request, "limit", out var limitRaw) ||
        !TryParseBoundedInt(limitRaw, defaultValue: 50, min: 1, max: 200, out var limit))
    {
        return BadRequest("Query parameter 'limit' must be a single integer between 1 and 200.");
    }

    var result = await sender.Send(new ListDocumentsQuery(limit), ct);
    return Results.Ok(new
    {
        schema_version = 1,
        total_documents = result.TotalDocuments,
        documents = result.Documents
    });
});

api.MapPost("/documents", async (DocumentPathRequest body, ISender sender, CancellationToken ct) =>
{
    var result = await sender.Send(new IndexDocumentCommand(body.Path ?? string.Empty), ct);
    return Results.Ok(new
    {
        schema_version = 1,
        path = result.Path,
        added = result.Added,
        total_documents = result.TotalDocuments,
        unique_terms = result.UniqueTerms
    });
});

api.MapDelete("/documents", async (HttpRequest request, ISender sender, CancellationToken ct) =>
{
    if (!TryReadSingleQueryParam(request, "path", out var pathRaw))
    {
        return BadRequest("Query parameter 'path' must be provided at most once.");
    }

    var result = await sender.Send(new DeleteDocumentCommand(pathRaw), ct);
    return Results.Ok(new
    {
        schema_version = 1,
        path = result.Path,
        deleted = result.Deleted,
        total_documents = result.TotalDocuments,
        unique_terms = result.UniqueTerms
    });
});

api.MapGet("/documents/preview", async (HttpRequest request, ISender sender, CancellationToken ct) =>
{
    if (!TryReadSingleQueryParam(request, "path", out var pathRaw))
    {
        return BadRequest("Query parameter 'path' must be provided at most once.");
    }

    var maxBytes = 65_536;
    if (!TryReadSingleQueryParam(request, "max_bytes", out var maxBytesRaw) ||
        (!string.IsNullOrWhiteSpace(maxBytesRaw) && (!int.TryParse(maxBytesRaw, out maxBytes) || maxBytes < 256 || maxBytes > 512_000)))
    {
        return BadRequest("Query parameter 'max_bytes' must be an integer between 256 and 512000.");
    }

    var preview = await sender.Send(new GetDocumentPreviewQuery(pathRaw, maxBytes), ct);
    return Results.Ok(new
    {
        schema_version = 1,
        path = preview.Path,
        full_path = preview.FullPath,
        title = preview.Title,
        size_bytes = preview.SizeBytes,
        total_lines = preview.TotalLines,
        truncated = preview.Truncated,
        content = preview.Content
    });
});

api.MapGet("/folders", async (ISender sender, CancellationToken ct) =>
{
    var stats = await sender.Send(new GetIndexStatsQuery(), ct);
    return Results.Ok(new
    {
        schema_version = 1,
        watched_folders = stats.Watcher.WatchedFolders,
        watcher_enabled = stats.Watcher.Enabled,
        watcher_running = stats.Watcher.Running,
        reindex_runs = stats.Watcher.ReindexRuns
    });
});

api.MapPut("/folders", async (UpdateFoldersRequest body, ISender sender, CancellationToken ct) =>
{
    var snapshot = await sender.Send(new UpdateWatchedFoldersCommand(body.Folders ?? []), ct);
    return Results.Ok(new
    {
        schema_version = 1,
        watched_folders = snapshot.WatchedFolders,
        watcher_active = snapshot.WatcherActive,
        reindex_runs = snapshot.ReindexRuns
    });
});

app.Run();

static IResult BadRequest(string message) =>
    Results.BadRequest(new { schema_version = 1, error = message });

static bool TryReadSingleQueryParam(HttpRequest request, string key, out string value)
{
    var values = request.Query[key];
    if (values.Count > 1)
    {
        value = string.Empty;
        return false;
    }

    value = values.Count == 1 ? (values[0] ?? string.Empty) : string.Empty;
    return true;
}

static bool TryParseLimit(string raw, int defaultValue, out int limit) =>
    TryParseBoundedInt(raw, defaultValue, min: 1, max: 50, out limit);

static bool TryParseBoundedInt(string raw, int defaultValue, int min, int max, out int value)
{
    if (string.IsNullOrWhiteSpace(raw))
    {
        value = defaultValue;
        return true;
    }

    if (int.TryParse(raw, out var parsed) && parsed >= min && parsed <= max)
    {
        value = parsed;
        return true;
    }

    value = 0;
    return false;
}

static bool TryParseMode(string raw, out SearchMode mode)
{
    switch (raw.Trim().ToLowerInvariant())
    {
        case "smart":
        case "inteligente":
            mode = SearchMode.Smart;
            return true;
        case "exact":
            mode = SearchMode.Exact;
            return true;
        case "fuzzy":
            mode = SearchMode.Fuzzy;
            return true;
        case "prefix":
        case "trie":
            mode = SearchMode.Prefix;
            return true;
        default:
            mode = SearchMode.Smart;
            return false;
    }
}

static bool TryParseExtensions(string raw, out IReadOnlyList<string>? extensions)
{
    extensions = null;
    if (string.IsNullOrWhiteSpace(raw))
    {
        return true;
    }

    if (raw.Length > 128 || raw.Any(char.IsControl))
    {
        return false;
    }

    var parts = raw.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
    if (parts.Length is 0 or > 16)
    {
        return false;
    }

    var list = new List<string>(parts.Length);
    foreach (var part in parts)
    {
        var clean = part.TrimStart('.');
        if (clean.Length is 0 or > 16 || !clean.All(char.IsLetterOrDigit))
        {
            return false;
        }

        list.Add("." + clean.ToLowerInvariant());
    }

    extensions = list;
    return true;
}

internal sealed record DocumentPathRequest(string? Path);

internal sealed record UpdateFoldersRequest(IReadOnlyList<string>? Folders);

/// <summary>
/// Exposed entry-point marker class for ASP.NET Core integration testing.
/// </summary>
public partial class Program
{
}

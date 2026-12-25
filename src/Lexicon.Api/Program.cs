using System.Diagnostics;
using System.Text.Json;
using Lexicon.Api;
using Lexicon.Core.Indexing;
using Lexicon.Core.Search;
using Lexicon.Core.Storage;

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

var configuredRoot = string.IsNullOrWhiteSpace(apiOptions.RootPath)
    ? string.Empty
    : Path.GetFullPath(apiOptions.RootPath);

var configuredIndexPath = string.IsNullOrWhiteSpace(apiOptions.IndexPath)
    ? string.Empty
    : Path.GetFullPath(apiOptions.IndexPath);

apiOptions.RootPath = configuredRoot;
apiOptions.IndexPath = configuredIndexPath;

InvertedIndex initialIndex;
if (!string.IsNullOrEmpty(configuredIndexPath) && File.Exists(configuredIndexPath))
{
    initialIndex = IndexSerializer.Load(configuredIndexPath);
}
else
{
    initialIndex = new InvertedIndex();
    if (!string.IsNullOrEmpty(configuredRoot) && Directory.Exists(configuredRoot))
    {
        var extFilter = apiOptions.Extensions.Length > 0 ? apiOptions.Extensions : null;
        IncrementalIndexer.IndexDirectory(initialIndex, configuredRoot, extFilter);
        if (!string.IsNullOrEmpty(configuredIndexPath))
        {
            IndexSerializer.Save(initialIndex, configuredIndexPath);
        }
    }
}

builder.Services.AddSingleton(apiOptions);
builder.Services.AddSingleton(new SearchEngine(initialIndex));
builder.Services.AddHostedService<IndexWatchService>();

var app = builder.Build();

// Security hardening headers on every response.
app.Use(async (context, next) =>
{
    context.Response.Headers["X-Content-Type-Options"] = "nosniff";
    context.Response.Headers["Referrer-Policy"] = "no-referrer";
    await next();
});

app.MapGet("/", () => Results.Content(PlaygroundHtml.Page, "text/html; charset=utf-8"));

app.MapGet("/health", (SearchEngine engine) =>
{
    var stats = engine.Index.GetStats();
    return Results.Ok(new
    {
        schema_version = 1,
        status = "ok",
        documents = stats.TotalDocuments,
        unique_terms = stats.UniqueTerms
    });
});

app.MapGet("/openapi.json", () => Results.Ok(OpenApiSpec.Build()));

app.MapGet("/api/v1/search", (HttpRequest request, SearchEngine engine) =>
{
    var q = request.Query["q"].ToString().Trim();
    if (q.Length == 0 || q.Length > 256)
    {
        return Results.BadRequest(new
        {
            schema_version = 1,
            error = "Query parameter 'q' is required and must be between 1 and 256 characters."
        });
    }

    if (!TryParseLimit(request.Query["limit"].ToString(), defaultValue: 10, out var limit))
    {
        return Results.BadRequest(new
        {
            schema_version = 1,
            error = "Query parameter 'limit' must be an integer between 1 and 50."
        });
    }

    var fuzzy = true;
    var fuzzyRaw = request.Query["fuzzy"].ToString();
    if (!string.IsNullOrWhiteSpace(fuzzyRaw) && !bool.TryParse(fuzzyRaw, out fuzzy))
    {
        return Results.BadRequest(new
        {
            schema_version = 1,
            error = "Query parameter 'fuzzy' must be 'true' or 'false'."
        });
    }

    var result = engine.Search(q, new SearchOptions
    {
        Limit = limit,
        Fuzzy = fuzzy
    });

    return Results.Ok(new
    {
        schema_version = 1,
        query = result.Query,
        total_hits = result.TotalHits,
        did_you_mean = result.DidYouMean,
        corrections = result.Corrections,
        latency_ms = result.LatencyMs,
        hits = result.Hits
    });
});

app.MapGet("/api/v1/suggest", (HttpRequest request, SearchEngine engine) =>
{
    var prefix = request.Query["prefix"].ToString().Trim();
    if (prefix.Length == 0 || prefix.Length > 256)
    {
        return Results.BadRequest(new
        {
            schema_version = 1,
            error = "Query parameter 'prefix' is required and must be between 1 and 256 characters."
        });
    }

    if (!TryParseLimit(request.Query["limit"].ToString(), defaultValue: 8, out var limit))
    {
        return Results.BadRequest(new
        {
            schema_version = 1,
            error = "Query parameter 'limit' must be an integer between 1 and 50."
        });
    }

    var result = engine.Suggest(prefix, limit);
    return Results.Ok(new
    {
        schema_version = 1,
        prefix = result.Prefix,
        latency_ms = result.LatencyMs,
        suggestions = result.Suggestions
    });
});

app.MapGet("/api/v1/stats", (SearchEngine engine) =>
{
    var stats = engine.Index.GetStats();
    var rssMb = Math.Round(Process.GetCurrentProcess().WorkingSet64 / (1024.0 * 1024.0), 2);
    return Results.Ok(new
    {
        schema_version = 1,
        total_documents = stats.TotalDocuments,
        unique_terms = stats.UniqueTerms,
        avg_title_length = Math.Round(stats.AvgTitleLength, 3),
        avg_heading_length = Math.Round(stats.AvgHeadingLength, 3),
        avg_body_length = Math.Round(stats.AvgBodyLength, 3),
        total_bytes_indexed = stats.TotalBytesIndexed,
        last_indexed_utc = stats.LastIndexedUtc,
        rss_mb = rssMb
    });
});

app.MapPost("/api/v1/index", (SearchEngine engine, LexiconApiOptions opts) =>
{
    // Strict security boundary: only index the server-configured RootPath.
    var root = string.IsNullOrWhiteSpace(opts.RootPath)
        ? configuredRoot
        : Path.GetFullPath(opts.RootPath);

    if (string.IsNullOrEmpty(root) || !Directory.Exists(root))
    {
        return Results.BadRequest(new
        {
            schema_version = 1,
            error = "Server RootPath is not configured or does not exist."
        });
    }

    var extFilter = opts.Extensions.Length > 0 ? opts.Extensions : null;
    var report = IncrementalIndexer.IndexDirectory(engine.Index, root, extFilter);

    var indexPath = string.IsNullOrWhiteSpace(opts.IndexPath)
        ? configuredIndexPath
        : Path.GetFullPath(opts.IndexPath);

    if (!string.IsNullOrEmpty(indexPath))
    {
        IndexSerializer.Save(engine.Index, indexPath);
    }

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

app.Run();

static bool TryParseLimit(string raw, int defaultValue, out int limit)
{
    if (string.IsNullOrWhiteSpace(raw))
    {
        limit = defaultValue;
        return true;
    }

    if (int.TryParse(raw, out var parsed) && parsed >= 1 && parsed <= 50)
    {
        limit = parsed;
        return true;
    }

    limit = 0;
    return false;
}

/// <summary>
/// Exposed entry-point marker class for ASP.NET Core integration testing.
/// </summary>
public partial class Program
{
}

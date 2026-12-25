namespace Lexicon.Api;

/// <summary>
/// Serves a clean OpenAPI 3.1 document without requiring external NuGet dependencies.
/// </summary>
public static class OpenApiSpec
{
    /// <summary>
    /// Returns the structured OpenAPI 3.1 specification object for serialization as JSON.
    /// </summary>
    /// <returns>Anonymous object graph matching the OpenAPI 3.1 JSON schema.</returns>
    public static object Build() => new
    {
        openapi = "3.1.0",
        info = new
        {
            title = "Lexicon Search API",
            version = "0.2.1",
            description = "Local full-text search engine REST API backed by an inverted index, Okapi BM25F, exact phrase search, inline ext:/path:/-term filters, prefix Trie, Damerau-Levenshtein fuzzy matcher, and optional FileSystemWatcher auto-reindexing in pure C# .NET 9."
        },
        paths = new Dictionary<string, object>
        {
            ["/"] = new
            {
                get = new
                {
                    summary = "Self-contained HTML Search Playground",
                    responses = new { _200 = new { description = "Minimalist local search playground page" } }
                }
            },
            ["/health"] = new
            {
                get = new
                {
                    summary = "Health check",
                    responses = new { _200 = new { description = "Service is healthy" } }
                }
            },
            ["/api/v1/search"] = new
            {
                get = new
                {
                    summary = "Full-text BM25F search with exact phrases (\"...\"), ext:/path:/-term filters, and optional fuzzy expansion",
                    parameters = new object[]
                    {
                        new { name = "q", @in = "query", required = true, schema = new { type = "string", minLength = 1, maxLength = 256 } },
                        new { name = "limit", @in = "query", required = false, schema = new { type = "integer", minimum = 1, maximum = 50, @default = 10 } },
                        new { name = "fuzzy", @in = "query", required = false, schema = new { type = "boolean", @default = true } }
                    },
                    responses = new
                    {
                        _200 = new { description = "Ranked search hits" },
                        _400 = new { description = "Invalid query parameter" }
                    }
                }
            },
            ["/api/v1/suggest"] = new
            {
                get = new
                {
                    summary = "Trie prefix autocomplete",
                    parameters = new object[]
                    {
                        new { name = "prefix", @in = "query", required = true, schema = new { type = "string", minLength = 1, maxLength = 256 } },
                        new { name = "limit", @in = "query", required = false, schema = new { type = "integer", minimum = 1, maximum = 50, @default = 8 } }
                    },
                    responses = new
                    {
                        _200 = new { description = "Ordered term suggestions" },
                        _400 = new { description = "Invalid prefix or limit parameter" }
                    }
                }
            },
            ["/api/v1/stats"] = new
            {
                get = new
                {
                    summary = "Index and process memory statistics",
                    responses = new { _200 = new { description = "Current index stats and RSS in MB" } }
                }
            },
            ["/api/v1/index"] = new
            {
                post = new
                {
                    summary = "Trigger incremental reindex strictly inside server-configured RootPath",
                    responses = new
                    {
                        _200 = new { description = "Incremental indexing report" },
                        _400 = new { description = "RootPath is not configured on the server" }
                    }
                }
            }
        }
    };
}

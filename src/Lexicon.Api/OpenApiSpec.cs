namespace Lexicon.Api;

/// <summary>
/// Serves a clean OpenAPI 3.1 document without requiring external NuGet dependencies.
/// </summary>
public static class OpenApiSpec
{
    /// <summary>
    /// Returns the structured OpenAPI 3.1 specification object for serialization as JSON.
    /// </summary>
    public static object Build() => new
    {
        openapi = "3.1.0",
        info = new
        {
            title = "Lexicon Search API",
            version = "1.2.0",
            description = "Local full-text search engine REST API built with Clean Architecture, CQRS + MediatR, inverted index, Okapi BM25F, exact phrases, inline ext:/path:/-term filters, prefix Trie, Damerau-Levenshtein fuzzy matcher, real-time watcher, rate limiting, and anti-path-traversal protection in .NET 9."
        },
        paths = new Dictionary<string, object>
        {
            ["/"] = new
            {
                get = new
                {
                    summary = "Self-contained HTML Search Playground (legacy compatibility)",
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
                    summary = "Full-text BM25F search (smart default, plus exact, fuzzy, and prefix modes)",
                    parameters = new object[]
                    {
                        new { name = "q", @in = "query", required = true, schema = new { type = "string", minLength = 1, maxLength = 256 } },
                        new { name = "limit", @in = "query", required = false, schema = new { type = "integer", minimum = 1, maximum = 50, @default = 10 } },
                        new { name = "fuzzy", @in = "query", required = false, schema = new { type = "boolean", @default = true } },
                        new { name = "mode", @in = "query", required = false, schema = new { type = "string", @enum = new[] { "smart", "exact", "fuzzy", "prefix" }, @default = "smart" } },
                        new { name = "ext", @in = "query", required = false, schema = new { type = "string", description = "Optional comma-separated file extensions (e.g. cs,rs,ts,py)" } }
                    },
                    responses = new
                    {
                        _200 = new { description = "Ranked search hits" },
                        _400 = new { description = "Invalid query parameter" },
                        _429 = new { description = "Rate limit exceeded" }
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
                    summary = "Index, memory, and FileSystemWatcher status statistics",
                    responses = new { _200 = new { description = "Current index stats, RSS in MB, and watcher status" } }
                }
            },
            ["/api/v1/index"] = new
            {
                post = new
                {
                    summary = "Trigger incremental reindex strictly inside server-configured RootPath / watched folders",
                    responses = new
                    {
                        _200 = new { description = "Incremental indexing report" },
                        _400 = new { description = "Invalid request" },
                        _404 = new { description = "RootPath is not configured or does not exist" }
                    }
                }
            },
            ["/api/v1/documents"] = new
            {
                get = new
                {
                    summary = "List recently modified indexed documents",
                    parameters = new object[]
                    {
                        new { name = "limit", @in = "query", required = false, schema = new { type = "integer", minimum = 1, maximum = 200, @default = 50 } }
                    },
                    responses = new
                    {
                        _200 = new { description = "List of indexed documents" },
                        _400 = new { description = "Invalid limit parameter" }
                    }
                },
                post = new
                {
                    summary = "Index or re-index a single document within configured roots",
                    responses = new
                    {
                        _200 = new { description = "Document indexed" },
                        _400 = new { description = "Invalid path" },
                        _403 = new { description = "Path traversal or forbidden file" },
                        _404 = new { description = "Document not found" }
                    }
                },
                delete = new
                {
                    summary = "Remove a document from the index",
                    parameters = new object[]
                    {
                        new { name = "path", @in = "query", required = true, schema = new { type = "string" } }
                    },
                    responses = new
                    {
                        _200 = new { description = "Document deletion result" },
                        _400 = new { description = "Invalid path" },
                        _403 = new { description = "Path traversal rejected" }
                    }
                }
            },
            ["/api/v1/documents/preview"] = new
            {
                get = new
                {
                    summary = "Safely read a UTF-8 text preview of an indexed document",
                    parameters = new object[]
                    {
                        new { name = "path", @in = "query", required = true, schema = new { type = "string" } },
                        new { name = "max_bytes", @in = "query", required = false, schema = new { type = "integer", minimum = 256, maximum = 512000, @default = 65536 } }
                    },
                    responses = new
                    {
                        _200 = new { description = "Document preview content" },
                        _403 = new { description = "Path traversal or binary file rejected" },
                        _404 = new { description = "Document not found" }
                    }
                }
            },
            ["/api/v1/folders"] = new
            {
                get = new
                {
                    summary = "List configured watched folders and watcher state",
                    responses = new { _200 = new { description = "Watched folders list" } }
                },
                put = new
                {
                    summary = "Update watched folders and trigger incremental reindexing",
                    responses = new
                    {
                        _200 = new { description = "Updated watched folders snapshot" },
                        _400 = new { description = "Invalid or forbidden directory path" }
                    }
                }
            }
        }
    };
}

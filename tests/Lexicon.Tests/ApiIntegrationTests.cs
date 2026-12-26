using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Xunit;

namespace Lexicon.Tests;

public sealed class ApiIntegrationTests : IDisposable
{
    private readonly string _tempRoot;
    private readonly string _tempIndex;
    private readonly WebApplicationFactory<Program> _factory;
    private readonly HttpClient _client;

    public ApiIntegrationTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), $"lexicon-api-{Guid.NewGuid():N}");
        _tempIndex = Path.Combine(_tempRoot, "state.lex");
        Directory.CreateDirectory(_tempRoot);

        File.WriteAllText(
            Path.Combine(_tempRoot, "ranking.md"),
            "# Okapi BM25F Ranking\n## Scoring\nInverted index scoring with Damerau-Levenshtein fuzzy recovery.");
        File.WriteAllText(
            Path.Combine(_tempRoot, "trie.cs"),
            "public sealed class PrefixTrie { public void Suggest() {} }");
        File.WriteAllText(
            Path.Combine(_tempRoot, "handoff.md"),
            "# Resumo Operacional\nConfiguração de saúde da mãe pronta para validação.");
        File.WriteAllText(
            Path.Combine(_tempRoot, "config.toml"),
            "modo = \"smart\"\nporta = 5000");

        _factory = new WebApplicationFactory<Program>()
            .WithWebHostBuilder(builder =>
            {
                builder.UseSetting("Lexicon:RootPath", _tempRoot);
                builder.UseSetting("Lexicon:IndexPath", _tempIndex);
            });

        _client = _factory.CreateClient();
    }

    [Fact]
    public async Task EndpointsReturnExpectedSchemaAndSecurityHeaders()
    {
        var health = await _client.GetAsync("/health");
        Assert.Equal(HttpStatusCode.OK, health.StatusCode);
        AssertSecurityHeaders(health);
        var healthJson = await health.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(1, healthJson.GetProperty("schema_version").GetInt32());
        Assert.Equal("ok", healthJson.GetProperty("status").GetString());

        var search = await _client.GetAsync("/api/v1/search?q=levenshtin&limit=5&fuzzy=true");
        Assert.Equal(HttpStatusCode.OK, search.StatusCode);
        AssertSecurityHeaders(search);
        var searchJson = await search.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(1, searchJson.GetProperty("schema_version").GetInt32());
        Assert.True(searchJson.GetProperty("total_hits").GetInt32() >= 1);
        Assert.True(searchJson.GetProperty("corrections").GetArrayLength() >= 1);

        var suggest = await _client.GetAsync("/api/v1/suggest?prefix=pre&limit=5");
        Assert.Equal(HttpStatusCode.OK, suggest.StatusCode);
        AssertSecurityHeaders(suggest);
        var suggestJson = await suggest.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(1, suggestJson.GetProperty("schema_version").GetInt32());
        Assert.True(suggestJson.GetProperty("suggestions").GetArrayLength() >= 1);

        var stats = await _client.GetAsync("/api/v1/stats");
        Assert.Equal(HttpStatusCode.OK, stats.StatusCode);
        AssertSecurityHeaders(stats);
        var statsJson = await stats.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(1, statsJson.GetProperty("schema_version").GetInt32());
        Assert.Equal(4, statsJson.GetProperty("total_documents").GetInt32());
        Assert.True(statsJson.GetProperty("rss_mb").GetDouble() > 0);

        var reindex = await _client.PostAsync("/api/v1/index", content: null);
        Assert.Equal(HttpStatusCode.OK, reindex.StatusCode);
        AssertSecurityHeaders(reindex);
        var reindexJson = await reindex.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(1, reindexJson.GetProperty("schema_version").GetInt32());
        Assert.Equal(4, reindexJson.GetProperty("unchanged").GetInt32());

        var docs = await _client.GetAsync("/api/v1/documents?limit=10");
        Assert.Equal(HttpStatusCode.OK, docs.StatusCode);
        AssertSecurityHeaders(docs);
        var docsJson = await docs.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(1, docsJson.GetProperty("schema_version").GetInt32());
        Assert.Equal(4, docsJson.GetProperty("total_documents").GetInt32());
        Assert.Equal(4, docsJson.GetProperty("documents").GetArrayLength());

        var badDocs = await _client.GetAsync("/api/v1/documents?limit=999");
        Assert.Equal(HttpStatusCode.BadRequest, badDocs.StatusCode);
        AssertSecurityHeaders(badDocs);

        var openApi = await _client.GetAsync("/openapi.json");
        Assert.Equal(HttpStatusCode.OK, openApi.StatusCode);
        var openApiJson = await openApi.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("3.1.0", openApiJson.GetProperty("openapi").GetString());
        Assert.Equal("1.2.0", openApiJson.GetProperty("info").GetProperty("version").GetString());

        var playground = await _client.GetAsync("/");
        Assert.Equal(HttpStatusCode.OK, playground.StatusCode);
        AssertSecurityHeaders(playground);
        Assert.Equal("text/html", playground.Content.Headers.ContentType?.MediaType);
        var html = await playground.Content.ReadAsStringAsync();
        Assert.Contains("lexicon-search", html);
        Assert.Contains("/api/v1/suggest", html);
        Assert.Contains("/api/v1/search", html);

        var phrase = await _client.GetAsync("/api/v1/search?q=%22inverted%20index%22%20ext%3Amd");
        Assert.Equal(HttpStatusCode.OK, phrase.StatusCode);
        var phraseJson = await phrase.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(1, phraseJson.GetProperty("total_hits").GetInt32());
        Assert.Equal("ranking.md", phraseJson.GetProperty("hits")[0].GetProperty("path").GetString());

        // Mode support: exact vs fuzzy vs prefix
        var exactMiss = await _client.GetAsync("/api/v1/search?q=levenshtin&mode=exact");
        Assert.Equal(HttpStatusCode.OK, exactMiss.StatusCode);
        var exactJson = await exactMiss.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("exact", exactJson.GetProperty("mode").GetString());
        Assert.Equal(0, exactJson.GetProperty("total_hits").GetInt32());

        var prefixHit = await _client.GetAsync("/api/v1/search?q=pre&mode=prefix");
        Assert.Equal(HttpStatusCode.OK, prefixHit.StatusCode);
        var prefixJson = await prefixHit.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("prefix", prefixJson.GetProperty("mode").GetString());
        Assert.True(prefixJson.GetProperty("total_hits").GetInt32() >= 1);

        // Preview endpoint & anti-path-traversal protection
        var preview = await _client.GetAsync("/api/v1/documents/preview?path=ranking.md");
        Assert.Equal(HttpStatusCode.OK, preview.StatusCode);
        var previewJson = await preview.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Contains("Okapi BM25F Ranking", previewJson.GetProperty("content").GetString());

        var traversal = await _client.GetAsync("/api/v1/documents/preview?path=../../etc/passwd");
        Assert.Equal(HttpStatusCode.Forbidden, traversal.StatusCode);

        var missing = await _client.GetAsync("/api/v1/documents/preview?path=does-not-exist.md");
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);

        // Single document upsert + delete via MediatR CQRS endpoints
        var extraPath = Path.Combine(_tempRoot, "dynamic.md");
        await File.WriteAllTextAsync(extraPath, "# Dynamic\nUniqueDynamicCqrsToken");
        var upsert = await _client.PostAsJsonAsync("/api/v1/documents", new { path = "dynamic.md" });
        Assert.Equal(HttpStatusCode.OK, upsert.StatusCode);
        var upsertJson = await upsert.Content.ReadFromJsonAsync<JsonElement>();
        Assert.True(upsertJson.GetProperty("added").GetBoolean());

        var searchDynamic = await _client.GetAsync("/api/v1/search?q=UniqueDynamicCqrsToken");
        Assert.Equal(1, (await searchDynamic.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("total_hits").GetInt32());

        var delete = await _client.DeleteAsync("/api/v1/documents?path=dynamic.md");
        Assert.Equal(HttpStatusCode.OK, delete.StatusCode);
        Assert.True((await delete.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("deleted").GetBoolean());

        // Watched folders GET + PUT
        var foldersGet = await _client.GetAsync("/api/v1/folders");
        Assert.Equal(HttpStatusCode.OK, foldersGet.StatusCode);
        var badFolders = await _client.PutAsJsonAsync("/api/v1/folders", new { folders = new[] { "/etc" } });
        Assert.Equal(HttpStatusCode.BadRequest, badFolders.StatusCode);

        var goodFolders = await _client.PutAsJsonAsync("/api/v1/folders", new { folders = new[] { _tempRoot } });
        Assert.Equal(HttpStatusCode.OK, goodFolders.StatusCode);
    }

    [Theory]
    [InlineData("/api/v1/search?q=")]
    [InlineData("/api/v1/search?q=bm25&limit=0")]
    [InlineData("/api/v1/search?q=bm25&limit=99")]
    [InlineData("/api/v1/search?q=bm25&fuzzy=maybe")]
    [InlineData("/api/v1/suggest?prefix=")]
    [InlineData("/api/v1/suggest?prefix=bm&limit=51")]
    [InlineData("/api/v1/search?q=bm25&q=trie")]
    [InlineData("/api/v1/search?q=bm25&limit=5&limit=10")]
    [InlineData("/api/v1/search?q=bm25&fuzzy=true&fuzzy=false")]
    [InlineData("/api/v1/search?q=bm25%00test")]
    [InlineData("/api/v1/suggest?prefix=pre&prefix=bm")]
    [InlineData("/api/v1/suggest?prefix=bm%00")]
    public async Task InvalidQueryParametersReturnBadRequest(string url)
    {
        var response = await _client.GetAsync(url);
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        AssertSecurityHeaders(response);
    }

    [Fact]
    public async Task SmartSearchAndExtensionFilterEndpointsWorkEndToEnd()
    {
        // Default mode is smart: accent-insensitive PT-BR ("saude", "configuracao", "mae")
        foreach (var term in new[] { "saude", "configuracao", "mae" })
        {
            var resp = await _client.GetAsync($"/api/v1/search?q={term}");
            Assert.Equal(HttpStatusCode.OK, resp.StatusCode);
            var json = await resp.Content.ReadFromJsonAsync<JsonElement>();
            Assert.Equal("smart", json.GetProperty("mode").GetString());
            Assert.True(json.GetProperty("total_hits").GetInt32() >= 1);
            Assert.Equal("handoff.md", json.GetProperty("hits")[0].GetProperty("path").GetString());
        }

        // Partial filename match ("hand" -> "handoff.md")
        var byName = await _client.GetAsync("/api/v1/search?q=hand");
        Assert.Equal(HttpStatusCode.OK, byName.StatusCode);
        var byNameJson = await byName.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("handoff.md", byNameJson.GetProperty("hits")[0].GetProperty("path").GetString());

        // Automatic fuzzy fallback in smart mode ("configurcao" -> "configuracao")
        var fuzzyFallback = await _client.GetAsync("/api/v1/search?q=configurcao");
        Assert.Equal(HttpStatusCode.OK, fuzzyFallback.StatusCode);
        var fallbackJson = await fuzzyFallback.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("smart", fallbackJson.GetProperty("mode").GetString());
        Assert.True(fallbackJson.GetProperty("total_hits").GetInt32() >= 1);
        Assert.True(fallbackJson.GetProperty("corrections").GetArrayLength() >= 1);

        // Extension filter query param (&ext=cs,rs,ts,py and &ext=json,yml,toml)
        var codeFilter = await _client.GetAsync("/api/v1/search?q=pre&ext=cs,rs,ts,py");
        Assert.Equal(HttpStatusCode.OK, codeFilter.StatusCode);
        var codeJson = await codeFilter.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(1, codeJson.GetProperty("total_hits").GetInt32());
        Assert.Equal("trie.cs", codeJson.GetProperty("hits")[0].GetProperty("path").GetString());

        var cfgFilter = await _client.GetAsync("/api/v1/search?q=porta&ext=json,yml,toml");
        Assert.Equal(HttpStatusCode.OK, cfgFilter.StatusCode);
        var cfgJson = await cfgFilter.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(1, cfgJson.GetProperty("total_hits").GetInt32());
        Assert.Equal("config.toml", cfgJson.GetProperty("hits")[0].GetProperty("path").GetString());

        var duplicateExt = await _client.GetAsync("/api/v1/search?q=porta&ext=md&ext=toml");
        Assert.Equal(HttpStatusCode.BadRequest, duplicateExt.StatusCode);
    }

    [Fact]
    public async Task OversizedQueryReturnsBadRequest()
    {
        var huge = new string('a', 300);
        var response = await _client.GetAsync($"/api/v1/search?q={huge}");
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    private static void AssertSecurityHeaders(HttpResponseMessage response)
    {
        Assert.True(response.Headers.TryGetValues("X-Content-Type-Options", out var nosniff));
        Assert.Contains("nosniff", nosniff);
        Assert.True(response.Headers.TryGetValues("Referrer-Policy", out var referrer));
        Assert.Contains("no-referrer", referrer);
        Assert.True(response.Headers.TryGetValues("X-Frame-Options", out var xfo));
        Assert.Contains("DENY", xfo);
        Assert.True(response.Headers.TryGetValues("Permissions-Policy", out var pp));
        Assert.Contains(pp, v => v.Contains("camera=()", StringComparison.Ordinal));
        Assert.True(response.Headers.TryGetValues("Cross-Origin-Opener-Policy", out var coop));
        Assert.Contains("same-origin", coop);
        Assert.True(response.Headers.TryGetValues("Cross-Origin-Resource-Policy", out var corp));
        Assert.Contains("same-origin", corp);
        Assert.True(response.Headers.TryGetValues("Content-Security-Policy", out var cspValues));
        var csp = string.Join(';', cspValues);
        Assert.Contains("default-src 'none'", csp);
        Assert.Contains("script-src 'sha256-", csp);
        Assert.DoesNotContain("script-src 'unsafe-inline'", csp);
        Assert.Contains("frame-ancestors 'none'", csp);
    }

    public void Dispose()
    {
        _client.Dispose();
        _factory.Dispose();
        if (Directory.Exists(_tempRoot))
        {
            Directory.Delete(_tempRoot, recursive: true);
        }
    }
}

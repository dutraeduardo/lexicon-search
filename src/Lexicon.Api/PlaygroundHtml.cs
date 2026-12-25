using System.Security.Cryptography;
using System.Text;

namespace Lexicon.Api;

/// <summary>
/// Provides a self-contained, zero-dependency HTML playground served at <c>GET /</c>
/// for interactively testing full-text BM25F search, exact phrases, inline filters,
/// fuzzy matching, and Trie autocomplete.
/// </summary>
public static class PlaygroundHtml
{
    /// <summary>
    /// Precomputed strict <c>Content-Security-Policy</c> header allowing only the exact
    /// inline script hash (no <c>'unsafe-inline'</c> in <c>script-src</c>).
    /// </summary>
    public static string ContentSecurityPolicy { get; } = BuildCspHeader();

    private static string BuildCspHeader()
    {
        const string openTag = "<script>";
        const string closeTag = "</script>";
        var start = Page.IndexOf(openTag, StringComparison.Ordinal);
        var end = Page.IndexOf(closeTag, start + openTag.Length, StringComparison.Ordinal);
        if (start < 0 || end <= start)
        {
            throw new InvalidOperationException("Inline script block not found in PlaygroundHtml.Page.");
        }

        var scriptBody = Page[(start + openTag.Length)..end];
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(scriptBody));
        var hashB64 = Convert.ToBase64String(hash);
        return $"default-src 'none'; script-src 'sha256-{hashB64}'; style-src 'unsafe-inline'; connect-src 'self'; img-src 'self'; base-uri 'none'; form-action 'self'; frame-ancestors 'none'";
    }

    /// <summary>
    /// Minimalist single-page HTML document with inline CSS and vanilla JavaScript.
    /// Loads zero external resources and escapes all dynamic content before DOM insertion.
    /// </summary>
    public const string Page = """
<!DOCTYPE html>
<html lang="en">
<head>
  <meta charset="utf-8">
  <meta name="viewport" content="width=device-width, initial-scale=1">
  <title>lexicon-search — Local Search Playground</title>
  <style>
    :root {
      color-scheme: light dark;
      --bg: #0f1115;
      --surface: #171a21;
      --border: #2a2f3a;
      --text: #e6e9ef;
      --muted: #98a2b3;
      --accent: #6ea8fe;
      --accent-soft: rgba(110, 168, 254, 0.14);
      --mark-bg: rgba(250, 204, 21, 0.25);
      --mark-fg: #fde68a;
      --ok: #34d399;
      --err: #f87171;
    }
    @media (prefers-color-scheme: light) {
      :root {
        --bg: #f6f7f9;
        --surface: #ffffff;
        --border: #d9dee7;
        --text: #182230;
        --muted: #5b6779;
        --accent: #2563eb;
        --accent-soft: rgba(37, 99, 235, 0.10);
        --mark-bg: #fef08a;
        --mark-fg: #182230;
        --ok: #059669;
        --err: #dc2626;
      }
    }
    * { box-sizing: border-box; }
    body {
      margin: 0;
      font-family: ui-sans-serif, system-ui, -apple-system, "Segoe UI", Roboto, sans-serif;
      background: var(--bg);
      color: var(--text);
      line-height: 1.5;
    }
    main {
      max-width: 820px;
      margin: 0 auto;
      padding: 2.5rem 1.25rem 4rem;
    }
    header {
      display: flex;
      flex-wrap: wrap;
      align-items: baseline;
      justify-content: space-between;
      gap: 0.75rem;
      margin-bottom: 1.25rem;
    }
    h1 {
      margin: 0;
      font-size: 1.4rem;
      letter-spacing: -0.02em;
    }
    .subtitle {
      margin: 0.2rem 0 0;
      color: var(--muted);
      font-size: 0.9rem;
    }
    .stats-pill {
      font-size: 0.8rem;
      color: var(--muted);
      background: var(--surface);
      border: 1px solid var(--border);
      border-radius: 999px;
      padding: 0.25rem 0.7rem;
      font-variant-numeric: tabular-nums;
    }
    .search-box {
      position: relative;
      display: flex;
      gap: 0.5rem;
      align-items: stretch;
    }
    .input-wrap {
      position: relative;
      flex: 1;
    }
    input[type="search"] {
      width: 100%;
      padding: 0.75rem 0.95rem;
      font-size: 1rem;
      color: var(--text);
      background: var(--surface);
      border: 1px solid var(--border);
      border-radius: 10px;
      outline: none;
    }
    input[type="search"]:focus {
      border-color: var(--accent);
      box-shadow: 0 0 0 3px var(--accent-soft);
    }
    button.primary {
      padding: 0 1.15rem;
      font-size: 0.95rem;
      font-weight: 600;
      color: #fff;
      background: var(--accent);
      border: none;
      border-radius: 10px;
      cursor: pointer;
    }
    button.primary:hover { filter: brightness(1.08); }
    .suggest-list {
      position: absolute;
      top: calc(100% + 4px);
      left: 0;
      right: 0;
      margin: 0;
      padding: 0.25rem 0;
      list-style: none;
      background: var(--surface);
      border: 1px solid var(--border);
      border-radius: 10px;
      box-shadow: 0 10px 28px rgba(0, 0, 0, 0.24);
      z-index: 20;
      display: none;
    }
    .suggest-list.open { display: block; }
    .suggest-list button {
      width: 100%;
      display: flex;
      justify-content: space-between;
      align-items: center;
      padding: 0.45rem 0.9rem;
      border: none;
      background: transparent;
      color: var(--text);
      font-size: 0.9rem;
      cursor: pointer;
      text-align: left;
    }
    .suggest-list button:hover,
    .suggest-list button:focus {
      background: var(--accent-soft);
      outline: none;
    }
    .suggest-freq {
      color: var(--muted);
      font-size: 0.78rem;
      font-variant-numeric: tabular-nums;
    }
    .controls {
      display: flex;
      flex-wrap: wrap;
      align-items: center;
      justify-content: space-between;
      gap: 0.75rem;
      margin: 0.85rem 0 1.25rem;
    }
    .chips {
      display: flex;
      flex-wrap: wrap;
      gap: 0.45rem;
    }
    .chip {
      font-size: 0.8rem;
      font-family: ui-monospace, SFMono-Regular, Menlo, Consolas, monospace;
      color: var(--text);
      background: var(--surface);
      border: 1px solid var(--border);
      border-radius: 999px;
      padding: 0.25rem 0.65rem;
      cursor: pointer;
    }
    .chip:hover {
      border-color: var(--accent);
      color: var(--accent);
    }
    .toggle {
      display: inline-flex;
      align-items: center;
      gap: 0.4rem;
      font-size: 0.88rem;
      color: var(--muted);
      cursor: pointer;
      user-select: none;
    }
    .meta {
      font-size: 0.85rem;
      color: var(--muted);
      margin-bottom: 0.9rem;
      min-height: 1.25rem;
      font-variant-numeric: tabular-nums;
    }
    .meta.error { color: var(--err); }
    .notice {
      display: inline-block;
      margin-left: 0.5rem;
      padding: 0.1rem 0.5rem;
      border: 1px solid transparent;
      border-radius: 6px;
      background: var(--accent-soft);
      color: var(--accent);
      font-size: 0.8rem;
      cursor: pointer;
    }
    .results {
      display: grid;
      gap: 0.75rem;
    }
    .card {
      background: var(--surface);
      border: 1px solid var(--border);
      border-radius: 10px;
      padding: 0.9rem 1rem;
    }
    .card-head {
      display: flex;
      flex-wrap: wrap;
      justify-content: space-between;
      align-items: baseline;
      gap: 0.5rem;
    }
    .card-title {
      font-weight: 600;
      font-size: 1rem;
    }
    .score {
      font-size: 0.78rem;
      color: var(--ok);
      font-family: ui-monospace, SFMono-Regular, Menlo, Consolas, monospace;
      font-variant-numeric: tabular-nums;
    }
    .card-path {
      font-size: 0.8rem;
      color: var(--muted);
      font-family: ui-monospace, SFMono-Regular, Menlo, Consolas, monospace;
      margin: 0.15rem 0 0.45rem;
      word-break: break-all;
    }
    .snippet {
      margin: 0;
      font-size: 0.9rem;
      color: var(--text);
      opacity: 0.92;
    }
    mark {
      background: var(--mark-bg);
      color: var(--mark-fg);
      border-radius: 3px;
      padding: 0 0.15em;
    }
    footer {
      margin-top: 2rem;
      padding-top: 1rem;
      border-top: 1px solid var(--border);
      font-size: 0.8rem;
      color: var(--muted);
      display: flex;
      flex-wrap: wrap;
      justify-content: space-between;
      gap: 0.5rem;
    }
    footer a {
      color: var(--accent);
      text-decoration: none;
    }
    footer a:hover { text-decoration: underline; }
    .sr-only {
      position: absolute;
      width: 1px;
      height: 1px;
      overflow: hidden;
      clip: rect(0, 0, 0, 0);
      white-space: nowrap;
    }
  </style>
</head>
<body>
  <main>
    <header>
      <div>
        <h1>lexicon-search</h1>
        <p class="subtitle">Pure C# .NET 9 &middot; BM25F &middot; Exact Phrases &middot; Trie &middot; Fuzzy DL</p>
      </div>
      <div id="stats" class="stats-pill" aria-live="polite">Loading stats&hellip;</div>
    </header>

    <form id="search-form" class="search-box" role="search" autocomplete="off">
      <div class="input-wrap">
        <label for="query" class="sr-only">Search query</label>
        <input id="query" type="search" maxlength="256" placeholder='Try "inverted index" ext:md -legacy' autofocus>
        <ul id="suggest-list" class="suggest-list" role="listbox" aria-label="Autocomplete suggestions"></ul>
      </div>
      <button type="submit" class="primary">Search</button>
    </form>

    <div class="controls">
      <div class="chips" aria-label="Example queries">
        <button type="button" class="chip" data-q='"inverted index"'>"inverted index"</button>
        <button type="button" class="chip" data-q="ext:md">ext:md</button>
        <button type="button" class="chip" data-q="path:docs ext:md">path:docs ext:md</button>
        <button type="button" class="chip" data-q="bm25 -legacy">bm25 -legacy</button>
      </div>
      <label class="toggle">
        <input id="fuzzy-toggle" type="checkbox" checked>
        <span>Fuzzy (Damerau-Levenshtein)</span>
      </label>
    </div>

    <div id="meta" class="meta" aria-live="polite"></div>
    <section id="results" class="results" aria-label="Search results"></section>

    <footer>
      <span>Syntax: <code>"exact phrase"</code> &middot; <code>ext:md</code> &middot; <code>path:docs</code> &middot; <code>-exclude</code></span>
      <span><a href="/openapi.json">/openapi.json</a> &middot; <a href="/api/v1/stats">/api/v1/stats</a> &middot; <a href="/health">/health</a></span>
    </footer>
  </main>

  <script>
    (() => {
      const form = document.getElementById("search-form");
      const input = document.getElementById("query");
      const fuzzyToggle = document.getElementById("fuzzy-toggle");
      const suggestList = document.getElementById("suggest-list");
      const meta = document.getElementById("meta");
      const results = document.getElementById("results");
      const statsEl = document.getElementById("stats");

      let suggestTimer = null;
      let suggestSeq = 0;

      function clearChildren(node) {
        while (node.firstChild) {
          node.removeChild(node.firstChild);
        }
      }

      function appendHighlightedSnippet(container, text) {
        const parts = String(text || "").split("**");
        for (let i = 0; i < parts.length; i++) {
          if (!parts[i]) continue;
          if (i % 2 === 1) {
            const mark = document.createElement("mark");
            mark.textContent = parts[i];
            container.appendChild(mark);
          } else {
            container.appendChild(document.createTextNode(parts[i]));
          }
        }
      }

      function lastWordToken(value) {
        const trimmed = value.trimEnd();
        const idx = trimmed.lastIndexOf(" ");
        const token = idx >= 0 ? trimmed.slice(idx + 1) : trimmed;
        if (!token || token.startsWith('"') || token.startsWith("-") || token.includes(":")) {
          return "";
        }
        return token;
      }

      function hideSuggestions() {
        suggestList.classList.remove("open");
        clearChildren(suggestList);
      }

      async function loadStats() {
        try {
          const res = await fetch("/api/v1/stats");
          if (!res.ok) throw new Error("stats unavailable");
          const data = await res.json();
          statsEl.textContent = `${data.total_documents} docs · ${data.unique_terms} terms · ${data.rss_mb} MiB RSS`;
        } catch {
          statsEl.textContent = "Index stats unavailable";
        }
      }

      async function runSuggest() {
        const token = lastWordToken(input.value);
        if (token.length < 2) {
          hideSuggestions();
          return;
        }
        const seq = ++suggestSeq;
        try {
          const url = `/api/v1/suggest?prefix=${encodeURIComponent(token)}&limit=6`;
          const res = await fetch(url);
          if (!res.ok || seq !== suggestSeq) return;
          const data = await res.json();
          clearChildren(suggestList);
          if (!Array.isArray(data.suggestions) || data.suggestions.length === 0) {
            hideSuggestions();
            return;
          }
          for (const item of data.suggestions) {
            const li = document.createElement("li");
            const btn = document.createElement("button");
            btn.type = "button";
            const termSpan = document.createElement("span");
            termSpan.textContent = item.term;
            const freqSpan = document.createElement("span");
            freqSpan.className = "suggest-freq";
            freqSpan.textContent = String(item.frequency);
            btn.appendChild(termSpan);
            btn.appendChild(freqSpan);
            btn.addEventListener("click", () => {
              const current = input.value.trimEnd();
              const idx = current.lastIndexOf(" ");
              input.value = (idx >= 0 ? current.slice(0, idx + 1) : "") + item.term;
              hideSuggestions();
              runSearch();
            });
            li.appendChild(btn);
            suggestList.appendChild(li);
          }
          suggestList.classList.add("open");
        } catch {
          hideSuggestions();
        }
      }

      async function runSearch() {
        const q = input.value.trim();
        hideSuggestions();
        clearChildren(results);
        meta.className = "meta";
        if (!q) {
          meta.textContent = "";
          return;
        }
        const fuzzy = fuzzyToggle.checked ? "true" : "false";
        meta.textContent = "Searching…";
        try {
          const url = `/api/v1/search?q=${encodeURIComponent(q)}&limit=20&fuzzy=${fuzzy}`;
          const res = await fetch(url);
          let data = null;
          try {
            data = await res.json();
          } catch {
            data = null;
          }
          if (!res.ok) {
            meta.className = "meta error";
            meta.textContent = (data && data.error) || `Search request failed (HTTP ${res.status}).`;
            return;
          }
          if (!data) {
            meta.className = "meta error";
            meta.textContent = "Unexpected non-JSON response from API.";
            return;
          }
          meta.textContent = `${data.total_hits} hit(s) in ${Number(data.latency_ms).toFixed(3)} ms`;
          if (data.did_you_mean) {
            const notice = document.createElement("button");
            notice.type = "button";
            notice.className = "notice";
            notice.textContent = `Did you mean: ${data.did_you_mean}`;
            notice.addEventListener("click", () => {
              input.value = data.did_you_mean;
              runSearch();
            });
            meta.appendChild(notice);
          }
          for (const hit of data.hits || []) {
            const card = document.createElement("article");
            card.className = "card";

            const head = document.createElement("div");
            head.className = "card-head";
            const title = document.createElement("div");
            title.className = "card-title";
            title.textContent = hit.title;
            const score = document.createElement("div");
            score.className = "score";
            score.textContent = `BM25F ${Number(hit.score).toFixed(4)}`;
            head.appendChild(title);
            head.appendChild(score);

            const pathEl = document.createElement("div");
            pathEl.className = "card-path";
            pathEl.textContent = hit.path;

            card.appendChild(head);
            card.appendChild(pathEl);

            if (hit.snippet) {
              const snippet = document.createElement("p");
              snippet.className = "snippet";
              appendHighlightedSnippet(snippet, hit.snippet);
              card.appendChild(snippet);
            }
            results.appendChild(card);
          }
        } catch {
          meta.className = "meta error";
          meta.textContent = "Network error while querying API.";
        }
      }

      form.addEventListener("submit", (e) => {
        e.preventDefault();
        runSearch();
      });

      input.addEventListener("input", () => {
        clearTimeout(suggestTimer);
        suggestTimer = setTimeout(runSuggest, 90);
      });

      input.addEventListener("keydown", (e) => {
        if (e.key === "Escape") hideSuggestions();
      });

      document.addEventListener("click", (e) => {
        if (!form.contains(e.target)) hideSuggestions();
      });

      fuzzyToggle.addEventListener("change", () => {
        if (input.value.trim()) runSearch();
      });

      for (const chip of document.querySelectorAll(".chip")) {
        chip.addEventListener("click", () => {
          input.value = chip.getAttribute("data-q") || "";
          runSearch();
        });
      }

      loadStats();
    })();
  </script>
</body>
</html>
""";
}

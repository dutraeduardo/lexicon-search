# Guia Completo em Português — `lexicon-search` (`v0.2.1`)

Este guia explica **o que o motor faz por dentro**, **como usar no dia a dia** (inclusive com um vault do Obsidian ou base de notas Markdown) e **quais decisões técnicas destacar em entrevistas de engenharia**.

---

## 1. Para que serve cada algoritmo (sem complicação)

O `lexicon-search` foi escrito 100% em **C# .NET 9 puro**, sem Lucene.NET, Elasticsearch ou bibliotecas externas de NLP no `Lexicon.Core`.

### Índice Invertido (`Indexing/InvertedIndex.cs`)
- **O problema:** procurar uma palavra lendo todos os arquivos do zero é $O(N \cdot \text{tamanho})$.
- **A solução:** invertemos o mapa — em vez de `documento -> palavras`, armazenamos `palavra -> lista ordenada de documentos (postings list)`.
- Cada entrada (`PostingEntry`) guarda:
  - `DocId` (inteiro ordenado para interseções rápidas),
  - `TitleTf`, `HeadingTf`, `BodyTf` (frequência por campo),
  - `Positions[]` (posições exatas dos tokens no corpo do documento).
- **Concorrência:** protegido por `ReaderWriterLockSlim`. Múltiplas buscas rodam em paralelo sem se bloquear; a análise de texto (`PrepareDocument`) roda *fora* do lock de escrita para reduzir contenção.

### Ranking Okapi BM25F (`Ranking/Bm25Scorer.cs`)
- **O problema:** contar quantas vezes a palavra aparece (TF simples) premia arquivos gigantes e termos comuns como "sistema".
- **A solução:** o BM25F combina:
  - **IDF não-negativo:** termos raros valem mais que termos comuns;
  - **Saturação de frequência ($k_1 = 1.2$):** repetir a palavra 50 vezes não dá 50x mais pontos que 5;
  - **Normalização por tamanho ($b = 0.75$):** documentos curtos e objetivos não perdem injustamente para textos longos;
  - **Pesos por campo (BM25F):** `Título/Nome` (`2.5x`) > `Subtítulos` (`1.5x`) > `Corpo` (`1.0x`).

### Busca por Frase Exata e Filtros Inline (`Query/QueryParser.cs` + `Search/SearchEngine.cs`)
- **Frase exata (`"..."`):** usa as `Positions[]` das postings lists para exigir adjacência exata e em ordem (`pos[i+1] == pos[i] + 1`).
  - Casa `"inverted index"` apenas quando `index` vem imediatamente após `inverted` (rejeita `"index inverted"` e termos distantes).
  - Respeita normalização de acentos e stopwords (ex.: `"ritual da separacao"` encontra `"ritual da separação"`).
  - Aplica **bônus de relevância BM25F** (`PhraseBoost = 1.6`) para frases multi-termo.
  - Termos *dentro* de aspas são sempre casados de forma exata; termos *soltos* fora de aspas continuam podendo usar fuzzy!
- **Filtros estruturados (estilo GitHub/Obsidian):**
  - `ext:md`, `ext:cs` — filtra por extensão (repetível com semântica `OR`);
  - `path:docs`, `path:Core` — filtra por segmento/trecho do caminho relativo (case-insensitive);
  - `-termo` ou `-"frase exata"` — exclui documentos que contenham o termo/frase (com normalização de acentos).

### Autocomplete com Prefix Trie (`Autocomplete/PrefixTrie.cs`)
- **O problema:** varrer todo o vocabulário a cada tecla digitada gera latência ruim.
- **A solução:** árvore de prefixos (`Trie`) onde **cada nó mantém um cache limitado top-16** das sugestões mais frequentes daquela subárvore.
- Resultado: `Suggest("inv", 8)` responde em **~$5\ \mu\text{s}$** ($O(L + k)$, onde $L$ é o tamanho do prefixo).

### Busca Fuzzy com Damerau-Levenshtein (`Fuzzy/LevenshteinMatcher.cs`)
- **O problema:** erros de digitação comuns (troca de letra, omissão, inserção ou **transposição adjacente** como `hte` → `the`).
- **A solução:** distância de **alinhamento ótimo de string (Damerau-Levenshtein)** com buffers `stackalloc`/`ArrayPool` (zero pressão desnecessária no GC), podada por:
  - **baldes de comprimento** (`len <= 5`) e
  - **índice de trigramas com padding** (`$term$`) para termos maiores.
- Resultados fuzzy recebem penalidade controlada (`d=1: 0.72x`, `d=2: 0.45x`) e devolvem `did_you_mean` e lista de `corrections`.

### Armazenamento Binário Atômico & Indexação Incremental (`Storage/`)
- Formato `.lex` próprio (`LEXI` v1): postings com delta-encoding em varints de 7 bits, checksum FNV-1a 64-bit e footer `IXEL`.
- Escrita **atômica**: grava em `*.tmp`, chama `Flush(flushToDisk: true)` e faz `File.Move(..., overwrite: true)`.
- **Incremental:** pula arquivos inalterados comparando `(tamanho, timestamp UTC)` e, se só a data mudou, confirma via hash FNV-1a do conteúdo antes de re-tokenizar.

---

## 2. Como usar no dia a dia

### Instalar o comando `lexicon` globalmente (sem `sudo`)

```bash
bash scripts/install-local.sh
```

Isso publica o `Lexicon.Cli` em `~/.local/share/lexicon-search/cli/` e cria o wrapper executável `~/.local/bin/lexicon`. Para remover:

```bash
bash scripts/uninstall-local.sh
```

### Exemplo prático com um Vault do Obsidian (ou pasta de notas)

```bash
# 1. Indexar seu vault (primeira vez cria o arquivo; próximas vezes é incremental)
lexicon index ~/Obsidian/MeuVault --out ~/.cache/lexicon-vault.lex --ext .md

# 2. Buscar frase exata + filtro de pasta
lexicon search '"ritual da separacao" path:notas ext:md' --index ~/.cache/lexicon-vault.lex

# 3. Busca tolerante a erro de digitação com exclusão
lexicon search "configurcao -arquivado" --index ~/.cache/lexicon-vault.lex --fuzzy

# 4. Autocomplete rápido de prefixo
lexicon suggest "inv" --index ~/.cache/lexicon-vault.lex --limit 8

# 5. Ver estatísticas (ou passar --json para integrar com scripts/fzf)
lexicon stats --index ~/.cache/lexicon-vault.lex
```

### Subir a API + Auto-Reindexação (`FileSystemWatcher`) + Playground Web

```bash
LEXICON_ROOT_PATH=~/Obsidian/MeuVault \
LEXICON_INDEX_PATH=~/.cache/lexicon-vault.lex \
LEXICON_WATCH=true \
ASPNETCORE_URLS=http://127.0.0.1:5080 \
  dotnet run --project src/Lexicon.Api -c Release
```

Abra **`http://127.0.0.1:5080/`** no navegador para usar o **Playground de Busca Local** (HTML único minimalista, zero CDN externa, autocomplete em tempo real, chips de exemplo para frase exata e `ext:md`, toggle fuzzy, snippets destacados e latência em ms).

Sempre que você salvar, criar ou apagar um arquivo `.md` no vault, o `IndexWatchService` aguarda o debounce seguro (`500 ms` por padrão, configurável via `LEXICON_WATCH_DEBOUNCE_MS`), ignora pastas pesadas (`.git`, `bin`, `obj`, `node_modules`, `target`) e o próprio arquivo `.lex`, e atualiza o índice em memória sem interromper buscas.

---

## 3. Pontos técnicos para explicar em entrevistas de engenharia

1. **Por que construir do zero em vez de plugar Lucene.NET?**
   Demonstra domínio real de estruturas de dados, complexidade assintótica, gerenciamento de memória (`stackalloc`/`ArrayPool`), serialização binária com integridade e concorrência — em uma biblioteca `.dll` minúscula sem dependências transitivas.
2. **Como você evitou que reindexações travassem leitores?**
   Separação de trabalho: leitura/tokenização (`PrepareDocument`) roda *fora* do write lock do `ReaderWriterLockSlim`; apenas a troca consistente das estruturas internas (postings, Trie, trigramas e metadados) segura o write lock. Testado com 16 readers concorrentes.
3. **Como a busca por frase evita falsos positivos e continua rápida?**
   Interseção multi-ponteiro sobre postings ordenadas por `DocId` seguida por varredura linear sincronizada em `Positions[]` exigindo `pos[i+1] == pos[i] + 1`. Não usa regex no texto bruto e não permite expansão fuzzy dentro de aspas.
4. **Como o `FileSystemWatcher` evita tempestade de eventos, loops e condições de corrida?**
   Timer de debounce (`500 ms`) + `ReindexCoordinator` (`SemaphoreSlim(1, 1)` compartilhado com `POST /api/v1/index`, reagendando edições concorrentes sem deadlock) + filtro explícito de diretórios ignorados, symlinks externos, prefixos irmãos e do padrão atômico real `{indexPath}.{guid}.tmp`. O contador `ReindexRuns` é atômico (`Interlocked`/`Volatile`) e o desligamento drena a reindexação em andamento.
5. **Segurança da API e do formato `.lex` (`Lexicon.Api`, `IndexSerializer`, `DocumentParser`):**
   `POST /api/v1/index` nunca aceita caminho vindo do cliente (confinado a `LEXICON_ROOT_PATH`), `DocumentParser`/`IncrementalIndexer` ignoram symlinks de diretório (evitando loops) e bloqueiam escapes de root, `IndexSerializer.Load` valida limite de `256 MiB`, contagens, deltas estritamente crescentes, IDs existentes e ausência de bytes extras no payload. Na HTTP API, parâmetros duplicados ou com caracteres de controle retornam `400 Bad Request`; respostas enviam `Content-Security-Policy` estrita com hash SHA-256 no `script-src` (sem `'unsafe-inline'` para scripts), `X-Frame-Options: DENY`, `Permissions-Policy`, COOP/CORP, `X-Content-Type-Options: nosniff`, `Referrer-Policy: no-referrer` e `Cache-Control: no-store` em `/api/*`; e o Playground escapa todo texto via `textContent` (zero XSS).
6. **Qualidade & reprodutibilidade:**
   `<Nullable>enable</Nullable>`, `<TreatWarningsAsErrors>true</TreatWarningsAsErrors>`, `<GenerateDocumentationFile>true</GenerateDocumentationFile>` com **0 warnings (`CS1591` incluído)**, benchmark determinístico (`seed=20261225`), CI no GitHub Actions, 53 testes xUnit e rastreabilidade spec-a-teste (`harness/traceability.json`, `AC-01..AC-22`).

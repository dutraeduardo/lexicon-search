# Spec 007 — Busca Inteligente Sem Fricção e Novas Features (`v1.2.0`)

## Goal
Eliminar toda fricção na experiência de busca do `lexicon-search` tornando o modo **Inteligente** (`Smart`) o padrão na API `.NET 9` e no app nativo Rust `lexicon-desktop`, combinando automaticamente match prioritário por nome/caminho de arquivo, match parcial (prefixo e substring), normalização PT-BR sem acento/case-insensitive e fallback automático para busca aproximada (Fuzzy), além de entregar seletor visual de pastas comuns com validação de pasta vazia, chips de filtro por tipo de arquivo, ações diretas (`Abrir arquivo`, `Abrir pasta`, `Copiar caminho`, `Copiar trecho`, duplo clique/`Enter`), favoritos persistidos, busca com navegação entre ocorrências dentro do preview e atalhos globais de teclado.

## Invariants
- `Lexicon.Core` permanece 100% zero-dependências externas (`<PackageReference>` proibido), `<Nullable>enable</Nullable>`, `<TreatWarningsAsErrors>true</TreatWarningsAsErrors>` e documentação XML completa (`CS1591`).
- `desktop/` permanece 100% Rust nativo (`eframe` / `egui`) com `#![forbid(unsafe_code)]` e **ZERO WEB** (sem WebView, Tauri, Electron ou HTML).
- Modos avançados (`Exata`, `Aproximada`, `Prefixo`) continuam disponíveis e funcionais, enquanto `Inteligente` (`smart`) passa a ser o padrão.
- Todos os limites de segurança (`RootPath` confinement, anti-path-traversal, headers HTTP, rate limiting e bloqueio de diretórios de sistema) permanecem intactos.

## Contracts
- `GET /api/v1/search`:
  - `mode` aceita `smart` (padrão quando `mode` e `fuzzy` são omitidos), `exact`, `fuzzy` e `prefix`.
  - `ext` (opcional): lista separada por vírgulas de extensões permitidas (ex.: `ext=cs,rs,ts,py` ou `ext=md`), combinada com filtros inline `ext:` do `QueryParser` (que também passa a aceitar `ext:cs,rs,ts,py`).
- `SearchEngine` (`SearchOptions.Smart = true`):
  1. Pontua com peso elevado correspondências exatas, por prefixo e por substring no nome do arquivo, stem e caminho relativo normalizados sem acento.
  2. Pontua correspondências exatas (BM25F integral), por prefixo na `PrefixTrie` e por substring no vocabulário do índice, preservando prefixos parciais em tempo real mesmo quando coincidem com stopwords.
  3. Normaliza acentos PT-BR e caixa (`saude` ↔ `saúde`, `configuracao` ↔ `Configuração`, `mae` ↔ `mãe`) em conteúdo, títulos, nomes de arquivo e filtros `path:`.
  4. Aciona fallback automático Damerau-Levenshtein (`FuzzyMatcher`) para termos sem correspondência direta/parcial ou quando a busca direta resultar em 0 hits, preenchendo `corrections` e `did_you_mean`.
- `lexicon-desktop` (`AppConfig` v2):
  - `mode` padrão `SearchMode::Smart` ("Inteligente"), migrando automaticamente configurações v1 legadas para `Smart` na primeira abertura da `v1.2.0`.
  - `favorites: Vec<FavoriteItem>` persistido em `~/.config/lexicon-desktop/config.json`.
  - Chips rápidos de tipo de arquivo: `Todos`, `Markdown (.md)`, `Código (.cs, .rs, .ts, .py)`, `Config (.json, .yml, .toml)`.
  - Atalhos de 1 clique para pastas comuns existentes (`~/SecondBrain`, `~/projetos`, `~/Documentos`, `~/CerebroMae`) e validação clara de pasta inexistente ou vazia.
  - Ações diretas: duplo clique ou `Enter` abre o arquivo via `xdg-open` (Linux) / `open` / `explorer`; botões no preview para `Abrir arquivo`, `Abrir pasta`, `Copiar caminho`, `Copiar trecho` e `Fixar / Favorito`.
  - Busca dentro do preview sem acento/caixa com contador (`X de Y ocorrências`) e botões `Anterior` / `Próxima` com auto-scroll para a ocorrência ativa.
  - Atalhos globais: `Ctrl+K` ou `/` foca a busca, `↑/↓` navega, `Enter` abre o arquivo selecionado, `Esc` limpa em cascata.

## Failure Modes
- Pasta selecionada ou digitada vazia / sem arquivos compatíveis: exibe alerta claro em português informando que a pasta está vazia antes ou após seleção, sem falha silenciosa.
- Aplicativo padrão indisponível ao executar `xdg-open`: exibe toast amigável de erro sem travar a interface.
- Termo com erro de digitação de 1–2 letras: fallback Fuzzy recupera automaticamente resultados relevantes; termos inexistentes com distância > 2 retornam estado vazio orientativo sem falsos positivos.

## Acceptance Criteria
- `AC-28`: Smart Search encontra e prioriza arquivos por nome e caminho (`hand`, `readme`, `app.rs`), inclusive Markdown cujo H1 difere do nome do arquivo (`SmartSearchTests.MatchesFilenameAndPathWithHighPriority`).
- `AC-29`: Smart Search encontra prefixos e substrings em tempo real, incluindo prefixos que coincidem com stopwords (`SmartSearchTests.MatchesPartialPrefixAndSubstringInRealTime`).
- `AC-30`: Normalização PT-BR sem acento e case-insensitive em conteúdo, nomes e caminhos (`saude` -> `saúde`, `configuracao` -> `Configuração`, `mae` -> `mãe`) (`SmartSearchTests.NormalizesPortugueseAccentsAndCasingAcrossContentAndPaths`).
- `AC-31`: Fallback automático para Fuzzy quando a busca direta não encontra resultados, preenchendo `Corrections` e `DidYouMean` (`SmartSearchTests.AutomaticallyFallsBackToFuzzyWhenDirectSearchMisses`).
- `AC-32`: Filtros múltiplos por extensão no `QueryParser`, `SearchOptions` e endpoint `GET /api/v1/search` com modo padrão `smart` (`SmartSearchTests.FiltersByMultipleExtensionsAndSupportsAllModes` e `ApiIntegrationTests.SmartSearchAndExtensionFilterEndpointsWorkEndToEnd`).
- `AC-33`: `lexicon-desktop` usa `Inteligente` como padrão, migra config v1 legada e filtra chips `Todos`, `Markdown`, `Código` e `Config` (`models::tests::smart_mode_is_default_and_chips_filter_extensions`).
- `AC-34`: Descoberta de pastas comuns existentes, expansão de `~/` e validação clara de pasta vazia ou inexistente (`models::tests::discovers_common_folders_and_validates_empty_directories`).
- `AC-35`: Persistência de favoritos/fixados, resolução de caminho completo local (single e multi-root) e extração de trecho para cópia (`models::tests::persists_favorites_resolves_paths_and_extracts_excerpts`).
- `AC-36`: Destaque sem acento PT-BR na busca dentro do preview, contagem de ocorrências, navegação circular `Anterior`/`Próxima` e isolamento de linha ativa para auto-scroll (`models::tests::accent_insensitive_preview_matches_and_occurrence_navigation`).

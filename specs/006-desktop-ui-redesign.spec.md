# Spec 006 — Redesign de UI/UX do `lexicon-desktop` (100% Rust Nativo)

## Goal
Entregar um redesign completo de interface e experiência de uso para o cliente desktop nativo `lexicon-desktop` (`eframe` / `egui`, `#![forbid(unsafe_code)]`, zero WebView/HTML), totalmente em português claro e humano, estilo Spotlight/Raycast limpo, com contraste acessível (WCAG AA/AAA), alternância entre Tema Escuro e Tema Claro, zero tela vazia ao abrir ou sem resultados, e painel de leitura confortável com destaque do termo buscado.

## Invariants
- 100% Rust nativo (`eframe` / `egui`) com `#![forbid(unsafe_code)]`; nenhuma dependência web ou HTML/WebView.
- Zero jargão técnico (`p50 latency`, `RSS`, `INDEX STATUS`, `WATCHED FOLDERS`, `API CONNECTION`) exposto na tela principal — esses detalhes ficam dentro do modal **Ajustes**.
- Compatibilidade retroativa com `config.json` legado (sem campo `theme`, padrão `Dark`) e fallback gracioso se o servidor ainda não expuser `GET /api/v1/documents`.
- Confinamento e cabeçalhos de segurança da API `.NET 9` preservados em `GET /api/v1/documents`.

## Contracts
- `GET /api/v1/documents?limit=N` (`1 <= N <= 200`, padrão `50`): retorna `{ schema_version: 1, total_documents, documents: [{ path, title, size_bytes, last_modified_utc, snippet }] }` ordenado por data de modificação decrescente.
- `AppConfig`: adiciona `theme: ThemeMode` (`"dark"` | `"light"`, padrão `"dark"`), persistido em `~/.config/lexicon-desktop/config.json`.
- Modos de busca exibidos em português: `Exata`, `Aproximada` (padrão) e `Prefixo`, cada um com tooltip explicativo.
- Estado vazio sem resultados exibe exatamente a pasta monitorada pesquisada e oferece botões de 1 clique: **Tentar busca aproximada** e **Limpar busca**.

## Failure Modes
- API offline: exibe badge **Desconectado** (vermelho) e card orientativo com botões **Tentar novamente** e **Abrir Ajustes**.
- Servidor antigo sem `GET /api/v1/documents` (HTTP 404): não exibe banner de erro; mantém a busca funcional e instrui o usuário a reiniciar o serviço local.
- Arquivo com texto longo no preview: destaca até `300` ocorrências usando `find_highlight_ranges` seguro para fronteiras UTF-8, preservando fluidez da rolagem.

## Acceptance Criteria
- `AC-23`: `GET /api/v1/documents` retorna schema v1, cabeçalhos de segurança e rejeita `limit` inválido com HTTP 400 (`ApiIntegrationTests.EndpointsReturnExpectedSchemaAndSecurityHeaders`).
- `AC-24`: `lexicon-desktop` usa rótulos e tooltips 100% em português (`Exata`, `Aproximada`, `Prefixo`) (`models::tests::uses_portuguese_mode_labels_and_tooltips`).
- `AC-25`: `AppConfig` carrega configuração legada sem campo `theme` assumindo `ThemeMode::Dark` (`models::tests::loads_legacy_config_without_theme_field`).
- `AC-26`: Destaque de termos no preview ignora filtros (`ext:`, `path:`, `-exclusão`) e preserva fronteiras UTF-8 acentuadas (`models::tests::finds_case_insensitive_utf8_highlight_ranges`).
- `AC-27`: Formatação amigável de nomes de pasta, tamanhos em pt-BR e local da busca vazia (`models::tests::formats_friendly_names_sizes_and_locations`).

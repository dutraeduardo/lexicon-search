use crate::models::{
    ApiErrorBody, DocumentsResponse, FileTypeFilter, FoldersResponse, PreviewResponse,
    ReindexResponse, SearchMode, SearchResponse, StatsResponse, SuggestResponse,
};
use serde::de::DeserializeOwned;
use serde_json::json;
use std::time::Duration;

/// Minimal RFC 3986 query-component encoder without adding extra crate dependencies.
pub fn percent_encode_query(input: &str) -> String {
    let mut out = String::with_capacity(input.len() + 8);
    for byte in input.bytes() {
        match byte {
            b'A'..=b'Z' | b'a'..=b'z' | b'0'..=b'9' | b'-' | b'_' | b'.' | b'~' => {
                out.push(byte as char);
            }
            _ => {
                const HEX: &[u8; 16] = b"0123456789ABCDEF";
                out.push('%');
                out.push(HEX[(byte >> 4) as usize] as char);
                out.push(HEX[(byte & 0x0F) as usize] as char);
            }
        }
    }
    out
}

/// Builds the `/api/v1/search` URL including mode and optional extension filter chip.
pub fn build_search_url(
    base_url: &str,
    query: &str,
    mode: SearchMode,
    limit: usize,
    filter: FileTypeFilter,
) -> String {
    let mut url = format!(
        "{base_url}/api/v1/search?q={}&limit={limit}&mode={}",
        percent_encode_query(query),
        mode.as_query_param()
    );
    if let Some(ext) = filter.as_ext_query_param() {
        url.push_str("&ext=");
        url.push_str(&percent_encode_query(ext));
    }
    url
}
#[derive(Clone)]
pub struct LexiconClient {
    agent: ureq::Agent,
}

#[derive(Debug, Clone)]
pub enum ClientError {
    Connection(String),
    NotFound(String),
    Http { status: u16, message: String },
    InvalidBody(String),
}

impl ClientError {
    pub fn friendly_message(&self) -> String {
        match self {
            Self::Connection(_) => {
                "Sem conexão com o servidor local. Verifique se o serviço está em execução."
                    .to_string()
            }
            Self::NotFound(msg) if !msg.is_empty() => msg.clone(),
            Self::NotFound(_) => "Recurso não encontrado no servidor.".to_string(),
            Self::Http { message, .. } if !message.is_empty() => message.clone(),
            Self::Http { status, .. } => format!("O servidor respondeu com erro ({status})."),
            Self::InvalidBody(_) => "Resposta inválida recebida do servidor.".to_string(),
        }
    }
}

impl Default for LexiconClient {
    fn default() -> Self {
        Self::new()
    }
}

impl LexiconClient {
    pub fn new() -> Self {
        let config = ureq::Agent::config_builder()
            .timeout_global(Some(Duration::from_secs(10)))
            .http_status_as_error(false)
            .build();
        Self {
            agent: config.into(),
        }
    }

    pub fn search(
        &self,
        base_url: &str,
        query: &str,
        mode: SearchMode,
        filter: FileTypeFilter,
        limit: usize,
    ) -> Result<SearchResponse, ClientError> {
        let url = build_search_url(base_url, query, mode, limit, filter);
        self.get_json(&url)
    }

    pub fn suggest(
        &self,
        base_url: &str,
        prefix: &str,
        limit: usize,
    ) -> Result<SuggestResponse, ClientError> {
        let url = format!(
            "{base_url}/api/v1/suggest?prefix={}&limit={limit}",
            percent_encode_query(prefix)
        );
        self.get_json(&url)
    }

    pub fn list_documents(
        &self,
        base_url: &str,
        limit: usize,
    ) -> Result<DocumentsResponse, ClientError> {
        let url = format!("{base_url}/api/v1/documents?limit={limit}");
        self.get_json(&url)
    }

    pub fn stats(&self, base_url: &str) -> Result<StatsResponse, ClientError> {
        let url = format!("{base_url}/api/v1/stats");
        self.get_json(&url)
    }

    pub fn preview(&self, base_url: &str, path: &str) -> Result<PreviewResponse, ClientError> {
        let url = format!(
            "{base_url}/api/v1/documents/preview?path={}&max_bytes=131072",
            percent_encode_query(path)
        );
        self.get_json(&url)
    }

    pub fn reindex(&self, base_url: &str) -> Result<ReindexResponse, ClientError> {
        let url = format!("{base_url}/api/v1/index");
        let response = self
            .agent
            .post(&url)
            .send_empty()
            .map_err(|e| ClientError::Connection(e.to_string()))?;
        parse_response(response)
    }

    pub fn update_folders(
        &self,
        base_url: &str,
        folders: &[String],
    ) -> Result<FoldersResponse, ClientError> {
        let url = format!("{base_url}/api/v1/folders");
        let payload = json!({ "folders": folders });
        let response = self
            .agent
            .put(&url)
            .send_json(&payload)
            .map_err(|e| ClientError::Connection(e.to_string()))?;
        parse_response(response)
    }

    fn get_json<T: DeserializeOwned>(&self, url: &str) -> Result<T, ClientError> {
        let response = self
            .agent
            .get(url)
            .call()
            .map_err(|e| ClientError::Connection(e.to_string()))?;
        parse_response(response)
    }
}

fn parse_response<T: DeserializeOwned>(
    mut response: ureq::http::Response<ureq::Body>,
) -> Result<T, ClientError> {
    let status = response.status().as_u16();
    let body = response
        .body_mut()
        .read_to_string()
        .map_err(|e| ClientError::InvalidBody(e.to_string()))?;

    if (200..300).contains(&status) {
        serde_json::from_str::<T>(&body).map_err(|e| ClientError::InvalidBody(e.to_string()))
    } else {
        let api_msg = serde_json::from_str::<ApiErrorBody>(&body)
            .map(|b| b.error)
            .unwrap_or_default();
        if status == 404 {
            Err(ClientError::NotFound(api_msg))
        } else {
            Err(ClientError::Http {
                status,
                message: api_msg,
            })
        }
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn encodes_query_components() {
        assert_eq!(
            percent_encode_query("hello world & ext:md"),
            "hello%20world%20%26%20ext%3Amd"
        );
        assert_eq!(percent_encode_query("a/b-c_d.rs"), "a%2Fb-c_d.rs");
    }

    #[test]
    fn builds_search_url_with_smart_mode_and_optional_ext_filter() {
        let u1 = build_search_url(
            "http://127.0.0.1:5000",
            "saude",
            SearchMode::Smart,
            30,
            FileTypeFilter::All,
        );
        assert_eq!(
            u1,
            "http://127.0.0.1:5000/api/v1/search?q=saude&limit=30&mode=smart"
        );

        let u2 = build_search_url(
            "http://127.0.0.1:5000",
            "configuracao",
            SearchMode::Smart,
            30,
            FileTypeFilter::Code,
        );
        assert_eq!(
            u2,
            "http://127.0.0.1:5000/api/v1/search?q=configuracao&limit=30&mode=smart&ext=cs%2Crs%2Cts%2Cpy"
        );
    }
}

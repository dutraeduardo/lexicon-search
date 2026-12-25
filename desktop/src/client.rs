use crate::models::{
    ApiErrorBody, FoldersResponse, PreviewResponse, ReindexResponse, SearchMode, SearchResponse,
    StatsResponse, SuggestResponse,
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

#[derive(Clone)]
pub struct LexiconClient {
    agent: ureq::Agent,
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
        limit: usize,
    ) -> Result<SearchResponse, String> {
        let url = format!(
            "{base_url}/api/v1/search?q={}&limit={limit}&mode={}",
            percent_encode_query(query),
            mode.as_query_param()
        );
        self.get_json(&url)
    }

    pub fn suggest(
        &self,
        base_url: &str,
        prefix: &str,
        limit: usize,
    ) -> Result<SuggestResponse, String> {
        let url = format!(
            "{base_url}/api/v1/suggest?prefix={}&limit={limit}",
            percent_encode_query(prefix)
        );
        self.get_json(&url)
    }

    pub fn stats(&self, base_url: &str) -> Result<StatsResponse, String> {
        let url = format!("{base_url}/api/v1/stats");
        self.get_json(&url)
    }

    pub fn preview(&self, base_url: &str, path: &str) -> Result<PreviewResponse, String> {
        let url = format!(
            "{base_url}/api/v1/documents/preview?path={}&max_bytes=131072",
            percent_encode_query(path)
        );
        self.get_json(&url)
    }

    pub fn reindex(&self, base_url: &str) -> Result<ReindexResponse, String> {
        let url = format!("{base_url}/api/v1/index");
        let response = self
            .agent
            .post(&url)
            .send_empty()
            .map_err(|e| format!("Connection error: {e}"))?;
        parse_response(response)
    }

    pub fn update_folders(
        &self,
        base_url: &str,
        folders: &[String],
    ) -> Result<FoldersResponse, String> {
        let url = format!("{base_url}/api/v1/folders");
        let payload = json!({ "folders": folders });
        let response = self
            .agent
            .put(&url)
            .send_json(&payload)
            .map_err(|e| format!("Connection error: {e}"))?;
        parse_response(response)
    }

    fn get_json<T: DeserializeOwned>(&self, url: &str) -> Result<T, String> {
        let response = self
            .agent
            .get(url)
            .call()
            .map_err(|e| format!("Connection error: {e}"))?;
        parse_response(response)
    }
}

fn parse_response<T: DeserializeOwned>(
    mut response: ureq::http::Response<ureq::Body>,
) -> Result<T, String> {
    let status = response.status().as_u16();
    let body = response
        .body_mut()
        .read_to_string()
        .map_err(|e| format!("Failed reading response body: {e}"))?;

    if (200..300).contains(&status) {
        serde_json::from_str::<T>(&body)
            .map_err(|e| format!("Invalid JSON response (HTTP {status}): {e}"))
    } else {
        if let Ok(err) = serde_json::from_str::<ApiErrorBody>(&body) {
            if !err.error.is_empty() {
                return Err(format!("HTTP {status}: {}", err.error));
            }
        }
        Err(format!("API returned HTTP {status}"))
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
}

//! Native network connectivity detection.
//!
//! The desktop app surfaces a connectivity indicator in the application header
//! (Requirement 1.5) and uses connectivity transitions to trigger replay of the
//! offline queue (Requirement 4.2). Rather than trusting the webview's
//! `navigator.onLine` (which only reports link state, not backend reachability),
//! this probes the configured API backend with a short TCP connect.
//!
//! Implemented with the standard library only (no HTTP client dependency): we
//! parse the host/port out of the configured backend URL and attempt a
//! `TcpStream::connect_timeout`.

use std::net::{TcpStream, ToSocketAddrs};
use std::time::Duration;
use tauri::AppHandle;

use crate::settings;

/// How long to wait for the TCP connect before treating the backend as offline.
const CONNECT_TIMEOUT: Duration = Duration::from_secs(3);

/// Split a backend URL into `(host, port)`, applying scheme default ports.
///
/// Handles `http`/`https`, optional `user@` prefixes, and trailing
/// path/query/fragment. Returns `None` for unsupported or malformed URLs.
pub fn parse_host_port(url: &str) -> Option<(String, u16)> {
    let (scheme, rest) = url.trim().split_once("://")?;
    let default_port = match scheme.to_ascii_lowercase().as_str() {
        "https" => 443,
        "http" => 80,
        _ => return None,
    };

    // Strip everything from the first path/query/fragment separator onward.
    let authority = rest
        .split(|c| c == '/' || c == '?' || c == '#')
        .next()
        .unwrap_or("");
    // Drop any userinfo ("user:pass@host").
    let authority = authority.rsplit('@').next().unwrap_or(authority);
    if authority.is_empty() {
        return None;
    }

    // Bare IPv6 literals ("[::1]:5000") are uncommon for a backend URL; we only
    // special-case the "host:port" form for IPv4 / DNS names here.
    if let Some((host, port)) = authority.rsplit_once(':') {
        if !host.is_empty() {
            // Explicit port when numeric; otherwise drop the malformed port and
            // fall back to the scheme default for the bare host.
            return match port.parse::<u16>() {
                Ok(parsed) => Some((host.to_string(), parsed)),
                Err(_) => Some((host.to_string(), default_port)),
            };
        }
    }
    Some((authority.to_string(), default_port))
}

/// Attempt a TCP connect to `host:port`, returning `true` when reachable.
fn is_reachable(host: &str, port: u16) -> bool {
    let addrs = match (host, port).to_socket_addrs() {
        Ok(addrs) => addrs,
        Err(_) => return false,
    };
    for addr in addrs {
        if TcpStream::connect_timeout(&addr, CONNECT_TIMEOUT).is_ok() {
            return true;
        }
    }
    false
}

/// Returns `true` when the configured API backend is currently reachable.
///
/// Backs the header connectivity indicator (Req 1.5) and the "connectivity
/// restored" trigger for offline queue replay (Req 4.2).
#[tauri::command]
pub fn check_connectivity(app: AppHandle) -> Result<bool, String> {
    let api_url = settings::get_api_url(app)?;
    match parse_host_port(&api_url) {
        Some((host, port)) => Ok(is_reachable(&host, port)),
        None => Err(format!("Cannot parse backend URL: {api_url}")),
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn parses_http_with_explicit_port() {
        assert_eq!(
            parse_host_port("http://localhost:5000"),
            Some(("localhost".to_string(), 5000))
        );
    }

    #[test]
    fn parses_https_default_port() {
        assert_eq!(
            parse_host_port("https://api.tfvp.dev"),
            Some(("api.tfvp.dev".to_string(), 443))
        );
    }

    #[test]
    fn parses_http_default_port() {
        assert_eq!(
            parse_host_port("http://example.com"),
            Some(("example.com".to_string(), 80))
        );
    }

    #[test]
    fn strips_path_query_and_fragment() {
        assert_eq!(
            parse_host_port("https://api.tfvp.dev:8443/v1/health?x=1#frag"),
            Some(("api.tfvp.dev".to_string(), 8443))
        );
    }

    #[test]
    fn strips_userinfo() {
        assert_eq!(
            parse_host_port("http://user:pass@internal:9000/path"),
            Some(("internal".to_string(), 9000))
        );
    }

    #[test]
    fn rejects_unsupported_scheme() {
        assert_eq!(parse_host_port("ftp://example.com"), None);
    }

    #[test]
    fn rejects_missing_scheme() {
        assert_eq!(parse_host_port("localhost:5000"), None);
    }

    #[test]
    fn falls_back_to_default_port_for_non_numeric_port() {
        assert_eq!(
            parse_host_port("http://host:notaport"),
            Some(("host".to_string(), 80))
        );
    }
}

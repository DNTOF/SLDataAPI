// Copyright (C) 2026 DNT_OF
// SPDX-License-Identifier: Apache-2.0
// Original project: https://github.com/DNTOF/SLDataAPI

use std::io::Read;
use std::time::Duration;

use crate::error::{Error, Result};

pub const MAX_REDIRECTS: usize = 5;
pub const MAX_JSON_BYTES: usize = 2 * 1024 * 1024;
pub const MAX_CHECKSUM_BYTES: usize = 256 * 1024;
pub const MAX_ASSET_BYTES: usize = 32 * 1024 * 1024;
pub const USER_AGENT: &str = "SLDataAPI-Setup";

const ALLOWED_HOSTS: &[&str] = &[
    "api.github.com",
    "github.com",
    "objects.githubusercontent.com",
    "release-assets.githubusercontent.com",
    "github-releases.githubusercontent.com",
    "api.nuget.org",
    "www.nuget.org",
    "globalcdn.nuget.org",
];

#[derive(Clone)]
pub struct SafeHttp {
    allow_loopback_http: bool,
}

impl SafeHttp {
    pub fn new(allow_loopback_http: bool) -> Self {
        Self { allow_loopback_http }
    }

    pub fn from_environment() -> Result<Self> {
        let api = std::env::var("SLDATAAPI_SETUP_TEST_API_BASE").ok();
        let download = std::env::var("SLDATAAPI_SETUP_TEST_DOWNLOAD_BASE").ok();
        if api.as_deref().unwrap_or("").is_empty() && download.as_deref().unwrap_or("").is_empty() {
            return Ok(Self::new(false));
        }
        if !is_loopback_base(api.as_deref()) || !is_loopback_base(download.as_deref()) {
            return Err(Error::new("测试下载基址只允许本机回环 HTTP。"));
        }
        Ok(Self::new(true))
    }

    pub fn validate_url(&self, url: &str) -> Result<()> {
        let parsed = parse_url(url)?;
        if !parsed.userinfo.is_empty() {
            return Err(Error::new("URL 不允许包含用户信息"));
        }
        if self.allow_loopback_http && parsed.scheme == "http" && is_loopback_host(&parsed.host) {
            return Ok(());
        }
        if parsed.scheme != "https" {
            return Err(Error::new("仅允许 HTTPS"));
        }
        if parsed.port != 443 {
            return Err(Error::new("仅允许默认 HTTPS 端口"));
        }
        if parsed.host.is_empty() || parsed.host.parse::<std::net::IpAddr>().is_ok() {
            return Err(Error::new("主机名不合法"));
        }
        let host = parsed.host.to_ascii_lowercase();
        if ALLOWED_HOSTS.iter().any(|h| *h == host) || host.ends_with(".githubusercontent.com") {
            return Ok(());
        }
        Err(Error::new("主机名不在允许的下载白名单内"))
    }

    pub fn download(&self, url: &str, max_bytes: usize) -> Result<Vec<u8>> {
        let mut current = url.to_string();
        for _ in 0..=MAX_REDIRECTS {
            self.validate_url(&current)?;
            let agent = ureq::AgentBuilder::new()
                .timeout_connect(Duration::from_secs(15))
                .timeout_read(Duration::from_secs(30))
                .redirects(0)
                .user_agent(USER_AGENT)
                .build();
            let response = match agent.get(&current).call() {
                Ok(resp) => resp,
                Err(ureq::Error::Status(code, resp)) if (300..400).contains(&code) => resp,
                Err(ureq::Error::Status(code, _)) => {
                    return Err(Error::new(format!("下载失败（HTTP {code}）。")));
                }
                Err(err) => return Err(Error::new(format!("下载失败：{err}"))),
            };
            let status = response.status();
            if (300..400).contains(&status) {
                let location = response
                    .header("Location")
                    .ok_or_else(|| Error::new("下载重定向缺少 Location。"))?;
                current = resolve_redirect(&current, location)?;
                continue;
            }
            if !(200..300).contains(&status) {
                return Err(Error::new(format!("下载失败（HTTP {status}）。")));
            }
            if let Some(len) = response.header("Content-Length").and_then(|s| s.parse::<usize>().ok()) {
                if len > max_bytes {
                    return Err(Error::new("下载内容超过大小上限。"));
                }
            }
            let mut reader = response.into_reader();
            let mut buf = Vec::new();
            let mut chunk = [0u8; 8192];
            loop {
                let n = reader
                    .read(&mut chunk)
                    .map_err(|e| Error::new(format!("读取下载内容失败：{e}")))?;
                if n == 0 {
                    break;
                }
                if buf.len() + n > max_bytes {
                    return Err(Error::new("下载内容超过大小上限。"));
                }
                buf.extend_from_slice(&chunk[..n]);
            }
            return Ok(buf);
        }
        Err(Error::new("下载重定向次数过多。"))
    }
}

pub fn test_api_base() -> Option<String> {
    std::env::var("SLDATAAPI_SETUP_TEST_API_BASE")
        .ok()
        .filter(|s| !s.is_empty())
}

struct ParsedUrl {
    scheme: String,
    host: String,
    port: u16,
    userinfo: String,
}

fn parse_url(url: &str) -> Result<ParsedUrl> {
    let (scheme, rest) = url
        .split_once("://")
        .ok_or_else(|| Error::new("URL 无效"))?;
    let scheme = scheme.to_ascii_lowercase();
    let rest = rest.split(['?', '#']).next().unwrap_or(rest);
    let (authority, _) = rest.split_once('/').unwrap_or((rest, ""));
    let (userinfo, hostport) = match authority.rsplit_once('@') {
        Some((user, host)) => (user.to_string(), host),
        None => (String::new(), authority),
    };
    let (host, port) = if let Some((h, p)) = hostport.rsplit_once(':') {
        if h.contains(']') {
            (hostport.to_string(), default_port(&scheme))
        } else {
            (
                h.to_string(),
                p.parse::<u16>().map_err(|_| Error::new("URL 端口无效"))?,
            )
        }
    } else {
        (hostport.to_string(), default_port(&scheme))
    };
    Ok(ParsedUrl {
        scheme,
        host: host.trim_matches(['[', ']']).to_string(),
        port,
        userinfo,
    })
}

fn default_port(scheme: &str) -> u16 {
    if scheme == "https" {
        443
    } else {
        80
    }
}

fn is_loopback_host(host: &str) -> bool {
    host.eq_ignore_ascii_case("127.0.0.1")
        || host.eq_ignore_ascii_case("localhost")
        || host == "::1"
}

fn is_loopback_base(url: Option<&str>) -> bool {
    match url {
        None | Some("") => true,
        Some(value) => parse_url(value)
            .map(|p| p.scheme == "http" && is_loopback_host(&p.host))
            .unwrap_or(false),
    }
}

fn resolve_redirect(current: &str, location: &str) -> Result<String> {
    if location.contains("://") {
        return Ok(location.to_string());
    }
    let parsed = parse_url(current)?;
    if location.starts_with('/') {
        let port = if (parsed.scheme == "https" && parsed.port == 443)
            || (parsed.scheme == "http" && parsed.port == 80)
        {
            String::new()
        } else {
            format!(":{}", parsed.port)
        };
        return Ok(format!("{}://{}{}{}", parsed.scheme, parsed.host, port, location));
    }
    Err(Error::new("不支持的相对重定向。"))
}

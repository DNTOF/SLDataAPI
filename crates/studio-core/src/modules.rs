//! Module installation detection, SHA-256 verification, and release asset fetching.

use std::collections::BTreeMap;
use std::fs;
use std::io::Read;
use std::path::{Component, Path, PathBuf};
use std::time::Duration;

use serde::{Deserialize, Serialize};
use sha2::{Digest, Sha256};

use crate::backup::atomic_write_bytes;
use crate::detect::DetectedEnv;
use crate::schema::{ModuleSchema, StudioSchema};
use crate::{StudioError, StudioResult};

const MAX_LOCAL_HASH_BYTES: u64 = 64 * 1024 * 1024;
const MAX_DOWNLOAD_BYTES: usize = 64 * 1024 * 1024;
const USER_AGENT: &str = "sldataapi-config-studio/0.1 (DNTOF)";

/// Runtime detection and checksum state for a single module/plugin.
#[derive(Debug, Clone, PartialEq, Eq, Serialize, Deserialize)]
pub struct ModuleRuntimeState {
    pub id: String,
    pub installed: bool,
    pub detected_file: Option<PathBuf>,
    pub version_hint: Option<String>,
    pub last_sha256: Option<String>,
    pub status_message: String,
}

/// Result of fetching and verifying a prebuilt module asset.
#[derive(Debug, Clone, PartialEq, Eq, Serialize, Deserialize)]
pub struct FetchReport {
    pub module_id: String,
    pub release_tag: String,
    pub asset_name: String,
    pub download_url: String,
    pub target_path: Option<PathBuf>,
    pub sha256: String,
    pub checksum_verified: bool,
    pub size_bytes: usize,
    pub simulated: bool,
    pub message: String,
}

/// Release asset descriptor returned by the GitHub Releases API.
#[derive(Debug, Clone, PartialEq, Eq, Serialize, Deserialize)]
pub struct ReleaseAsset {
    pub name: String,
    pub browser_download_url: String,
    #[serde(default)]
    pub size: u64,
}

#[derive(Debug, Deserialize)]
struct GithubRelease {
    tag_name: String,
    #[serde(default)]
    assets: Vec<ReleaseAsset>,
}

/// Computes the lowercase hex SHA-256 digest of `bytes`.
pub fn compute_sha256(bytes: &[u8]) -> String {
    let mut hasher = Sha256::new();
    hasher.update(bytes);
    hex::encode(hasher.finalize())
}

/// Verifies that the SHA-256 digest of `bytes` matches `expected_hex` (case-insensitive).
///
/// Accepts either a raw 64-character hex digest or standard `sha256sum` output (`<hex>  <file>`).
pub fn verify_sha256(bytes: &[u8], expected_hex: &str) -> StudioResult<String> {
    let expected_token = expected_hex
        .split_whitespace()
        .next()
        .unwrap_or("")
        .trim()
        .to_ascii_lowercase();

    let actual = compute_sha256(bytes);
    if expected_token.len() != 64 || !expected_token.bytes().all(|b| b.is_ascii_hexdigit()) {
        return Err(StudioError::ChecksumMismatch {
            expected: expected_token,
            actual,
        });
    }

    if actual != expected_token {
        return Err(StudioError::ChecksumMismatch {
            expected: expected_token,
            actual,
        });
    }

    Ok(actual)
}

/// Detects which modules from `schema` are currently installed in `env`.
///
/// - In demo mode, all 9 modules are marked as installed with a simulated status note.
/// - In real mode, scans `plugins/global/` and `plugins/global/modules/` for `.dll` files
///   whose filename starts with `module.asset_prefix` (case-insensitive).
pub fn detect_installed_modules(
    env: &DetectedEnv,
    schema: &StudioSchema,
) -> BTreeMap<String, ModuleRuntimeState> {
    let mut states = BTreeMap::new();

    if env.demo_mode {
        for module in &schema.modules {
            states.insert(
                module.id.clone(),
                ModuleRuntimeState {
                    id: module.id.clone(),
                    installed: true,
                    detected_file: None,
                    version_hint: Some("demo".to_string()),
                    last_sha256: None,
                    status_message: "演示模式伪加载（可切换模拟安装状态）".to_string(),
                },
            );
        }
        return states;
    }

    // Scan the locked server port directory first, then fall back to plugins/global.
    let mut scan_dirs = Vec::new();
    for plugins_dir in env.plugin_scan_dirs() {
        scan_dirs.push(plugins_dir.clone());
        scan_dirs.push(plugins_dir.join("modules"));
    }

    let scan_label = scan_dirs
        .iter()
        .map(|d| d.display().to_string())
        .collect::<Vec<_>>()
        .join(" 或 ");

    for module in &schema.modules {
        let detected = find_module_dll(&scan_dirs, &module.asset_prefix);
        if let Some(path) = detected {
            let file_name = path
                .file_name()
                .and_then(|n| n.to_str())
                .unwrap_or("unknown.dll")
                .to_string();
            let version_hint = extract_version_hint(&file_name);
            let last_sha256 = hash_file_if_reasonable(&path);
            states.insert(
                module.id.clone(),
                ModuleRuntimeState {
                    id: module.id.clone(),
                    installed: true,
                    detected_file: Some(path.clone()),
                    version_hint,
                    last_sha256,
                    status_message: format!("已检测到本地模块：{}", path.display()),
                },
            );
        } else {
            states.insert(
                module.id.clone(),
                ModuleRuntimeState {
                    id: module.id.clone(),
                    installed: false,
                    detected_file: None,
                    version_hint: None,
                    last_sha256: None,
                    status_message: format!(
                        "未在 {} 中检测到以 {} 开头的 .dll",
                        scan_label, module.asset_prefix
                    ),
                },
            );
        }
    }

    states
}

fn find_module_dll(dirs: &[PathBuf], asset_prefix: &str) -> Option<PathBuf> {
    let prefix_lower = asset_prefix.to_ascii_lowercase();

    // Directory order is the priority order (server port directory before global);
    // files are sorted by name only within the same directory.
    for dir in dirs {
        let Ok(entries) = fs::read_dir(dir) else {
            continue;
        };
        let mut matches: Vec<(String, PathBuf)> = Vec::new();
        for entry in entries.filter_map(Result::ok) {
            let path = entry.path();
            if !path.is_file() {
                continue;
            }
            let Some(name) = path.file_name().and_then(|n| n.to_str()) else {
                continue;
            };
            let lower = name.to_ascii_lowercase();
            if lower.starts_with(&prefix_lower) && lower.ends_with(".dll") {
                matches.push((lower, path));
            }
        }
        matches.sort();
        if let Some((_, path)) = matches.into_iter().next() {
            return Some(path);
        }
    }

    None
}

fn extract_version_hint(file_name: &str) -> Option<String> {
    let lower = file_name.to_ascii_lowercase();
    if lower.contains("15.0") || lower.contains("sl15") || lower.contains("labapi2") {
        Some("15.0".to_string())
    } else if lower.contains("14.x")
        || lower.contains("14.")
        || lower.contains("sl14")
        || lower.contains("labapi1")
    {
        Some("14.x".to_string())
    } else {
        None
    }
}

fn hash_file_if_reasonable(path: &Path) -> Option<String> {
    let meta = fs::metadata(path).ok()?;
    if meta.len() > MAX_LOCAL_HASH_BYTES {
        return None;
    }
    let bytes = fs::read(path).ok()?;
    Some(compute_sha256(&bytes))
}

/// Validates that a remote release asset name is a plain single filename (no path traversal,
/// directory separators, drive prefixes, NUL bytes, or control characters).
pub fn is_safe_asset_file_name(name: &str) -> bool {
    if name.is_empty() || name.len() > 255 {
        return false;
    }
    if name.contains('/') || name.contains('\\') || name.contains(':') || name.contains("..") {
        return false;
    }
    if name.chars().any(|c| c.is_control() || c == '\0') {
        return false;
    }
    let mut comps = Path::new(name).components();
    matches!(comps.next(), Some(Component::Normal(_))) && comps.next().is_none()
}

/// Validates that a GitHub repository identifier has strict `owner/name` syntax.
pub fn is_valid_github_repo(repo: &str) -> bool {
    let mut parts = repo.split('/');
    let (Some(owner), Some(name), None) = (parts.next(), parts.next(), parts.next()) else {
        return false;
    };
    let valid_part = |s: &str| {
        !s.is_empty()
            && s != "."
            && s != ".."
            && s.bytes()
                .all(|b| b.is_ascii_alphanumeric() || matches!(b, b'-' | b'_' | b'.'))
    };
    valid_part(owner) && valid_part(name)
}

/// Validates that a module/checksum download URL uses HTTPS and points exclusively to an
/// official GitHub release download host (rejects plain HTTP, userinfo, and third-party hosts).
pub fn is_allowed_github_https_url(url: &str) -> bool {
    let Some(rest) = url.strip_prefix("https://") else {
        return false;
    };
    if rest.is_empty() || rest.chars().any(|c| c.is_control() || c.is_whitespace()) {
        return false;
    }
    let authority = rest.split(['/', '?', '#']).next().unwrap_or("");
    if authority.is_empty() || authority.contains('@') {
        return false;
    }
    let host = match authority.split_once(':') {
        Some((h, port)) => {
            if port != "443" {
                return false;
            }
            h
        }
        None => authority,
    };
    let host_lower = host.to_ascii_lowercase();
    matches!(
        host_lower.as_str(),
        "github.com"
            | "api.github.com"
            | "objects.githubusercontent.com"
            | "release-assets.githubusercontent.com"
            | "github-releases.githubusercontent.com"
    )
}

/// Selects the best matching `.dll` or `.zip` release asset for `asset_prefix`
/// and the auto-detected game version (`is_15`).
pub fn select_release_asset<'a>(
    assets: &'a [ReleaseAsset],
    asset_prefix: &str,
    is_15: bool,
) -> Option<&'a ReleaseAsset> {
    let prefix_lower = asset_prefix.to_ascii_lowercase();
    let mut best: Option<(i32, &ReleaseAsset)> = None;

    for asset in assets {
        if !is_safe_asset_file_name(&asset.name) {
            continue;
        }
        let lower = asset.name.to_ascii_lowercase();
        if !lower.starts_with(&prefix_lower) {
            continue;
        }
        let is_dll = lower.ends_with(".dll");
        let is_zip = lower.ends_with(".zip");
        if !is_dll && !is_zip {
            continue;
        }
        if lower.ends_with(".sha256") || lower.ends_with(".sha256.txt") {
            continue;
        }

        let has_15 = lower.contains("15.0")
            || lower.contains("15.x")
            || lower.contains("sl15")
            || lower.contains("labapi2");
        let has_14 = lower.contains("14.")
            || lower.contains("14x")
            || lower.contains("sl14")
            || lower.contains("labapi1");

        let mut score: i32 = 0;
        if is_dll {
            score += 20;
        } else if is_zip {
            score += 10;
        }

        if is_15 {
            if has_15 && !has_14 {
                score += 50;
            } else if has_14 && !has_15 {
                score -= 50;
            }
        } else if has_14 && !has_15 {
            score += 50;
        } else if has_15 && !has_14 {
            score -= 50;
        }

        // Exact prefix match (e.g. `HitINF.dll`) beats unrelated longer prefixes.
        let rest = &lower[prefix_lower.len()..];
        if rest.starts_with('.') || rest.starts_with('-') || rest.starts_with('_') {
            score += 5;
        }

        match best {
            None => best = Some((score, asset)),
            Some((best_score, _)) if score > best_score => best = Some((score, asset)),
            _ => {}
        }
    }

    best.map(|(_, asset)| asset)
}

/// Finds an accompanying `.sha256` checksum asset for a selected release asset.
pub fn select_checksum_asset<'a>(
    assets: &'a [ReleaseAsset],
    primary_asset_name: &str,
) -> Option<&'a ReleaseAsset> {
    let target_lower = primary_asset_name.to_ascii_lowercase();
    let exact_sha = format!("{target_lower}.sha256");
    let exact_sha_txt = format!("{target_lower}.sha256.txt");

    assets.iter().find(|asset| {
        let lower = asset.name.to_ascii_lowercase();
        lower == exact_sha || lower == exact_sha_txt
    })
}

/// Fetches a prebuilt module asset and verifies its SHA-256 checksum.
///
/// - In demo mode, performs a simulated fetch in memory, computes and verifies a real
///   SHA-256 digest, and never writes to disk.
/// - In real mode, queries the GitHub Releases API (`releases/latest`) for `module.repo`,
///   downloads the matched asset and optional `.sha256` file, validates the digest when
///   available, and atomically writes the asset into the target plugins directory.
pub fn fetch_module_asset(env: &DetectedEnv, module: &ModuleSchema) -> StudioResult<FetchReport> {
    if env.demo_mode {
        let ver_tag = if env.is_15 { "15.0" } else { "14.x" };
        let simulated_payload = format!(
            "DEMO_ASSET:{}:{}:{}:{}\n",
            module.id, module.asset_prefix, module.repo, ver_tag
        );
        let bytes = simulated_payload.into_bytes();
        let expected = compute_sha256(&bytes);
        let verified = verify_sha256(&bytes, &expected)?;
        let asset_name = format!("{}-{ver_tag}.dll", module.asset_prefix);
        let download_url = format!("{}/latest/download/{asset_name}", module.releases);
        let message = format!(
            "演示模式模拟拉取 {asset_name} 并通过 SHA-256 校验（{}…，未写入磁盘）",
            &verified[..12]
        );

        return Ok(FetchReport {
            module_id: module.id.clone(),
            release_tag: format!("demo-{ver_tag}"),
            asset_name,
            download_url,
            target_path: None,
            sha256: verified,
            checksum_verified: true,
            size_bytes: bytes.len(),
            simulated: true,
            message,
        });
    }

    let plugins_root = env
        .plugins_dir
        .as_deref()
        .or(env.plugins_global_dir.as_deref())
        .ok_or_else(|| StudioError::OperationNotAllowed("未检测到插件目录".to_string()))?;

    let target_dir = if module.is_submodule() {
        plugins_root.join("modules")
    } else {
        plugins_root.to_path_buf()
    };

    if !is_valid_github_repo(&module.repo) {
        return Err(StudioError::OperationNotAllowed(format!(
            "模块仓库标识格式非法：{}",
            module.repo
        )));
    }

    let api_url = format!("https://api.github.com/repos/{}/releases/latest", module.repo);
    let agent = ureq::AgentBuilder::new()
        .timeout_connect(Duration::from_secs(10))
        .timeout_read(Duration::from_secs(30))
        .redirects(5)
        .build();

    let release: GithubRelease = agent
        .get(&api_url)
        .set("User-Agent", USER_AGENT)
        .set("Accept", "application/vnd.github+json")
        .call()
        .map_err(|e| StudioError::Network(format!("请求 {api_url} 失败：{e}")))?
        .into_json()
        .map_err(|e| StudioError::Network(format!("解析 GitHub Release JSON 失败：{e}")))?;

    let asset = select_release_asset(&release.assets, &module.asset_prefix, env.is_15)
        .ok_or_else(|| {
            StudioError::AssetNotFound(format!(
                "仓库 {} ({}) 中未找到匹配 {} 的 .dll/.zip 资产",
                module.repo, release.tag_name, module.asset_prefix
            ))
        })?;

    if !is_safe_asset_file_name(&asset.name) {
        return Err(StudioError::OperationNotAllowed(format!(
            "远端资产文件名包含非法路径字符：{}",
            asset.name
        )));
    }

    let bytes = download_bytes(&agent, &asset.browser_download_url)?;

    let (sha256, checksum_verified) =
        if let Some(sha_asset) = select_checksum_asset(&release.assets, &asset.name) {
            let sha_bytes = download_bytes(&agent, &sha_asset.browser_download_url)?;
            let expected_text = String::from_utf8(sha_bytes)
                .map_err(|e| StudioError::Network(format!("校验文件不是有效 UTF-8：{e}")))?;
            let verified = verify_sha256(&bytes, &expected_text)?;
            (verified, true)
        } else {
            (compute_sha256(&bytes), false)
        };

    let target_path = target_dir.join(&asset.name);
    atomic_write_bytes(&target_path, &bytes)?;

    let short_hash = &sha256[..12];
    let message = if checksum_verified {
        format!(
            "已下载 {} ({}) 并通过 SHA-256 校验（{short_hash}…），已写入 {}",
            asset.name,
            release.tag_name,
            target_path.display()
        )
    } else {
        format!(
            "已下载 {} ({})，发布页未提供 .sha256 文件，已记录本地摘要（{short_hash}…），已写入 {}",
            asset.name,
            release.tag_name,
            target_path.display()
        )
    };

    Ok(FetchReport {
        module_id: module.id.clone(),
        release_tag: release.tag_name,
        asset_name: asset.name.clone(),
        download_url: asset.browser_download_url.clone(),
        target_path: Some(target_path),
        sha256,
        checksum_verified,
        size_bytes: bytes.len(),
        simulated: false,
        message,
    })
}

fn download_bytes(agent: &ureq::Agent, url: &str) -> StudioResult<Vec<u8>> {
    if !is_allowed_github_https_url(url) {
        return Err(StudioError::OperationNotAllowed(format!(
            "拒绝从非官方 HTTPS 地址下载资产：{url}"
        )));
    }

    let response = agent
        .get(url)
        .set("User-Agent", USER_AGENT)
        .call()
        .map_err(|e| StudioError::Network(format!("下载 {url} 失败：{e}")))?;

    let final_url = response.get_url().to_string();
    if !is_allowed_github_https_url(&final_url) {
        return Err(StudioError::OperationNotAllowed(format!(
            "拒绝重定向到非官方 HTTPS 地址：{final_url}"
        )));
    }

    let mut buffer = Vec::new();
    response
        .into_reader()
        .take((MAX_DOWNLOAD_BYTES + 1) as u64)
        .read_to_end(&mut buffer)?;

    if buffer.len() > MAX_DOWNLOAD_BYTES {
        return Err(StudioError::Network(format!(
            "下载资产超过大小上限（{MAX_DOWNLOAD_BYTES} 字节）：{url}"
        )));
    }

    Ok(buffer)
}

#[cfg(test)]
mod tests {
    use super::*;
    use crate::detect::auto_detect;
    use std::time::{SystemTime, UNIX_EPOCH};

    struct TempDir(PathBuf);

    impl TempDir {
        fn new(prefix: &str) -> Self {
            let nanos = SystemTime::now()
                .duration_since(UNIX_EPOCH)
                .expect("clock")
                .as_nanos();
            let dir = std::env::temp_dir().join(format!(
                "studio-core-mod-{prefix}-{}-{nanos}",
                std::process::id()
            ));
            fs::create_dir_all(&dir).expect("create temp dir");
            Self(dir)
        }

        fn path(&self) -> &Path {
            &self.0
        }
    }

    impl Drop for TempDir {
        fn drop(&mut self) {
            let _ = fs::remove_dir_all(&self.0);
        }
    }

    #[test]
    fn sha256_compute_and_verify() {
        let data = b"hello world";
        let expected = "b94d27b9934d3e08a52e52d7da7dabfac484efe37a5380ee9088f7ace2efcde9";
        assert_eq!(compute_sha256(data), expected);

        // Case-insensitive and sha256sum `<hash>  <filename>` format pass.
        assert_eq!(verify_sha256(data, expected).unwrap(), expected);
        assert_eq!(
            verify_sha256(data, &expected.to_ascii_uppercase()).unwrap(),
            expected
        );
        assert_eq!(
            verify_sha256(data, &format!("{expected}  HitINF.dll\n")).unwrap(),
            expected
        );

        // Mismatch and malformed hex fail.
        let wrong = "0".repeat(64);
        assert!(matches!(
            verify_sha256(data, &wrong),
            Err(StudioError::ChecksumMismatch { .. })
        ));
        assert!(matches!(
            verify_sha256(data, "not-a-valid-hash"),
            Err(StudioError::ChecksumMismatch { .. })
        ));
    }

    #[test]
    fn demo_mode_loads_all_nine_and_simulates_fetch() {
        let schema = StudioSchema::load_embedded().unwrap();
        let env = auto_detect(None, true);
        let states = detect_installed_modules(&env, &schema);
        assert_eq!(states.len(), 9);
        assert!(states.values().all(|s| s.installed));

        let module = schema.module_by_id("replay").unwrap();
        let report = fetch_module_asset(&env, module).unwrap();
        assert!(report.simulated);
        assert!(report.checksum_verified);
        assert!(report.target_path.is_none());
        assert_eq!(report.sha256.len(), 64);
    }

    #[test]
    fn real_mode_detects_installed_dlls() {
        let tmp = TempDir::new("dll");
        let plugins_global = tmp.path().join("plugins").join("global");
        let plugins_modules = plugins_global.join("modules");
        let configs = tmp.path().join("configs").join("global");
        fs::create_dir_all(&plugins_modules).unwrap();
        fs::create_dir_all(&configs).unwrap();

        fs::write(plugins_modules.join("SLDataAPI.Module.Replay-15.0.dll"), b"replay-bin").unwrap();
        fs::write(plugins_global.join("HitINF-15.0.dll"), b"hitinf-bin").unwrap();

        let schema = StudioSchema::load_embedded().unwrap();
        let env = auto_detect(Some(tmp.path()), false);
        let states = detect_installed_modules(&env, &schema);

        assert!(states["replay"].installed);
        assert_eq!(states["replay"].version_hint.as_deref(), Some("15.0"));
        assert!(states["replay"].last_sha256.is_some());

        assert!(states["hitinf"].installed);
        assert!(!states["danger"].installed);
        assert!(!states["echo"].installed);
        assert!(!states["webdav"].installed);
        assert!(!states["displaykit"].installed);
        assert!(!states["map"].installed);
        assert!(!states["slplayer"].installed);
        assert!(!states["reports"].installed);
    }

    #[test]
    fn release_asset_selection_prefers_matching_version_and_checksum() {
        let assets = vec![
            ReleaseAsset {
                name: "SLDataAPI.Module.Replay-14.x.dll".into(),
                browser_download_url: "https://example.com/14.dll".into(),
                size: 100,
            },
            ReleaseAsset {
                name: "SLDataAPI.Module.Replay-15.0.dll".into(),
                browser_download_url: "https://example.com/15.dll".into(),
                size: 100,
            },
            ReleaseAsset {
                name: "SLDataAPI.Module.Replay-15.0.dll.sha256".into(),
                browser_download_url: "https://example.com/15.dll.sha256".into(),
                size: 64,
            },
        ];

        let pick15 = select_release_asset(&assets, "SLDataAPI.Module.Replay", true).unwrap();
        assert_eq!(pick15.name, "SLDataAPI.Module.Replay-15.0.dll");

        let pick14 = select_release_asset(&assets, "SLDataAPI.Module.Replay", false).unwrap();
        assert_eq!(pick14.name, "SLDataAPI.Module.Replay-14.x.dll");

        let sha = select_checksum_asset(&assets, &pick15.name).unwrap();
        assert_eq!(sha.name, "SLDataAPI.Module.Replay-15.0.dll.sha256");
    }

    #[test]
    fn remote_asset_name_repo_and_download_url_guards_reject_unsafe_inputs() {
        assert!(is_safe_asset_file_name("SLDataAPI.Module.Replay-15.0.dll"));
        assert!(!is_safe_asset_file_name("../evil.dll"));
        assert!(!is_safe_asset_file_name("SLDataAPI.Module.Replay/../../evil.dll"));
        assert!(!is_safe_asset_file_name("sub\\SLDataAPI.Module.Replay.dll"));
        assert!(!is_safe_asset_file_name("C:evil.dll"));
        assert!(!is_safe_asset_file_name("evil\0.dll"));

        assert!(is_valid_github_repo("DNTOF/SLDataAPI"));
        assert!(!is_valid_github_repo("DNTOF/SLDataAPI/extra"));
        assert!(!is_valid_github_repo("../evil"));
        assert!(!is_valid_github_repo("DNTOF/.."));

        assert!(is_allowed_github_https_url(
            "https://github.com/DNTOF/SLDataAPI/releases/download/v1/a.dll"
        ));
        assert!(is_allowed_github_https_url(
            "https://objects.githubusercontent.com/github-production-release-asset/foo"
        ));
        assert!(!is_allowed_github_https_url(
            "http://github.com/DNTOF/SLDataAPI/releases/download/v1/a.dll"
        ));
        assert!(!is_allowed_github_https_url(
            "https://evil.example.com/a.dll"
        ));
        assert!(!is_allowed_github_https_url(
            "https://github.com@evil.example.com/a.dll"
        ));
        assert!(!is_allowed_github_https_url(
            "https://github.com:8443/DNTOF/SLDataAPI/a.dll"
        ));

        let traversal_assets = vec![ReleaseAsset {
            name: "SLDataAPI.Module.Replay/../../pwn.dll".into(),
            browser_download_url: "https://github.com/DNTOF/SLDataAPI/releases/download/v1/pwn.dll"
                .into(),
            size: 10,
        }];
        assert!(select_release_asset(&traversal_assets, "SLDataAPI.Module.Replay", true).is_none());
    }
}

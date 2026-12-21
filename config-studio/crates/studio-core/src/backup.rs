//! Atomic configuration writes with timestamped `.bak` backups and rollback helpers.

use std::fs::{self, File, OpenOptions};
use std::io::Write;
use std::path::{Path, PathBuf};
use std::sync::atomic::{AtomicU64, Ordering};

use chrono::Local;
use serde::{Deserialize, Serialize};

use crate::{StudioError, StudioResult};

static TEMP_COUNTER: AtomicU64 = AtomicU64::new(0);

fn reject_if_symlink(path: &Path) -> StudioResult<()> {
    if let Ok(meta) = fs::symlink_metadata(path) {
        if meta.file_type().is_symlink() {
            return Err(StudioError::OperationNotAllowed(format!(
                "拒绝读写符号链接目标：{}",
                path.display()
            )));
        }
    }
    Ok(())
}

/// Metadata describing a single `.bak` backup file on disk.
#[derive(Debug, Clone, PartialEq, Eq, Serialize, Deserialize)]
pub struct BackupEntry {
    pub file_id: String,
    pub backup_path: PathBuf,
    pub file_name: String,
    pub timestamp_label: String,
    pub size_bytes: u64,
}

/// Atomically writes `new_content` to `target_path`, backing up any existing file first.
pub fn write_with_backup(target_path: &Path, new_content: &str) -> StudioResult<Option<BackupEntry>> {
    let inferred_id = target_path
        .parent()
        .and_then(|p| p.file_name())
        .and_then(|n| n.to_str())
        .unwrap_or("config")
        .to_ascii_lowercase();
    write_with_backup_for_file(&inferred_id, target_path, new_content)
}

/// Atomically writes `new_content` to `target_path` for `file_id`, saving a `.bak` copy
/// if the destination already exists.
///
/// Backup filenames use `<filename>.<YYYYMMDD-HHMMSS>.bak`, appending `-1`, `-2`, ...
/// before `.bak` on same-second collisions.
pub fn write_with_backup_for_file(
    file_id: &str,
    target_path: &Path,
    new_content: &str,
) -> StudioResult<Option<BackupEntry>> {
    let parent = target_path.parent().unwrap_or_else(|| Path::new("."));
    if !parent.as_os_str().is_empty() {
        reject_if_symlink(parent)?;
        fs::create_dir_all(parent)?;
    }
    reject_if_symlink(target_path)?;

    let backup_entry = if target_path.is_file() {
        let base_name = target_path
            .file_name()
            .and_then(|n| n.to_str())
            .unwrap_or("config.yml");
        let stamp = Local::now().format("%Y%m%d-%H%M%S").to_string();
        let (backup_path, timestamp_label) = allocate_backup_path(parent, base_name, &stamp);
        let existing_bytes = fs::read(target_path)?;
        atomic_write_bytes(&backup_path, &existing_bytes)?;
        let size_bytes = existing_bytes.len() as u64;
        let file_name = backup_path
            .file_name()
            .and_then(|n| n.to_str())
            .unwrap_or_default()
            .to_string();
        Some(BackupEntry {
            file_id: file_id.to_string(),
            backup_path,
            file_name,
            timestamp_label,
            size_bytes,
        })
    } else {
        None
    };

    atomic_write_bytes(target_path, new_content.as_bytes())?;
    Ok(backup_entry)
}

/// Writes `bytes` atomically to `target_path` using a sibling temporary file and rename.
/// Refuses symbolic link targets and restricts file permissions to owner-only (`0600`) on Unix.
pub(crate) fn atomic_write_bytes(target_path: &Path, bytes: &[u8]) -> StudioResult<()> {
    let parent = target_path.parent().unwrap_or_else(|| Path::new("."));
    if !parent.as_os_str().is_empty() {
        reject_if_symlink(parent)?;
        fs::create_dir_all(parent)?;
    }
    reject_if_symlink(target_path)?;

    let base_name = target_path
        .file_name()
        .and_then(|n| n.to_str())
        .unwrap_or("file");
    let temp_path = allocate_temp_path(parent, base_name);

    let write_res = (|| -> StudioResult<()> {
        let mut file = open_unique_temp(&temp_path)?;
        file.write_all(bytes)?;
        file.sync_all()?;
        drop(file);
        reject_if_symlink(target_path)?;
        replace_file(&temp_path, target_path)?;
        Ok(())
    })();

    if write_res.is_err() {
        let _ = fs::remove_file(&temp_path);
    }

    write_res
}

fn open_unique_temp(path: &Path) -> std::io::Result<File> {
    let mut opts = OpenOptions::new();
    opts.write(true).create_new(true);
    #[cfg(unix)]
    {
        use std::os::unix::fs::OpenOptionsExt;
        opts.mode(0o600);
    }
    opts.open(path)
}

fn allocate_temp_path(parent: &Path, base_name: &str) -> PathBuf {
    let pid = std::process::id();
    loop {
        let seq = TEMP_COUNTER.fetch_add(1, Ordering::Relaxed);
        let candidate = parent.join(format!(".{base_name}.tmp-{pid}-{seq}"));
        if !candidate.exists() {
            return candidate;
        }
    }
}

fn replace_file(temp_path: &Path, target_path: &Path) -> std::io::Result<()> {
    #[cfg(target_os = "windows")]
    {
        if let Err(err) = fs::rename(temp_path, target_path) {
            if target_path.exists() {
                let _ = fs::remove_file(target_path);
                fs::rename(temp_path, target_path)?;
            } else {
                return Err(err);
            }
        }
        Ok(())
    }

    #[cfg(not(target_os = "windows"))]
    {
        fs::rename(temp_path, target_path)
    }
}

fn allocate_backup_path(parent: &Path, base_name: &str, stamp: &str) -> (PathBuf, String) {
    let first = parent.join(format!("{base_name}.{stamp}.bak"));
    if !first.exists() {
        return (first, stamp.to_string());
    }

    let mut seq: u32 = 1;
    loop {
        let label = format!("{stamp}-{seq}");
        let candidate = parent.join(format!("{base_name}.{label}.bak"));
        if !candidate.exists() {
            return (candidate, label);
        }
        seq = seq.saturating_add(1);
    }
}

/// Lists all `.bak` backups corresponding to `configs_dir.join(rel_path)`,
/// sorted newest-first.
pub fn list_backups(configs_dir: &Path, file_id: &str, rel_path: &str) -> Vec<BackupEntry> {
    let target_path = configs_dir.join(rel_path);
    let Some(parent) = target_path.parent() else {
        return Vec::new();
    };
    let Some(base_name) = target_path.file_name().and_then(|n| n.to_str()) else {
        return Vec::new();
    };

    let prefix = format!("{base_name}.");
    let suffix = ".bak";

    let Ok(read_dir) = fs::read_dir(parent) else {
        return Vec::new();
    };

    let mut entries = Vec::new();
    for item in read_dir.filter_map(Result::ok) {
        let path = item.path();
        if fs::symlink_metadata(&path)
            .map(|m| m.file_type().is_symlink())
            .unwrap_or(true)
        {
            continue;
        }
        if !path.is_file() {
            continue;
        }
        let Some(file_name) = path.file_name().and_then(|n| n.to_str()) else {
            continue;
        };
        if !file_name.starts_with(&prefix) || !file_name.ends_with(suffix) {
            continue;
        }
        let middle_start = prefix.len();
        let middle_end = file_name.len() - suffix.len();
        if middle_start >= middle_end {
            continue;
        }
        let label = file_name[middle_start..middle_end].to_string();
        let file_name_owned = file_name.to_string();
        let size_bytes = item.metadata().map(|m| m.len()).unwrap_or(0);
        entries.push(BackupEntry {
            file_id: file_id.to_string(),
            backup_path: path,
            file_name: file_name_owned,
            timestamp_label: label,
            size_bytes,
        });
    }

    entries.sort_by(|a, b| {
        parse_timestamp_sort_key(&b.timestamp_label)
            .cmp(&parse_timestamp_sort_key(&a.timestamp_label))
            .then_with(|| b.file_name.cmp(&a.file_name))
    });

    entries
}

/// Parses `<YYYYMMDD-HHMMSS>` or `<YYYYMMDD-HHMMSS>-<seq>` into a sortable tuple.
pub(crate) fn parse_timestamp_sort_key(label: &str) -> (&str, u64) {
    // Expected base timestamp length is 15 (`YYYYMMDD-HHMMSS`).
    if label.len() > 16 && label.as_bytes()[15] == b'-' {
        if let Ok(seq) = label[16..].parse::<u64>() {
            return (&label[..15], seq);
        }
    }
    (label, 0)
}

/// Reads the full UTF-8 content of a `.bak` backup file for preview or rollback.
pub fn read_backup(path: &Path) -> StudioResult<String> {
    reject_if_symlink(path)?;
    Ok(fs::read_to_string(path)?)
}

#[cfg(test)]
mod tests {
    use super::*;
    use std::time::{SystemTime, UNIX_EPOCH};

    struct TempDir(PathBuf);

    impl TempDir {
        fn new(prefix: &str) -> Self {
            let nanos = SystemTime::now()
                .duration_since(UNIX_EPOCH)
                .expect("clock")
                .as_nanos();
            let dir = std::env::temp_dir().join(format!(
                "studio-core-backup-{prefix}-{}-{nanos}",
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
    fn write_creates_collision_safe_backups_and_lists_descending() {
        let tmp = TempDir::new("cycle");
        let target = tmp.path().join("SLDataAPI").join("config.yml");

        // First write creates the file with no backup.
        let b0 = write_with_backup_for_file("sldata", &target, "http_port: 8081\n").unwrap();
        assert!(b0.is_none());
        assert_eq!(fs::read_to_string(&target).unwrap(), "http_port: 8081\n");

        // Second write backs up v1.
        let b1 = write_with_backup_for_file("sldata", &target, "http_port: 8082\n")
            .unwrap()
            .expect("first backup");
        assert_eq!(read_backup(&b1.backup_path).unwrap(), "http_port: 8081\n");

        // Third write backs up v2 (same-second collision suffix handled automatically).
        let b2 = write_with_backup_for_file("sldata", &target, "http_port: 8083\n")
            .unwrap()
            .expect("second backup");
        assert_ne!(b1.backup_path, b2.backup_path);
        assert_eq!(read_backup(&b2.backup_path).unwrap(), "http_port: 8082\n");

        let list = list_backups(tmp.path(), "sldata", "SLDataAPI/config.yml");
        assert_eq!(list.len(), 2);
        // Newest backup (v2) must come first.
        assert_eq!(list[0].backup_path, b2.backup_path);
        assert_eq!(list[1].backup_path, b1.backup_path);
    }

    #[cfg(unix)]
    #[test]
    fn write_and_read_reject_symlinks_and_set_owner_only_permissions() {
        use std::os::unix::fs::{symlink, PermissionsExt};

        let tmp = TempDir::new("sec");
        let target = tmp.path().join("SLDataAPI").join("config.yml");
        let _ = write_with_backup_for_file("sldata", &target, "verify_token: secret\n").unwrap();
        let mode = fs::metadata(&target).unwrap().permissions().mode() & 0o777;
        assert_eq!(mode, 0o600);

        let b1 = write_with_backup_for_file("sldata", &target, "verify_token: secret2\n")
            .unwrap()
            .expect("backup");
        let bak_mode = fs::metadata(&b1.backup_path)
            .unwrap()
            .permissions()
            .mode()
            & 0o777;
        assert_eq!(bak_mode, 0o600);

        let victim = tmp.path().join("victim.txt");
        fs::write(&victim, "intact").unwrap();
        let sym = tmp.path().join("SLDataAPI").join("apikey.config");
        symlink(&victim, &sym).unwrap();
        assert!(write_with_backup_for_file("apikey", &sym, "overwrite").is_err());
        assert!(read_backup(&sym).is_err());
        assert_eq!(fs::read_to_string(&victim).unwrap(), "intact");
    }
}

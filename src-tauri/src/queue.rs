use serde::{Deserialize, Serialize};
use sha2::{Digest, Sha256};
use std::collections::HashSet;
use std::fs::{self, File};
use std::io::{BufReader, Read};
use std::path::{Path, PathBuf};

const VIDEO_EXTS: &[&str] = &[
    "mp4", "mkv", "mov", "avi", "wmv", "webm", "flv", "m4v", "ts",
];

#[derive(Debug, Clone, Serialize, Deserialize)]
pub struct ScannedFile {
    pub path: String,
    pub name: String,
    pub caption: String,
    pub size: u64,
}

pub fn is_video_file(path: &Path) -> bool {
    path.extension()
        .and_then(|e| e.to_str())
        .map(|e| {
            let low = e.to_ascii_lowercase();
            VIDEO_EXTS.contains(&low.as_str())
        })
        .unwrap_or(false)
}

fn collect_recursive(dir: &Path, out: &mut Vec<PathBuf>) {
    let Ok(entries) = fs::read_dir(dir) else {
        return;
    };
    for entry in entries.flatten() {
        let path = entry.path();
        let Ok(meta) = fs::symlink_metadata(&path) else {
            continue;
        };
        if meta.file_type().is_symlink() {
            continue;
        }
        if meta.is_dir() {
            collect_recursive(&path, out);
        } else if meta.is_file() && is_video_file(&path) {
            out.push(path);
        }
    }
}

pub fn scan_paths(inputs: &[String]) -> Vec<ScannedFile> {
    let mut raw = Vec::new();
    for inp in inputs {
        let p = Path::new(inp);
        if p.is_dir() {
            collect_recursive(p, &mut raw);
        } else if p.is_file() && is_video_file(p) {
            raw.push(p.to_path_buf());
        }
    }
    let mut seen = HashSet::new();
    let mut out = Vec::new();
    for p in raw {
        let abs = fs::canonicalize(&p).unwrap_or(p);
        let key = abs
            .to_string_lossy()
            .trim_start_matches(r"\\?\")
            .to_ascii_lowercase();
        if !seen.insert(key) {
            continue;
        }
        let display = abs
            .to_string_lossy()
            .trim_start_matches(r"\\?\")
            .to_string();
        let size = fs::metadata(&display).map(|m| m.len()).unwrap_or(0);
        let name = Path::new(&display)
            .file_name()
            .and_then(|x| x.to_str())
            .unwrap_or(&display)
            .to_string();
        let caption = Path::new(&display)
            .file_stem()
            .and_then(|x| x.to_str())
            .unwrap_or(&name)
            .to_string();
        out.push(ScannedFile {
            path: display,
            name,
            caption,
            size,
        });
    }
    out
}

pub fn sha256_file(path: &str) -> Result<String, String> {
    let f = File::open(path).map_err(|e| format!("打开文件失败: {e}"))?;
    let mut reader = BufReader::with_capacity(1024 * 1024, f);
    let mut hasher = Sha256::new();
    let mut buf = vec![0u8; 1024 * 1024];
    loop {
        let n = reader
            .read(&mut buf)
            .map_err(|e| format!("读取文件失败: {e}"))?;
        if n == 0 {
            break;
        }
        hasher.update(&buf[..n]);
    }
    Ok(hex::encode_upper(hasher.finalize()))
}

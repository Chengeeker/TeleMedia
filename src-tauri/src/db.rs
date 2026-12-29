use chrono::Local;
use rusqlite::{params, Connection};
use serde::{Deserialize, Serialize};
use std::fs::{self, OpenOptions};
use std::io::Write;
use std::path::{Path, PathBuf};
use std::time::Duration;

#[derive(Debug, Clone, Serialize, Deserialize)]
pub struct QueueRow {
    pub path: String,
    pub caption: String,
    #[serde(default)]
    pub size: u64,
}

pub fn app_data_dir() -> PathBuf {
    let base = std::env::var_os("LOCALAPPDATA")
        .map(PathBuf::from)
        .unwrap_or_else(|| PathBuf::from("."));
    base.join("TeleMedia")
}

pub fn db_path() -> PathBuf {
    app_data_dir().join("queue.db")
}

pub fn error_log_path() -> PathBuf {
    app_data_dir().join("error.log")
}

pub fn local_target_path() -> PathBuf {
    app_data_dir().join("local-target.txt")
}

pub fn output_dir_path() -> PathBuf {
    app_data_dir().join("output-dir.txt")
}

pub fn load_output_dir() -> PathBuf {
    if let Ok(saved) = fs::read_to_string(output_dir_path()) {
        let trimmed = saved.trim();
        if !trimmed.is_empty() {
            return PathBuf::from(trimmed);
        }
    }
    if let Ok(exe) = std::env::current_exe() {
        if let Some(dir) = exe.parent() {
            let candidate = dir.join("Processed");
            if candidate.exists() {
                return candidate;
            }
            if let Some(parent) = dir.parent() {
                if dir
                    .file_name()
                    .and_then(|n| n.to_str())
                    .map(|n| n.eq_ignore_ascii_case("publish"))
                    .unwrap_or(false)
                {
                    return parent.join("Processed");
                }
            }
        }
    }
    let legacy = Path::new(r"D:\App\TeleMedia\Processed");
    if legacy.exists() {
        return legacy.to_path_buf();
    }
    if let Some(profile) = std::env::var_os("USERPROFILE") {
        return PathBuf::from(profile).join("Videos").join("TeleMedia");
    }
    app_data_dir().join("Processed")
}

pub fn save_output_dir(dir: &str) -> Result<(), String> {
    let base = app_data_dir();
    fs::create_dir_all(&base).map_err(|e| format!("创建数据目录失败: {e}"))?;
    fs::write(output_dir_path(), dir.trim()).map_err(|e| format!("保存输出目录失败: {e}"))
}

pub fn default_output_dir() -> PathBuf {
    load_output_dir()
}

pub fn log_error(context: &str, err: &str) {
    let dir = app_data_dir();
    let _ = fs::create_dir_all(&dir);
    let path = error_log_path();
    let line = format!(
        "[{}] {}: {}\r\n",
        Local::now().format("%Y-%m-%d %H:%M:%S"),
        context,
        err
    );
    if let Ok(mut f) = OpenOptions::new().create(true).append(true).open(path) {
        let _ = f.write_all(line.as_bytes());
    }
}

pub fn read_error_log(max_bytes: usize) -> String {
    let path = error_log_path();
    let Ok(bytes) = fs::read(path) else {
        return String::new();
    };
    if bytes.len() <= max_bytes {
        String::from_utf8_lossy(&bytes).into_owned()
    } else {
        String::from_utf8_lossy(&bytes[bytes.len() - max_bytes..]).into_owned()
    }
}

pub fn clear_error_log() -> Result<(), String> {
    let path = error_log_path();
    if path.exists() {
        fs::remove_file(path).map_err(|e| format!("清理日志失败: {e}"))?;
    }
    Ok(())
}

pub fn open_db() -> Result<Connection, String> {
    let dir = app_data_dir();
    fs::create_dir_all(&dir).map_err(|e| format!("无法创建数据目录: {e}"))?;
    let path = db_path();
    let conn = Connection::open(&path).map_err(|e| format!("打开数据库失败: {e}"))?;
    conn.busy_timeout(Duration::from_secs(5))
        .map_err(|e| format!("设置数据库超时失败: {e}"))?;
    let _ = conn.pragma_update(None, "journal_mode", "WAL");
    conn.execute_batch(
        "CREATE TABLE IF NOT EXISTS sent(account INTEGER, chat INTEGER, hash TEXT, state TEXT, message INTEGER, PRIMARY KEY(account,chat,hash));
         CREATE TABLE IF NOT EXISTS queue(path TEXT PRIMARY KEY, caption TEXT);
         CREATE TABLE IF NOT EXISTS local_sent(target TEXT, hash TEXT, state TEXT, PRIMARY KEY(target,hash));",
    )
    .map_err(|e| format!("初始化数据库表失败: {e}"))?;
    Ok(conn)
}

pub fn load_queue() -> Result<Vec<QueueRow>, String> {
    let conn = open_db()?;
    let mut stmt = conn
        .prepare("SELECT path, caption FROM queue")
        .map_err(|e| format!("读取队列失败: {e}"))?;
    let iter = stmt
        .query_map([], |row| {
            Ok(QueueRow {
                path: row.get(0)?,
                caption: row.get(1)?,
                size: 0,
            })
        })
        .map_err(|e| format!("查询队列失败: {e}"))?;
    let mut out = Vec::new();
    for item in iter {
        let mut row = item.map_err(|e| format!("解析队列记录失败: {e}"))?;
        if Path::new(&row.path).exists() {
            row.size = fs::metadata(&row.path).map(|m| m.len()).unwrap_or(0);
            out.push(row);
        }
    }
    Ok(out)
}

pub fn save_queue(rows: &[QueueRow]) -> Result<(), String> {
    let mut conn = open_db()?;
    let tx = conn
        .transaction()
        .map_err(|e| format!("开启数据库事务失败: {e}"))?;
    tx.execute("DELETE FROM queue", [])
        .map_err(|e| format!("清空旧队列失败: {e}"))?;
    {
        let mut stmt = tx
            .prepare("INSERT OR REPLACE INTO queue(path, caption) VALUES(?1, ?2)")
            .map_err(|e| format!("准备写入队列失败: {e}"))?;
        for r in rows {
            stmt.execute(params![r.path, r.caption])
                .map_err(|e| format!("写入队列记录失败: {e}"))?;
        }
    }
    tx.commit()
        .map_err(|e| format!("提交队列事务失败: {e}"))?;
    Ok(())
}

pub fn local_known(target: &str, hash: &str) -> Result<String, String> {
    let conn = open_db()?;
    let res: Result<String, _> = conn.query_row(
        "SELECT state FROM local_sent WHERE target = ?1 AND hash = ?2",
        params![target, hash],
        |row| row.get(0),
    );
    match res {
        Ok(s) => Ok(s),
        Err(rusqlite::Error::QueryReturnedNoRows) => Ok(String::new()),
        Err(e) => Err(format!("查询去重记录失败: {e}")),
    }
}

pub fn local_record(target: &str, hash: &str, state: &str) -> Result<(), String> {
    let conn = open_db()?;
    conn.execute(
        "INSERT OR REPLACE INTO local_sent(target, hash, state) VALUES(?1, ?2, ?3)",
        params![target, hash, state],
    )
    .map_err(|e| format!("写入去重记录失败: {e}"))?;
    Ok(())
}

pub fn load_local_target() -> String {
    fs::read_to_string(local_target_path()).unwrap_or_default()
}

pub fn save_local_target(target: &str) -> Result<(), String> {
    let dir = app_data_dir();
    fs::create_dir_all(&dir).map_err(|e| format!("创建数据目录失败: {e}"))?;
    fs::write(local_target_path(), target.trim()).map_err(|e| format!("保存目标标记失败: {e}"))
}

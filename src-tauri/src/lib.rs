mod db;
mod local_client;
mod queue;
mod video;

use db::QueueRow;
use serde::Serialize;
use std::sync::atomic::{AtomicBool, Ordering};
use std::sync::Arc;
use tauri::{AppHandle, Emitter, State};
use video::{MediaInfo, ProcessProgress, ProcessResult, TELEGRAM_LIMIT};

struct AppState {
    media_cancel: Arc<AtomicBool>,
    upload_cancel: Arc<AtomicBool>,
}

#[derive(Serialize)]
struct InitData {
    output_dir: String,
    local_target: String,
    queue: Vec<QueueRow>,
    telegram_limit: u64,
    data_dir: String,
}

#[tauri::command]
fn get_init_data() -> InitData {
    let queue = db::load_queue().unwrap_or_else(|e| {
        db::log_error("get_init_data.load_queue", &e);
        vec![]
    });
    InitData {
        output_dir: db::load_output_dir().to_string_lossy().into_owned(),
        local_target: db::load_local_target(),
        queue,
        telegram_limit: TELEGRAM_LIMIT,
        data_dir: db::app_data_dir().to_string_lossy().into_owned(),
    }
}

#[tauri::command]
fn scan_video_paths(paths: Vec<String>) -> Vec<queue::ScannedFile> {
    queue::scan_paths(&paths)
}

#[tauri::command]
async fn probe_video(path: String) -> Result<MediaInfo, String> {
    video::probe(&path).await
}

#[tauri::command]
fn save_queue_rows(rows: Vec<QueueRow>) -> Result<(), String> {
    db::save_queue(&rows).map_err(|e| {
        db::log_error("save_queue_rows", &e);
        e
    })
}

#[tauri::command]
fn save_target_name(target: String) -> Result<(), String> {
    db::save_local_target(&target)
}

#[tauri::command]
fn save_output_dir(dir: String) -> Result<(), String> {
    db::save_output_dir(&dir)
}

#[tauri::command]
fn open_folder(path: String, create_if_missing: bool) -> Result<(), String> {
    let trimmed = path.trim();
    if trimmed.is_empty() {
        return Err("目录路径为空".into());
    }
    let p = std::path::Path::new(trimmed);
    if create_if_missing && !p.exists() {
        std::fs::create_dir_all(p).map_err(|e| format!("无法创建目录：{e}"))?;
    }
    #[cfg(windows)]
    {
        if p.is_file() {
            std::process::Command::new("explorer")
                .arg(format!("/select,{}", trimmed))
                .spawn()
                .map_err(|e| format!("无法打开资源管理器：{e}"))?;
        } else {
            std::process::Command::new("explorer")
                .arg(trimmed)
                .spawn()
                .map_err(|e| format!("无法打开目录：{e}"))?;
        }
        return Ok(());
    }
    #[cfg(not(windows))]
    {
        Err("仅支持 Windows 打开目录".into())
    }
}

#[tauri::command]
fn read_error_log() -> String {
    db::read_error_log(16_384)
}

#[tauri::command]
fn clear_error_log() -> Result<(), String> {
    db::clear_error_log()
}

#[tauri::command]
fn cancel_media(state: State<AppState>) {
    state.media_cancel.store(true, Ordering::Relaxed);
}

#[tauri::command]
fn cancel_upload(state: State<AppState>) {
    state.upload_cancel.store(true, Ordering::Relaxed);
}

#[tauri::command]
async fn process_media_task(
    app: AppHandle,
    state: State<'_, AppState>,
    task_id: String,
    source: String,
    output_dir: String,
    target_bytes: u64,
    method: String,
) -> Result<ProcessResult, String> {
    state.media_cancel.store(false, Ordering::Relaxed);
    let cancel = state.media_cancel.clone();
    let app_clone = app.clone();
    let tid = task_id.clone();

    let emit_progress = move |percent: f64, detail: String| {
        let _ = app_clone.emit(
            "media-progress",
            ProcessProgress {
                task_id: tid.clone(),
                percent,
                detail,
            },
        );
    };

    let res = if method == "split" {
        video::split(&source, &output_dir, target_bytes, cancel, emit_progress).await
    } else {
        let (encoder, profile) = match method.split_once(':') {
            Some((enc, prof)) => (enc, prof),
            None => (method.as_str(), "speed"),
        };
        video::compress(
            &source,
            &output_dir,
            target_bytes,
            encoder,
            profile,
            cancel,
            emit_progress,
        )
        .await
    };

    if let Err(ref e) = res {
        if e != "__CANCELLED__" {
            db::log_error("process_media_task", e);
        }
    }
    res
}

#[tauri::command]
async fn send_local_item(
    state: State<'_, AppState>,
    target: String,
    path: String,
    caption: String,
    as_document: bool,
) -> Result<String, String> {
    if state.upload_cancel.load(Ordering::Relaxed) {
        return Err("__CANCELLED__".into());
    }
    let meta = std::fs::metadata(&path).map_err(|_| "本地文件不存在".to_string())?;
    if meta.len() > TELEGRAM_LIMIT {
        return Err("超过 2 GB · 请压缩或分割".into());
    }
    if caption.trim().is_empty() {
        return Err("标题不能为空".into());
    }
    let p_hash = path.clone();
    let hash = tokio::task::spawn_blocking(move || queue::sha256_file(&p_hash))
        .await
        .map_err(|e| format!("哈希任务失败: {e}"))??;
    let known = db::local_known(&target, &hash)?;
    if known == "sent" {
        return Ok("EXISTS".into());
    }
    if known == "unknown" {
        return Ok("UNKNOWN".into());
    }
    db::local_record(&target, &hash, "unknown")?;
    let p_send = path.clone();
    let c_send = caption.clone();
    let sent_res = tokio::task::spawn_blocking(move || {
        local_client::imp::send_file_via_local_client(p_send, c_send, as_document)
    })
    .await
    .map_err(|e| format!("自动化线程异常: {e}"))?;
    match sent_res {
        Ok(_client_name) => Ok("SUBMITTED".into()),
        Err(e) => {
            db::log_error("send_local_item", &e);
            Err(format!("待核验：{e}"))
        }
    }
}

#[tauri::command]
fn reset_upload_cancel(state: State<AppState>) {
    state.upload_cancel.store(false, Ordering::Relaxed);
}

#[tauri::command]
async fn confirm_local_sent(target: String, paths: Vec<String>) -> Result<usize, String> {
    let mut confirmed = 0usize;
    for path in paths {
        if !std::path::Path::new(&path).exists() {
            continue;
        }
        let p_hash = path.clone();
        let hash = tokio::task::spawn_blocking(move || queue::sha256_file(&p_hash))
            .await
            .map_err(|e| format!("哈希任务失败: {e}"))??;
        if db::local_known(&target, &hash)? == "unknown" {
            db::local_record(&target, &hash, "sent")?;
            confirmed += 1;
        }
    }
    Ok(confirmed)
}

#[cfg_attr(mobile, tauri::mobile_entry_point)]
pub fn run() {
    tauri::Builder::default()
        .plugin(tauri_plugin_dialog::init())
        .plugin(tauri_plugin_opener::init())
        .manage(AppState {
            media_cancel: Arc::new(AtomicBool::new(false)),
            upload_cancel: Arc::new(AtomicBool::new(false)),
        })
        .invoke_handler(tauri::generate_handler![
            get_init_data,
            scan_video_paths,
            probe_video,
            save_queue_rows,
            save_target_name,
            save_output_dir,
            open_folder,
            read_error_log,
            clear_error_log,
            cancel_media,
            cancel_upload,
            reset_upload_cancel,
            process_media_task,
            send_local_item,
            confirm_local_sent
        ])
        .run(tauri::generate_context!())
        .expect("TeleMedia failed to start");
}

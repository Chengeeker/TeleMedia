use chrono::Local;
use serde::{Deserialize, Serialize};
use serde_json::Value;
use std::fs;
use std::path::{Path, PathBuf};
use std::process::Stdio;
use std::sync::atomic::{AtomicBool, Ordering};
use std::sync::Arc;
use std::time::{Duration, Instant};
use tokio::io::{AsyncBufReadExt, AsyncReadExt, BufReader};
use tokio::process::Command;
use uuid::Uuid;

pub const TELEGRAM_LIMIT: u64 = 2_000_000_000;

#[cfg(windows)]
const CREATE_NO_WINDOW: u32 = 0x0800_0000;

#[derive(Debug, Clone, Serialize, Deserialize)]
pub struct MediaInfo {
    pub duration: f64,
    pub bytes: u64,
    pub width: i64,
    pub height: i64,
    pub codec: String,
    pub pixel: String,
    pub frame_rate: String,
    pub video_index: i64,
    pub audio_count: usize,
    pub subtitle_count: usize,
    pub other_count: usize,
    pub audio_rate: i64,
    pub color_transfer: String,
    pub color_primaries: String,
    pub color_space: String,
    pub color_range: String,
    pub mp4_safe: bool,
    pub complex_video: bool,
    pub title: String,
}

#[derive(Debug, Clone, Serialize, Deserialize)]
pub struct ProcessProgress {
    pub task_id: String,
    pub percent: f64,
    pub detail: String,
}

#[derive(Debug, Clone, Serialize, Deserialize)]
pub struct ProcessResult {
    pub files: Vec<String>,
    pub bytes: u64,
    pub method: String,
}

fn s(v: Option<&Value>, k: &str) -> String {
    v.and_then(|o| o.get(k))
        .and_then(|x| match x {
            Value::String(st) => Some(st.clone()),
            Value::Number(n) => Some(n.to_string()),
            _ => None,
        })
        .unwrap_or_default()
}

fn i(v: Option<&Value>, k: &str) -> i64 {
    s(v, k).parse::<i64>().unwrap_or(0)
}

fn f(v: Option<&Value>, k: &str) -> f64 {
    s(v, k).parse::<f64>().unwrap_or(0.0)
}

fn configure_cmd(cmd: &mut Command) {
    #[cfg(windows)]
    {
        cmd.creation_flags(CREATE_NO_WINDOW);
    }
    cmd.stdin(Stdio::null())
        .stdout(Stdio::piped())
        .stderr(Stdio::piped());
}

fn is_hdr(m: &MediaInfo) -> bool {
    matches!(m.color_transfer.as_str(), "smpte2084" | "arib-std-b67")
}

fn is_10bit(m: &MediaInfo) -> bool {
    m.pixel.contains("10") || m.pixel.contains("p010") || m.pixel.contains("12")
}

fn parse_rate(r: &str) -> f64 {
    let mut parts = r.split('/');
    if let (Some(a), Some(b)) = (parts.next(), parts.next()) {
        if let (Ok(num), Ok(den)) = (a.parse::<f64>(), b.parse::<f64>()) {
            if den != 0.0 {
                return num / den;
            }
        }
    }
    0.0
}

fn safe_base(path: &Path) -> String {
    let n = path
        .file_stem()
        .and_then(|x| x.to_str())
        .unwrap_or("video");
    n.chars().take(100).collect()
}

fn make_workspace(output: &Path) -> Result<PathBuf, String> {
    fs::create_dir_all(output).map_err(|e| format!("无法创建输出目录: {e}"))?;
    let id = &Uuid::new_v4().simple().to_string()[..8];
    let dir = output.join(format!(
        "TeleMedia-{}-{}",
        Local::now().format("%Y%m%d-%H%M%S"),
        id
    ));
    fs::create_dir_all(&dir).map_err(|e| format!("无法创建临时目录: {e}"))?;
    Ok(dir)
}

fn cleanup_dir(dir: &Path) {
    let _ = fs::remove_dir_all(dir);
}

fn clear_work(dir: &Path) {
    if let Ok(entries) = fs::read_dir(dir) {
        for e in entries.flatten() {
            if e.path().is_file() {
                let _ = fs::remove_file(e.path());
            }
        }
    }
}

#[cfg(windows)]
fn check_free_space(dir: &Path, required: u64) -> Result<(), String> {
    use std::os::windows::ffi::OsStrExt;
    use windows::core::PCWSTR;
    use windows::Win32::Storage::FileSystem::GetDiskFreeSpaceExW;

    let mut wide: Vec<u16> = dir.as_os_str().encode_wide().collect();
    wide.push(0);
    let mut free_available: u64 = 0;
    let ok = unsafe {
        GetDiskFreeSpaceExW(
            PCWSTR(wide.as_ptr()),
            Some(&mut free_available),
            None,
            None,
        )
    };
    if ok.is_ok() && free_available < required {
        return Err("输出磁盘空间不足".into());
    }
    Ok(())
}

#[cfg(not(windows))]
fn check_free_space(_dir: &Path, _required: u64) -> Result<(), String> {
    Ok(())
}

fn add_color(args: &mut Vec<String>, key: &str, val: &str) {
    if !val.is_empty() && val != "unknown" && val != "reserved" {
        args.push(key.into());
        args.push(val.into());
    }
}

fn fmt_eta(secs: f64) -> String {
    if secs <= 0.0 || !secs.is_finite() {
        return "--".into();
    }
    let total = secs.min(864_000.0) as u64;
    let h = total / 3600;
    let m = (total % 3600) / 60;
    let sec = total % 60;
    format!("{h:02}:{m:02}:{sec:02}")
}

pub async fn probe(path: &str) -> Result<MediaInfo, String> {
    let full = PathBuf::from(path);
    if !full.exists() {
        return Err("文件不存在".into());
    }
    let bytes = fs::metadata(&full)
        .map_err(|e| format!("读取文件大小失败: {e}"))?
        .len();
    let mut cmd = Command::new("ffprobe");
    configure_cmd(&mut cmd);
    cmd.args(["-v", "error", "-show_format", "-show_streams", "-of", "json"])
        .arg(&full);
    let output = cmd
        .output()
        .await
        .map_err(|e| format!("无法启动 FFprobe（请确认已在 PATH 中）: {e}"))?;
    if !output.status.success() {
        let err = String::from_utf8_lossy(&output.stderr);
        return Err(format!("读取媒体失败：{err}"));
    }
    let json: Value =
        serde_json::from_slice(&output.stdout).map_err(|e| format!("解析 FFprobe 输出失败: {e}"))?;
    let streams = json
        .get("streams")
        .and_then(|x| x.as_array())
        .cloned()
        .unwrap_or_default();
    let videos: Vec<&Value> = streams
        .iter()
        .filter(|x| {
            s(Some(x), "codec_type") == "video" && i(x.get("disposition"), "attached_pic") == 0
        })
        .collect();
    let v = *videos.first().ok_or_else(|| "文件中没有视频流".to_string())?;
    let audios: Vec<&Value> = streams
        .iter()
        .filter(|x| s(Some(x), "codec_type") == "audio")
        .collect();
    let subtitle_count = streams
        .iter()
        .filter(|x| s(Some(x), "codec_type") == "subtitle")
        .count();
    let other_count = streams
        .len()
        .saturating_sub(videos.len() + audios.len() + subtitle_count);
    let format = json.get("format");
    let mut duration = f(format, "duration");
    if duration <= 0.0 {
        duration = streams
            .iter()
            .map(|x| f(Some(x), "duration"))
            .fold(0.0_f64, f64::max);
    }
    if !duration.is_finite() || duration <= 0.0 {
        return Err("无法读取有效的视频时长".into());
    }
    let has_dynamic_hdr = v
        .get("side_data_list")
        .and_then(|x| x.as_array())
        .map(|arr| {
            arr.iter().any(|item| {
                let t = s(Some(item), "side_data_type").to_ascii_lowercase();
                t.contains("dovi") || t.contains("dolby") || t.contains("hdr dynamic")
            })
        })
        .unwrap_or(false);
    let complex_video = videos.len() != 1 || has_dynamic_hdr;
    let mp4_safe = other_count == 0
        && subtitle_count == 0
        && audios.iter().all(|a| {
            matches!(
                s(Some(a), "codec_name").as_str(),
                "aac" | "mp3" | "ac3" | "eac3" | "alac"
            )
        });
    let audio_rate: i64 = audios
        .iter()
        .map(|a| {
            let r = i(Some(a), "bit_rate");
            if r > 0 {
                r
            } else {
                512_000
            }
        })
        .sum();
    let title = format
        .and_then(|fm| fm.get("tags"))
        .map(|tags| s(Some(tags), "title"))
        .unwrap_or_default();

    Ok(MediaInfo {
        duration,
        bytes,
        width: i(Some(v), "width"),
        height: i(Some(v), "height"),
        codec: s(Some(v), "codec_name"),
        pixel: s(Some(v), "pix_fmt"),
        frame_rate: s(Some(v), "avg_frame_rate"),
        video_index: i(Some(v), "index"),
        audio_count: audios.len(),
        subtitle_count,
        other_count,
        audio_rate,
        color_transfer: s(Some(v), "color_transfer"),
        color_primaries: s(Some(v), "color_primaries"),
        color_space: s(Some(v), "color_space"),
        color_range: s(Some(v), "color_range"),
        mp4_safe,
        complex_video,
        title: title.trim().to_string(),
    })
}

fn validate(original: &MediaInfo, result: &MediaInfo, split: bool) -> Result<(), String> {
    if original.width != result.width || original.height != result.height {
        return Err("输出分辨率与原视频不一致".into());
    }
    if original.audio_count != result.audio_count
        || original.subtitle_count != result.subtitle_count
        || original.other_count != result.other_count
    {
        return Err("输出音轨、字幕或附加流数量变化".into());
    }
    if is_hdr(original)
        && (original.color_transfer != result.color_transfer
            || original.color_primaries != result.color_primaries
            || !is_10bit(result))
    {
        return Err("HDR 标记或位深未保留".into());
    }
    if !split && (original.duration - result.duration).abs() > (original.duration * 0.005).max(2.0)
    {
        return Err("输出时长异常".into());
    }
    Ok(())
}

async fn run_ffmpeg(
    dir: &Path,
    args: &[String],
    duration: f64,
    attempt: usize,
    passes: usize,
    pass: usize,
    cancel: Arc<AtomicBool>,
    on_progress: &mut (dyn FnMut(f64, String) + Send),
) -> Result<(), String> {
    if cancel.load(Ordering::Relaxed) {
        return Err("__CANCELLED__".into());
    }
    let mut cmd = Command::new("ffmpeg");
    configure_cmd(&mut cmd);
    cmd.current_dir(dir)
        .args([
            "-hide_banner",
            "-nostdin",
            "-y",
            "-loglevel",
            "error",
            "-progress",
            "pipe:1",
            "-nostats",
        ])
        .args(args);
    let mut child = cmd
        .spawn()
        .map_err(|e| format!("无法启动 FFmpeg（请确认已在 PATH 中）: {e}"))?;
    let stdout = child.stdout.take().ok_or("无法读取 FFmpeg 输出")?;
    let mut stderr = child.stderr.take().ok_or("无法读取 FFmpeg 错误流")?;
    let err_task = tokio::spawn(async move {
        let mut buf = String::new();
        let _ = stderr.read_to_string(&mut buf).await;
        buf
    });

    let mut lines = BufReader::new(stdout).lines();
    let mut speed = String::new();
    let mut seconds = 0.0_f64;
    let watch = Instant::now();

    loop {
        if cancel.load(Ordering::Relaxed) {
            let _ = child.kill().await;
            return Err("__CANCELLED__".into());
        }
        match tokio::time::timeout(Duration::from_millis(250), lines.next_line()).await {
            Ok(Ok(Some(line))) => {
                if let Some((k, v)) = line.split_once('=') {
                    if k == "out_time_us" {
                        if let Ok(us) = v.trim().parse::<i64>() {
                            seconds = (us as f64 / 1e6).max(0.0);
                        }
                    } else if k == "speed" {
                        speed = v.trim().to_string();
                    } else if k == "progress" {
                        let ratio = (seconds / duration).clamp(0.0, 1.0);
                        let pct = ((pass - 1) as f64 + ratio) * 100.0 / passes as f64;
                        let eta = if ratio > 0.005 {
                            watch.elapsed().as_secs_f64() / ratio * (1.0 - ratio)
                        } else {
                            0.0
                        };
                        on_progress(
                            pct.min(99.0),
                            format!(
                                "第 {attempt} 次 · 阶段 {pass}/{passes} · {speed} · 剩余约 {}",
                                fmt_eta(eta)
                            ),
                        );
                    }
                }
            }
            Ok(Ok(None)) => break,
            Ok(Err(_)) => break,
            Err(_) => continue,
        }
    }

    let status = child
        .wait()
        .await
        .map_err(|e| format!("等待 FFmpeg 结束失败: {e}"))?;
    let errors = err_task.await.unwrap_or_default();
    if cancel.load(Ordering::Relaxed) {
        return Err("__CANCELLED__".into());
    }
    if !status.success() {
        let tail = if errors.chars().count() > 1600 {
            let skip = errors.chars().count() - 1600;
            errors.chars().skip(skip).collect::<String>()
        } else {
            errors
        };
        return Err(format!("FFmpeg 失败：{tail}"));
    }
    Ok(())
}

pub async fn compress(
    source: &str,
    output: &str,
    target: u64,
    encoder: &str,
    gpu_profile: &str,
    cancel: Arc<AtomicBool>,
    mut on_progress: impl FnMut(f64, String) + Send,
) -> Result<ProcessResult, String> {
    let m = probe(source).await?;
    if target == 0 {
        return Err("目标大小无效".into());
    }
    if m.bytes <= target {
        return Ok(ProcessResult {
            files: vec![source.to_string()],
            bytes: m.bytes,
            method: "已符合目标，无需压缩".into(),
        });
    }
    if m.complex_video || m.other_count > 0 {
        return Err("存在多视频流、附加流或动态 HDR；为避免丢失内容，请使用无损分割".into());
    }
    let cpu = matches!(encoder, "libx265" | "libx264");
    let gpu = encoder.ends_with("_nvenc");
    if !cpu && !gpu {
        return Err("不支持的编码器".into());
    }
    if is_hdr(&m) {
        return Err("检测到 HDR 视频：此版本不保证 HDR 静态/动态元数据完整，建议无损分割".into());
    }
    if is_10bit(&m) && matches!(encoder, "h264_nvenc" | "libx264") {
        return Err("10-bit 视频不建议转 H.264，请选择 H.265 或 AV1".into());
    }
    if m.pixel.contains("12")
        || m.pixel.contains("422")
        || m.pixel.contains("444")
        || m.pixel.starts_with("rgb")
    {
        return Err("特殊位深或色度格式，请使用无损分割以保留原始视频".into());
    }
    let safety = if gpu && gpu_profile == "speed" {
        0.945
    } else {
        0.96
    };
    let mut bitrate = ((target as f64) * safety * 8.0 / m.duration - m.audio_rate as f64) as i64;
    if bitrate < 64_000 {
        return Err("目标体积过小，保留原音轨后没有足够视频码率；请增大目标或选择无损分割".into());
    }

    let src_path = PathBuf::from(source);
    let dir = make_workspace(Path::new(output))?;
    let ext = if m.mp4_safe { ".mp4" } else { ".mkv" };
    let file = dir.join(format!("{}-压缩{}", safe_base(&src_path), ext));
    let file_str = file.to_string_lossy().into_owned();
    let mut use_cuda_decode = gpu;
    let nv_preset = match gpu_profile {
        "quality" => "p7",
        "balanced" => "p5",
        _ => "p4",
    };
    let nv_multipass = match gpu_profile {
        "quality" => "fullres",
        "balanced" => "qres",
        _ => "disabled",
    };

    let res = async {
        for attempt in 1..=3 {
            if cancel.load(Ordering::Relaxed) {
                return Err("__CANCELLED__".into());
            }
            clear_work(&dir);
            check_free_space(&dir, (target * 2).max(50_000_000))?;
            let passes = if cpu { 2 } else { 1 };
            for pass in 1..=passes {
                let build_args = |cuda_decode: bool| {
                    let mut a: Vec<String> = Vec::new();
                    if cuda_decode {
                        a.extend([
                            "-hwaccel".into(),
                            "cuda".into(),
                            "-hwaccel_output_format".into(),
                            "cuda".into(),
                        ]);
                    }
                    a.extend([
                        "-i".into(),
                        source.to_string(),
                        "-map".into(),
                        format!("0:{}", m.video_index),
                        "-c:v".into(),
                        encoder.into(),
                        "-b:v".into(),
                        bitrate.to_string(),
                        "-fps_mode".into(),
                        "passthrough".into(),
                    ]);
                    if encoder == "libx265" {
                        a.extend([
                            "-preset".into(),
                            "slow".into(),
                            "-x265-params".into(),
                            format!("pass={pass}:stats=encode.stats"),
                        ]);
                    }
                    if encoder == "libx264" {
                        a.extend([
                            "-preset".into(),
                            "slow".into(),
                            "-pass".into(),
                            pass.to_string(),
                            "-passlogfile".into(),
                            "encode".into(),
                        ]);
                    }
                    if gpu {
                        a.extend([
                            "-preset".into(),
                            nv_preset.into(),
                            "-tune".into(),
                            "hq".into(),
                            "-rc".into(),
                            "vbr".into(),
                            "-multipass".into(),
                            nv_multipass.into(),
                            "-maxrate".into(),
                            (bitrate * 2).to_string(),
                            "-bufsize".into(),
                            (bitrate * 4).to_string(),
                        ]);
                    }
                    if !cuda_decode {
                        let pix = if is_10bit(&m) {
                            if gpu {
                                "p010le"
                            } else {
                                "yuv420p10le"
                            }
                        } else {
                            "yuv420p"
                        };
                        a.extend(["-pix_fmt".into(), pix.into()]);
                    }
                    add_color(&mut a, "-color_trc", &m.color_transfer);
                    add_color(&mut a, "-color_primaries", &m.color_primaries);
                    add_color(&mut a, "-colorspace", &m.color_space);
                    add_color(&mut a, "-color_range", &m.color_range);
                    if cpu && pass == 1 {
                        a.extend(["-an", "-sn", "-dn", "-f", "null", "NUL"].map(String::from));
                    } else {
                        a.extend(
                            [
                                "-map",
                                "0:a?",
                                "-map",
                                "0:s?",
                                "-c:a",
                                "copy",
                                "-c:s",
                                "copy",
                                "-map_metadata",
                                "0",
                                "-map_chapters",
                                "0",
                            ]
                            .map(String::from),
                        );
                        if ext == ".mp4" {
                            a.extend(["-movflags".into(), "+faststart".into()]);
                            if encoder == "libx265" || encoder == "hevc_nvenc" {
                                a.extend(["-tag:v".into(), "hvc1".into()]);
                            }
                        }
                        a.push(file_str.clone());
                    }
                    a
                };

                let args = build_args(use_cuda_decode);
                match run_ffmpeg(
                    &dir,
                    &args,
                    m.duration,
                    attempt,
                    passes,
                    pass,
                    cancel.clone(),
                    &mut on_progress,
                )
                .await
                {
                    Ok(()) => {}
                    Err(e) if use_cuda_decode && e != "__CANCELLED__" => {
                        use_cuda_decode = false;
                        clear_work(&dir);
                        on_progress(0.0, "CUDA 硬解不兼容，自动回退到软解…".into());
                        let fallback_args = build_args(false);
                        run_ffmpeg(
                            &dir,
                            &fallback_args,
                            m.duration,
                            attempt,
                            passes,
                            pass,
                            cancel.clone(),
                            &mut on_progress,
                        )
                        .await?;
                    }
                    Err(e) => return Err(e),
                }
            }

            let size = fs::metadata(&file).map(|md| md.len()).unwrap_or(0);
            if size > 0 && size <= target {
                let result = probe(&file_str).await?;
                validate(&m, &result, false)?;
                if m.frame_rate != result.frame_rate {
                    let orig = parse_rate(&m.frame_rate);
                    let fin = parse_rate(&result.frame_rate);
                    if orig > 0.0 && fin > 0.0 && (orig - fin).abs() > (orig * 0.01).max(0.1) {
                        return Err("输出平均帧率变化超过容差".into());
                    }
                }
                if is_10bit(&m) && !is_10bit(&result) {
                    return Err("输出位深未保留".into());
                }
                if let Ok(entries) = fs::read_dir(&dir) {
                    for e in entries.flatten() {
                        if e.path() != file && e.path().is_file() {
                            let _ = fs::remove_file(e.path());
                        }
                    }
                }
                on_progress(100.0, "压缩完成 · 文件大小及媒体信息校验通过".into());
                return Ok(ProcessResult {
                    files: vec![file_str],
                    bytes: size,
                    method: if gpu {
                        format!("{encoder}:{gpu_profile}")
                    } else {
                        encoder.into()
                    },
                });
            }

            let ratio = ((target as f64) * 0.93 / (size.max(1) as f64)).min(0.9);
            bitrate = (bitrate as f64 * ratio) as i64;
            if bitrate < 64_000 {
                break;
            }
        }
        Err("三次压缩仍超出目标大小；请改用无损分割或提高目标大小".into())
    }
    .await;

    if res.is_err() {
        cleanup_dir(&dir);
    }
    res
}

pub async fn split(
    source: &str,
    output: &str,
    target: u64,
    cancel: Arc<AtomicBool>,
    mut on_progress: impl FnMut(f64, String) + Send,
) -> Result<ProcessResult, String> {
    let m = probe(source).await?;
    if target == 0 {
        return Err("目标大小无效".into());
    }
    if m.bytes <= target {
        return Ok(ProcessResult {
            files: vec![source.to_string()],
            bytes: m.bytes,
            method: "已符合目标，无需分割".into(),
        });
    }
    if m.other_count > 0 || m.complex_video {
        return Err("包含特殊附加流或多个视频流；此版不保证其无损分割，请保留原文件并使用专业工具".into());
    }
    let src_path = PathBuf::from(source);
    let src_ext = src_path
        .extension()
        .and_then(|x| x.to_str())
        .map(|x| x.to_ascii_lowercase())
        .unwrap_or_default();
    let ext = if matches!(src_ext.as_str(), "mp4" | "m4v" | "mov") {
        ".mp4"
    } else {
        ".mkv"
    };
    let dir = make_workspace(Path::new(output))?;

    let res = async {
        let count = ((m.bytes as f64) / ((target as f64) * 0.85)).ceil().max(2.0);
        let mut segment = m.duration / count;
        for attempt in 1..=6 {
            if cancel.load(Ordering::Relaxed) {
                return Err("__CANCELLED__".into());
            }
            clear_work(&dir);
            check_free_space(&dir, ((m.bytes as f64) * 1.1) as u64 + 10_000_000)?;
            let pattern = dir
                .join(format!("{}-Part%03d{}", safe_base(&src_path).replace('%', "%%"), ext))
                .to_string_lossy()
                .into_owned();
            let mut args = vec![
                "-i".into(),
                source.to_string(),
                "-map".into(),
                "0".into(),
                "-c".into(),
                "copy".into(),
                "-map_metadata".into(),
                "0".into(),
                "-f".into(),
                "segment".into(),
                "-segment_time".into(),
                format!("{:.6}", segment.max(0.1)),
                "-reset_timestamps".into(),
                "1".into(),
                "-segment_start_number".into(),
                "1".into(),
            ];
            if ext == ".mp4" {
                args.extend([
                    "-segment_format".into(),
                    "mp4".into(),
                    "-segment_format_options".into(),
                    "movflags=+faststart".into(),
                ]);
            }
            args.push(pattern);
            run_ffmpeg(
                &dir,
                &args,
                m.duration,
                attempt,
                1,
                1,
                cancel.clone(),
                &mut on_progress,
            )
            .await?;

            let mut files: Vec<PathBuf> = fs::read_dir(&dir)
                .map_err(|e| format!("读取分段目录失败: {e}"))?
                .flatten()
                .map(|e| e.path())
                .filter(|p| {
                    p.is_file()
                        && p.extension()
                            .and_then(|x| x.to_str())
                            .map(|x| format!(".{}", x.to_ascii_lowercase()) == ext)
                            .unwrap_or(false)
                })
                .collect();
            files.sort();
            if files.is_empty() {
                return Err("无损分割没有生成文件".into());
            }
            let max_size = files
                .iter()
                .filter_map(|p| fs::metadata(p).ok().map(|md| md.len()))
                .max()
                .unwrap_or(0);
            if max_size <= target && files.len() >= 2 {
                let mut total_dur = 0.0;
                let mut total_bytes = 0u64;
                let mut out_files = Vec::new();
                for f in &files {
                    let fs_str = f.to_string_lossy().into_owned();
                    let info = probe(&fs_str).await?;
                    validate(&m, &info, true)?;
                    if info.codec != m.codec || info.pixel != m.pixel {
                        return Err("分割后编码或像素格式变化".into());
                    }
                    total_dur += info.duration;
                    total_bytes += info.bytes;
                    out_files.push(fs_str);
                }
                if (total_dur - m.duration).abs() > (files.len() as f64 * 0.5).max(3.0) {
                    return Err("分割后总时长异常".into());
                }
                on_progress(100.0, format!("分割完成 · {} 段，均低于目标大小", out_files.len()));
                return Ok(ProcessResult {
                    files: out_files,
                    bytes: total_bytes,
                    method: "无损流复制".into(),
                });
            }
            let ratio = ((target as f64) * 0.85 / (max_size.max(1) as f64)).min(0.7);
            segment *= ratio;
            if segment < 0.1 {
                break;
            }
        }
        Err("关键帧间距或局部码率过高，无法保证每段低于目标。建议使用压缩模式".into())
    }
    .await;

    if res.is_err() {
        cleanup_dir(&dir);
    }
    res
}

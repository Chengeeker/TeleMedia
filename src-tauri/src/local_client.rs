#[cfg(windows)]
pub mod imp {
    use std::ffi::OsStr;
    use std::os::windows::ffi::OsStrExt;
    use std::path::Path;
    use std::thread;
    use std::time::Duration;
    use windows::core::{BSTR, PWSTR, VARIANT};
    use windows::Win32::Foundation::{BOOL, GLOBALHANDLE, HANDLE, HWND, LPARAM, POINT, RECT};
    use windows::Win32::System::Com::{
        CoCreateInstance, CoInitializeEx, CoUninitialize, CLSCTX_INPROC_SERVER,
        COINIT_APARTMENTTHREADED,
    };
    use windows::Win32::System::DataExchange::{
        CloseClipboard, EmptyClipboard, OpenClipboard, SetClipboardData,
    };
    use windows::Win32::System::Memory::{GlobalAlloc, GlobalLock, GlobalUnlock, GHND};
    use windows::Win32::System::Ole::CF_UNICODETEXT;
    use windows::Win32::System::Threading::{
        OpenProcess, QueryFullProcessImageNameW, PROCESS_NAME_FORMAT,
        PROCESS_QUERY_LIMITED_INFORMATION,
    };
    use windows::Win32::UI::Accessibility::{
        CUIAutomation, IUIAutomation, IUIAutomationElement, IUIAutomationInvokePattern,
        IUIAutomationTogglePattern, IUIAutomationValuePattern, ToggleState_On, TreeScope_Descendants,
        UIA_ButtonControlTypeId, UIA_CheckBoxControlTypeId, UIA_ClassNamePropertyId,
        UIA_ControlTypePropertyId, UIA_InvokePatternId, UIA_TogglePatternId, UIA_ValuePatternId,
    };
    use windows::Win32::UI::Input::KeyboardAndMouse::{
        keybd_event, mouse_event, KEYEVENTF_KEYUP, MOUSEEVENTF_LEFTDOWN, MOUSEEVENTF_LEFTUP,
        VK_CONTROL, VK_V,
    };
    use windows::Win32::UI::Shell::DROPFILES;
    use windows::Win32::UI::WindowsAndMessaging::{
        EnumWindows, GetCursorPos, GetForegroundWindow, GetWindowThreadProcessId, SetCursorPos,
        SetForegroundWindow, ShowWindow, SW_RESTORE,
    };

    const CF_HDROP_ID: u32 = 15;

    struct FoundClient {
        hwnd: HWND,
        name: String,
    }

    unsafe extern "system" fn enum_cb(hwnd: HWND, lparam: LPARAM) -> BOOL {
        let out = &mut *(lparam.0 as *mut Option<FoundClient>);
        if out.is_some() {
            return BOOL(0);
        }
        let mut pid = 0u32;
        GetWindowThreadProcessId(hwnd, Some(&mut pid));
        if pid == 0 {
            return BOOL(1);
        }
        if let Ok(proc_h) = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, pid) {
            let mut buf = vec![0u16; 1024];
            let mut size = buf.len() as u32;
            if QueryFullProcessImageNameW(
                proc_h,
                PROCESS_NAME_FORMAT(0),
                PWSTR(buf.as_mut_ptr()),
                &mut size,
            )
            .is_ok()
            {
                let path = String::from_utf16_lossy(&buf[..size as usize]);
                if let Some(stem) = Path::new(&path).file_stem().and_then(|s| s.to_str()) {
                    if stem.eq_ignore_ascii_case("AyuGram")
                        || stem.eq_ignore_ascii_case("Telegram")
                        || stem.eq_ignore_ascii_case("64Gram")
                    {
                        let mut r = RECT::default();
                        let _ = windows::Win32::UI::WindowsAndMessaging::GetWindowRect(hwnd, &mut r);
                        if r.right - r.left > 100 && r.bottom - r.top > 100 {
                            *out = Some(FoundClient {
                                hwnd,
                                name: stem.to_string(),
                            });
                            let _ = windows::Win32::Foundation::CloseHandle(proc_h);
                            return BOOL(0);
                        }
                    }
                }
            }
            let _ = windows::Win32::Foundation::CloseHandle(proc_h);
        }
        BOOL(1)
    }

    fn find_client() -> Result<FoundClient, String> {
        let mut found: Option<FoundClient> = None;
        unsafe {
            let _ = EnumWindows(Some(enum_cb), LPARAM(&mut found as *mut _ as isize));
        }
        found.ok_or_else(|| "请先打开 AyuGram 或 Telegram Desktop".into())
    }

    unsafe fn find_by_class(
        uia: &IUIAutomation,
        root: &IUIAutomationElement,
        cls: &str,
    ) -> Option<IUIAutomationElement> {
        let v = VARIANT::from(&BSTR::from(cls));
        let cond = uia.CreatePropertyCondition(UIA_ClassNamePropertyId, &v).ok()?;
        root.FindFirst(TreeScope_Descendants, &cond).ok()
    }

    unsafe fn find_by_type(
        uia: &IUIAutomation,
        root: &IUIAutomationElement,
        ctype: i32,
    ) -> Vec<IUIAutomationElement> {
        let v = VARIANT::from(ctype);
        let Ok(cond) = uia.CreatePropertyCondition(UIA_ControlTypePropertyId, &v) else {
            return vec![];
        };
        let Ok(arr) = root.FindAll(TreeScope_Descendants, &cond) else {
            return vec![];
        };
        let len = arr.Length().unwrap_or(0);
        let mut out = Vec::new();
        for idx in 0..len {
            if let Ok(el) = arr.GetElement(idx) {
                if !el.CurrentIsOffscreen().unwrap_or(true.into()).as_bool() {
                    out.push(el);
                }
            }
        }
        out
    }

    unsafe fn runtime_id(el: &IUIAutomationElement) -> String {
        let Ok(sa) = el.GetRuntimeId() else {
            return String::new();
        };
        if sa.is_null() {
            return String::new();
        }
        let mut lbound = 0i32;
        let mut ubound = -1i32;
        let _ = windows::Win32::System::Ole::SafeArrayGetLBound(sa, 1, &mut lbound);
        let _ = windows::Win32::System::Ole::SafeArrayGetUBound(sa, 1, &mut ubound);
        let mut parts = Vec::new();
        for idx in lbound..=ubound {
            let mut val = 0i32;
            if windows::Win32::System::Ole::SafeArrayGetElement(
                sa,
                &idx,
                &mut val as *mut _ as *mut _,
            )
            .is_ok()
            {
                parts.push(val.to_string());
            }
        }
        parts.join(",")
    }

    unsafe fn get_value(el: &IUIAutomationElement) -> Result<String, String> {
        let pat: IUIAutomationValuePattern = el
            .GetCurrentPatternAs(UIA_ValuePatternId)
            .map_err(|_| "无法读取输入框".to_string())?;
        let val = pat
            .CurrentValue()
            .map_err(|_| "无法读取输入框文本".to_string())?;
        Ok(val.to_string())
    }

    unsafe fn click_element(hwnd: HWND, el: &IUIAutomationElement) -> Result<(), String> {
        if GetForegroundWindow() != hwnd {
            return Err("客户端不在前台，已暂停以防误发".into());
        }
        let r = el
            .CurrentBoundingRectangle()
            .map_err(|_| "控件区域不可用".to_string())?;
        if r.right <= r.left || r.bottom <= r.top {
            return Err("控件不可见或不可操作".into());
        }
        let mut orig = POINT::default();
        let _ = GetCursorPos(&mut orig);
        let cx = r.left + (r.right - r.left) / 2;
        let cy = r.top + (r.bottom - r.top) / 2;
        let _ = SetCursorPos(cx, cy);
        mouse_event(MOUSEEVENTF_LEFTDOWN, 0, 0, 0, 0);
        mouse_event(MOUSEEVENTF_LEFTUP, 0, 0, 0, 0);
        let _ = SetCursorPos(orig.x, orig.y);
        Ok(())
    }

    unsafe fn paste() {
        keybd_event(VK_CONTROL.0 as u8, 0, Default::default(), 0);
        keybd_event(VK_V.0 as u8, 0, Default::default(), 0);
        keybd_event(VK_V.0 as u8, 0, KEYEVENTF_KEYUP, 0);
        keybd_event(VK_CONTROL.0 as u8, 0, KEYEVENTF_KEYUP, 0);
    }

    unsafe fn set_clipboard_text(text: &str) -> Result<(), String> {
        let mut wide: Vec<u16> = OsStr::new(text).encode_wide().collect();
        wide.push(0);
        let bytes = wide.len() * 2;
        for _ in 0..12 {
            if OpenClipboard(HWND::default()).is_ok() {
                let _ = EmptyClipboard();
                let mem = GlobalAlloc(GHND, bytes).map_err(|e| e.to_string())?;
                let ptr = GlobalLock(mem) as *mut u16;
                if ptr.is_null() {
                    let _ = CloseClipboard();
                    return Err("分配剪贴板内存失败".into());
                }
                std::ptr::copy_nonoverlapping(wide.as_ptr(), ptr, wide.len());
                let _ = GlobalUnlock(mem);
                let _ = SetClipboardData(CF_UNICODETEXT.0 as u32, HANDLE(mem.0));
                let _ = CloseClipboard();
                return Ok(());
            }
            thread::sleep(Duration::from_millis(120));
        }
        Err("无法打开剪贴板".into())
    }

    unsafe fn set_clipboard_file(path: &str) -> Result<(), String> {
        let mut wide: Vec<u16> = OsStr::new(path).encode_wide().collect();
        wide.push(0);
        wide.push(0);
        let header_size = std::mem::size_of::<DROPFILES>();
        let total = header_size + wide.len() * 2;
        for _ in 0..12 {
            if OpenClipboard(HWND::default()).is_ok() {
                let _ = EmptyClipboard();
                let mem: GLOBALHANDLE = GlobalAlloc(GHND, total)
                    .map_err(|e| e.to_string())?
                    .into();
                let ptr = GlobalLock(mem) as *mut u8;
                if ptr.is_null() {
                    let _ = CloseClipboard();
                    return Err("分配文件剪贴板失败".into());
                }
                let df = DROPFILES {
                    pFiles: header_size as u32,
                    pt: POINT { x: 0, y: 0 },
                    fNC: BOOL(0),
                    fWide: BOOL(1),
                };
                std::ptr::copy_nonoverlapping(
                    &df as *const DROPFILES as *const u8,
                    ptr,
                    header_size,
                );
                std::ptr::copy_nonoverlapping(
                    wide.as_ptr() as *const u8,
                    ptr.add(header_size),
                    wide.len() * 2,
                );
                let _ = GlobalUnlock(mem);
                let _ = SetClipboardData(CF_HDROP_ID, HANDLE(mem.0));
                let _ = CloseClipboard();
                return Ok(());
            }
            thread::sleep(Duration::from_millis(120));
        }
        Err("无法打开剪贴板".into())
    }

    pub fn send_file_via_local_client(
        path: String,
        caption: String,
        as_document: bool,
    ) -> Result<String, String> {
        let client = find_client()?;
        unsafe {
            let _ = CoInitializeEx(None, COINIT_APARTMENTTHREADED);
            let res = (|| -> Result<String, String> {
                let uia: IUIAutomation =
                    CoCreateInstance(&CUIAutomation, None, CLSCTX_INPROC_SERVER)
                        .map_err(|e| format!("无法初始化 UI Automation: {e}"))?;
                let hwnd = client.hwnd;
                let _ = ShowWindow(hwnd, SW_RESTORE);
                let _ = SetForegroundWindow(hwnd);
                thread::sleep(Duration::from_millis(350));
                if GetForegroundWindow() != hwnd {
                    return Err("客户端不在前台，已暂停以防误发".into());
                }
                let root = uia
                    .ElementFromHandle(hwnd)
                    .map_err(|_| "无法读取客户端窗口".to_string())?;
                let history = find_by_class(&uia, &root, "class HistoryWidget")
                    .or_else(|| find_by_class(&uia, &root, "class HistoryView::ChatWidget"))
                    .ok_or("未识别到目标聊天，请打开可以发送消息的聊天")?;
                let list = find_by_class(&uia, &history, "class HistoryInner")
                    .or_else(|| find_by_class(&uia, &history, "class HistoryView::ListWidget"))
                    .ok_or("请先进入目标聊天")?;
                let history_id = runtime_id(&list);
                if find_by_class(&uia, &root, "class SendFilesBox").is_some() {
                    return Err("请先关闭客户端中已有的发送窗口".into());
                }
                let input = find_by_class(&uia, &history, "class Ui::InputField::Inner")
                    .ok_or("未找到聊天输入框")?;
                if !get_value(&input)?.trim().is_empty() {
                    return Err("聊天有未发送的草稿，请先处理".into());
                }

                set_clipboard_file(&path)?;
                let _ = input.SetFocus();
                if GetForegroundWindow() != hwnd {
                    return Err("客户端不在前台，已暂停以防误发".into());
                }
                paste();

                let mut box_el = None;
                for _ in 0..40 {
                    thread::sleep(Duration::from_millis(250));
                    if GetForegroundWindow() != hwnd {
                        return Err("客户端不在前台，已暂停以防误发".into());
                    }
                    let h_now = find_by_class(&uia, &root, "class HistoryWidget")
                        .or_else(|| find_by_class(&uia, &root, "class HistoryView::ChatWidget"))
                        .ok_or("聊天已关闭")?;
                    let l_now = find_by_class(&uia, &h_now, "class HistoryInner")
                        .or_else(|| find_by_class(&uia, &h_now, "class HistoryView::ListWidget"))
                        .ok_or("聊天已关闭")?;
                    if runtime_id(&l_now) != history_id {
                        return Err("聊天发生变化，已暂停".into());
                    }
                    if let Some(b) = find_by_class(&uia, &root, "class SendFilesBox") {
                        box_el = Some(b);
                        break;
                    }
                }
                let mut box_el = box_el.ok_or("未打开视频发送窗口")?;
                let checkboxes = find_by_type(&uia, &box_el, UIA_CheckBoxControlTypeId.0);
                let target_cb = checkboxes.into_iter().find(|el| {
                    let name = el.CurrentName().map(|s| s.to_string()).unwrap_or_default();
                    let low = name.to_ascii_lowercase();
                    name.contains("以文件形式发送")
                        || low.contains("send as file")
                        || low.contains("send as a file")
                });
                if let Some(cb) = target_cb {
                    let pat: IUIAutomationTogglePattern = cb
                        .GetCurrentPatternAs(UIA_TogglePatternId)
                        .map_err(|_| "无法设置原始文件模式".to_string())?;
                    let is_on = pat.CurrentToggleState().ok() == Some(ToggleState_On);
                    if is_on != as_document {
                        click_element(hwnd, &cb)?;
                        thread::sleep(Duration::from_millis(600));
                    }
                    box_el = find_by_class(&uia, &root, "class SendFilesBox")
                        .ok_or("发送窗口消失")?;
                } else if as_document {
                    return Err("未找到原始文件选项，已暂停，请手动检查".into());
                }

                let field = find_by_class(&uia, &box_el, "class Ui::InputField::Inner")
                    .or_else(|| find_by_class(&uia, &box_el, "class Ui::InputField"))
                    .ok_or("未找到视频说明")?;
                if !get_value(&field)?.is_empty() {
                    return Err("说明已有内容，已停止".into());
                }
                let _ = field.SetFocus();
                set_clipboard_text(&caption)?;
                if GetForegroundWindow() != hwnd {
                    return Err("客户端不在前台，已暂停以防误发".into());
                }
                paste();
                thread::sleep(Duration::from_millis(500));
                if get_value(&field)? != caption {
                    return Err("无法确认说明已正确填入".into());
                }

                let layer = find_by_class(&uia, &root, "class Ui::BoxLayerWidget")
                    .ok_or("未找到发送按钮区域")?;
                let buttons = find_by_type(&uia, &layer, UIA_ButtonControlTypeId.0);
                let send_btn = buttons
                    .into_iter()
                    .find(|el| {
                        let name = el.CurrentName().map(|s| s.to_string()).unwrap_or_default();
                        name == "发送" || name.eq_ignore_ascii_case("Send")
                    })
                    .ok_or("无法唯一识别发送按钮")?;
                let _inv: IUIAutomationInvokePattern = send_btn
                    .GetCurrentPatternAs(UIA_InvokePatternId)
                    .map_err(|_| "发送按钮不可调用".to_string())?;
                click_element(hwnd, &send_btn)?;

                for _ in 0..40 {
                    thread::sleep(Duration::from_millis(250));
                    if find_by_class(&uia, &root, "class SendFilesBox").is_none() {
                        return Ok(client.name);
                    }
                }
                Err("发送窗口未关闭，需人工检查".into())
            })();
            CoUninitialize();
            res
        }
    }
}

#[cfg(not(windows))]
pub mod imp {
    pub fn send_file_via_local_client(
        _path: String,
        _caption: String,
        _as_document: bool,
    ) -> Result<String, String> {
        Err("本地客户端自动化仅支持 Windows".into())
    }
}

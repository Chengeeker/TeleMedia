(() => {
  const { core, event, dialog, opener } = window.__TAURI__ || {};
  const invoke = (cmd, args) => core.invoke(cmd, args);

  const TELEGRAM_LIMIT = 2_000_000_000;
  let dataDir = '';
  let mediaBusy = false;
  let uploadBusy = false;
  let mediaTasks = [];
  let queueJobs = [];
  let selectedMedia = new Set();
  let selectedQueue = new Set();
  let snackTimer = null;

  const $ = (id) => document.getElementById(id);
  const fmtGB = (b) => `${(b / 1e9).toFixed(3)} GB`;
  const fmtMB = (b) => `${(b / 1048576).toFixed(1)} MB`;
  const fmtDur = (sec) => {
    const s = Math.max(0, Math.floor(sec || 0));
    const h = Math.floor(s / 3600);
    const m = Math.floor((s % 3600) / 60);
    const r = s % 60;
    return [h, m, r].map((v) => String(v).padStart(2, '0')).join(':');
  };
  const baseName = (p) => (p || '').split(/[\\/]/).pop() || p;
  const uid = () => Math.random().toString(36).slice(2, 10) + Date.now().toString(36);

  function toast(msg) {
    const el = $('snackbar');
    el.textContent = msg;
    el.classList.add('show');
    clearTimeout(snackTimer);
    snackTimer = setTimeout(() => el.classList.remove('show'), 2800);
  }

  function badgeClass(state) {
    if (!state) return '';
    if (state.startsWith('失败') || state.includes('错误')) return 'err';
    if (state.includes('完成') || state.startsWith('已发送') || state.startsWith('已符合')) return 'ok';
    if (state.includes('超过 2 GB') || state.includes('待核验') || state.includes('加入上传队列失败')) return 'warn';
    return '';
  }

  // Theme handling (Hinge M3 Light / Dark / System)
  const systemDark = window.matchMedia('(prefers-color-scheme: dark)');
  function applyTheme(pref) {
    localStorage.setItem('telemedia-theme', pref);
    const resolved = pref === 'system' ? (systemDark.matches ? 'dark' : 'light') : pref;
    document.documentElement.setAttribute('data-theme', resolved);
    document.querySelectorAll('#theme-switch button').forEach((b) => {
      b.classList.toggle('active', b.dataset.themeOpt === pref);
    });
  }
  systemDark.addEventListener('change', () => {
    if ((localStorage.getItem('telemedia-theme') || 'system') === 'system') applyTheme('system');
  });

  // Navigation Rail
  const TITLES = {
    media: ['视频压缩 / 无损分割', '全程本地处理 · CUDA 硬解直通 + P4 单遍速度优先 · 保留原视频'],
    upload: ['批量上传', '本地客户端模式（AyuGram / Telegram Desktop / 64Gram）· SHA-256 本地去重'],
    history: ['历史标题整理', '独立 TDLib API 模式说明'],
    settings: ['设置与诊断', 'Hinge M3 主题切换、数据目录与错误日志'],
  };
  let activeTab = 'media';
  function switchTab(tab) {
    activeTab = tab;
    document.querySelectorAll('.nav-item').forEach((b) => b.classList.toggle('active', b.dataset.tab === tab));
    document.querySelectorAll('.view-panel').forEach((p) => p.classList.toggle('active', p.id === `panel-${tab}`));
    const [t, s] = TITLES[tab] || TITLES.media;
    $('page-title').textContent = t;
    $('page-subtitle').textContent = s;
    if (tab === 'settings') refreshLog();
  }

  // Rendering
  function renderMedia() {
    const tbody = $('media-tbody');
    tbody.innerHTML = '';
    $('media-empty').style.display = mediaTasks.length ? 'none' : 'block';
    for (const task of mediaTasks) {
      const tr = document.createElement('tr');
      if (selectedMedia.has(task.id)) tr.classList.add('selected');
      tr.dataset.id = task.id;
      tr.innerHTML = `
        <td title="${escapeAttr(task.path)}">${escapeHtml(task.name)}</td>
        <td>${fmtGB(task.size)}</td>
        <td title="${escapeAttr(task.info)}">${escapeHtml(task.info)}</td>
        <td><span class="badge ${badgeClass(task.state)}" title="${escapeAttr(task.state)}">${escapeHtml(task.state)}</span></td>
        <td title="${escapeAttr(task.resultText)}">${escapeHtml(task.resultText)}</td>
      `;
      tr.addEventListener('click', (e) => {
        if (e.ctrlKey || e.metaKey) {
          if (selectedMedia.has(task.id)) selectedMedia.delete(task.id);
          else selectedMedia.add(task.id);
        } else {
          selectedMedia = new Set([task.id]);
        }
        renderMedia();
      });
      tbody.appendChild(tr);
    }
  }

  function renderQueue() {
    const tbody = $('queue-tbody');
    tbody.innerHTML = '';
    $('queue-empty').style.display = queueJobs.length ? 'none' : 'block';
    $('queue-summary').textContent = `${queueJobs.length} 个任务`;
    for (const job of queueJobs) {
      const tr = document.createElement('tr');
      if (selectedQueue.has(job.path)) tr.classList.add('selected');
      const tdName = document.createElement('td');
      tdName.title = job.path;
      tdName.textContent = job.name;

      const tdCap = document.createElement('td');
      const inp = document.createElement('input');
      inp.className = 'caption-edit';
      inp.type = 'text';
      inp.value = job.caption;
      inp.addEventListener('click', (e) => e.stopPropagation());
      inp.addEventListener('change', () => {
        job.caption = inp.value;
        persistQueue();
      });
      tdCap.appendChild(inp);

      const tdSize = document.createElement('td');
      tdSize.textContent = job.size ? fmtMB(job.size) : '';

      const tdState = document.createElement('td');
      const span = document.createElement('span');
      span.className = `badge ${badgeClass(job.state)}`;
      span.title = job.state;
      span.textContent = job.state;
      tdState.appendChild(span);

      tr.append(tdName, tdCap, tdSize, tdState);
      tr.addEventListener('click', (e) => {
        if (e.ctrlKey || e.metaKey) {
          if (selectedQueue.has(job.path)) selectedQueue.delete(job.path);
          else selectedQueue.add(job.path);
        } else {
          selectedQueue = new Set([job.path]);
        }
        renderQueue();
      });
      tbody.appendChild(tr);
    }
  }

  function escapeHtml(s) {
    return String(s ?? '').replace(/[&<>"']/g, (c) => ({ '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;', "'": '&#39;' }[c]));
  }
  const escapeAttr = escapeHtml;

  async function persistQueue() {
    const rows = queueJobs
      .filter((j) => !j.state.startsWith('已发送') && !j.state.startsWith('已存在'))
      .map((j) => ({ path: j.path, caption: j.caption }));
    try {
      await invoke('save_queue_rows', { rows });
    } catch (e) {
      toast(`保存队列失败：${e}`);
    }
  }

  async function addMediaFromPaths(paths) {
    if (mediaBusy || !paths?.length) return;
    const files = await invoke('scan_video_paths', { paths });
    let added = 0;
    for (const f of files) {
      if (mediaTasks.some((t) => t.path.toLowerCase() === f.path.toLowerCase())) continue;
      const existingJob = queueJobs.find((j) => j.path.toLowerCase() === f.path.toLowerCase());
      mediaTasks.push({
        id: uid(),
        path: f.path,
        name: f.name,
        caption: existingJob?.caption || f.caption,
        size: f.size,
        info: '等待分析',
        state: '待处理',
        resultText: '',
        result: null,
      });
      added++;
    }
    renderMedia();
    $('media-status').textContent = `${mediaTasks.length} 个待处理文件${added ? `（新增 ${added}）` : ''}`;
  }

  async function addQueueFromPaths(paths) {
    if (uploadBusy || mediaBusy || !paths?.length) return;
    const files = await invoke('scan_video_paths', { paths });
    const preferMeta = $('prefer-metadata').checked;
    let added = 0;
    for (const f of files) {
      if (queueJobs.some((j) => j.path.toLowerCase() === f.path.toLowerCase())) continue;
      let caption = f.caption;
      if (preferMeta) {
        try {
          const info = await invoke('probe_video', { path: f.path });
          if (info.title) caption = info.title;
        } catch {}
      }
      queueJobs.push({
        path: f.path,
        name: f.name,
        caption,
        size: f.size,
        state: f.size > TELEGRAM_LIMIT ? '超过 2 GB · 请压缩或分割' : '等待上传',
      });
      added++;
    }
    renderQueue();
    await persistQueue();
    if (added) toast(`已添加 ${added} 个视频到上传队列`);
  }

  async function pickFiles() {
    const res = await dialog.open({
      multiple: true,
      filters: [{ name: '视频', extensions: ['mp4', 'mkv', 'mov', 'avi', 'wmv', 'webm', 'flv', 'm4v', 'ts'] }],
    });
    return Array.isArray(res) ? res : (res ? [res] : []);
  }

  async function pickFolder() {
    const res = await dialog.open({ directory: true, multiple: false });
    return res ? [res] : [];
  }

  async function addProcessedToQueue(task, replace) {
    const r = task.result;
    if (!r) return;
    const originalIdx = queueJobs.findIndex((j) => j.path.toLowerCase() === task.path.toLowerCase());
    for (let i = 0; i < r.files.length; i++) {
      const file = r.files[i];
      if (queueJobs.some((j) => j.path.toLowerCase() === file.toLowerCase())) continue;
      let size = 0;
      try {
        const info = await invoke('probe_video', { path: file });
        size = info.bytes;
      } catch {}
      queueJobs.push({
        path: file,
        name: baseName(file),
        caption: r.files.length === 1 ? task.caption : `${task.caption} · 第 ${i + 1}/${r.files.length} 段`,
        size,
        state: '等待上传',
      });
    }
    if (
      replace &&
      originalIdx >= 0 &&
      !r.files.some((x) => x.toLowerCase() === task.path.toLowerCase())
    ) {
      queueJobs.splice(originalIdx, 1);
    }
    renderQueue();
    await persistQueue();
  }

  function setMediaBusy(busy) {
    mediaBusy = busy;
    $('btn-media-start').disabled = busy;
    $('btn-media-cancel').disabled = !busy;
    $('media-method').disabled = busy;
    $('media-target').disabled = busy;
    $('media-output').disabled = busy;
    $('media-auto-queue').disabled = busy;
    $('media-replace').disabled = busy;
  }

  async function startMedia() {
    if (mediaBusy || uploadBusy) {
      toast('请先停止其他任务');
      return;
    }
    const gb = parseFloat($('media-target').value);
    if (!Number.isFinite(gb) || gb < 0.01 || gb > 1.99) {
      $('media-status').textContent = '目标大小须在 0.01 至 1.99 GB 之间。';
      return;
    }
    const targetBytes = Math.round(gb * 1_000_000_000);
    const method = $('media-method').value;
    const outputDir = $('media-output').value.trim();
    if (!outputDir) {
      toast('请指定输出目录');
      return;
    }
    const chosen = selectedMedia.size > 0
      ? mediaTasks.filter((t) => selectedMedia.has(t.id))
      : mediaTasks;
    const list = chosen.filter((t) => !t.result);
    if (!list.length) {
      $('media-status').textContent = '没有待处理的视频；可移除并重新添加。';
      return;
    }

    const autoQueue = $('media-auto-queue').checked;
    const replace = $('media-replace').checked;
    setMediaBusy(true);
    let done = 0, failed = 0, cancelled = false;

    for (const task of list) {
      task.state = '正在读取视频信息';
      $('media-progress-bar').style.width = '0%';
      $('media-pct').textContent = '0%';
      renderMedia();
      try {
        const info = await invoke('probe_video', { path: task.path });
        task.info = `${info.codec.toUpperCase()} · ${info.width}×${info.height} · ${fmtDur(info.duration)} · ${info.frame_rate} fps`;
        renderMedia();

        const res = await invoke('process_media_task', {
          taskId: task.id,
          source: task.path,
          outputDir,
          targetBytes,
          method,
        });
        task.result = res;
        const saved = (100 * (1 - res.bytes / Math.max(1, task.size))).toFixed(1);
        task.resultText = `${res.files.length} 个 · ${fmtGB(res.bytes)} · ${saved}% 节省`;
        const okState = res.method.startsWith('已符合目标') ? res.method : '完成 · 已检查文件大小';
        task.state = okState;
        done++;

        if (autoQueue) {
          try {
            await addProcessedToQueue(task, replace);
          } catch (qerr) {
            task.state = `${okState}（加入上传队列失败：${qerr}）`;
          }
        }
      } catch (err) {
        if (err === '__CANCELLED__') {
          task.state = '已取消（原视频保留）';
          cancelled = true;
          renderMedia();
          break;
        }
        task.state = `失败：${err}`;
        failed++;
      }
      renderMedia();
    }

    setMediaBusy(false);
    if (done === list.length) {
      $('media-progress-bar').style.width = '100%';
      $('media-pct').textContent = '100%';
    }
    $('media-status').textContent = `处理结束：成功 ${done} 项，失败 ${failed} 项${cancelled ? '，已取消剩余任务' : ''}。原视频未删除。`;
    toast(`处理结束：成功 ${done}，失败 ${failed}`);
  }

  async function startUpload() {
    if (uploadBusy || mediaBusy) {
      toast('请先停止其他任务');
      return;
    }
    const target = $('local-target').value.trim();
    if (!target) {
      toast('请先填写目标聊天标记（例如：收藏夹）');
      $('local-target').focus();
      return;
    }
    await invoke('save_target_name', { target });
    if (!queueJobs.length) {
      toast('上传队列为空');
      return;
    }
    const asDoc = $('as-document').checked;
    uploadBusy = true;
    await invoke('reset_upload_cancel');
    $('btn-q-start').disabled = true;

    for (const job of queueJobs) {
      if (job.state.startsWith('已发送') || job.state.startsWith('已存在')) continue;
      job.state = '正在计算哈希 / 操作客户端…';
      renderQueue();
      try {
        const res = await invoke('send_local_item', {
          target,
          path: job.path,
          caption: job.caption,
          asDocument: asDoc,
        });
        if (res === 'EXISTS') job.state = '已存在（本地确认记录）';
        else if (res === 'UNKNOWN') job.state = '待核验：请确认客户端内是否已上传';
        else job.state = '已交给客户端 · 待核验';
      } catch (err) {
        if (err === '__CANCELLED__') {
          job.state = '已暂停';
          renderQueue();
          break;
        }
        job.state = String(err);
        renderQueue();
        toast(`批量上传已暂停：${err}`);
        break;
      }
      renderQueue();
      await persistQueue();
    }

    uploadBusy = false;
    $('btn-q-start').disabled = false;
    toast('本轮本地操作结束');
  }

  async function refreshLog() {
    const text = await invoke('read_error_log');
    $('error-log-box').textContent = text.trim() || '暂无错误日志';
  }

  async function openLocal(path) {
    if (!path) return;
    try {
      await opener.openPath(path);
    } catch (e) {
      toast(`无法打开：${e}`);
    }
  }

  async function wireEvents() {
    // Theme
    const savedTheme = localStorage.getItem('telemedia-theme') || 'system';
    applyTheme(savedTheme);
    document.querySelectorAll('#theme-switch button').forEach((b) => {
      b.addEventListener('click', () => applyTheme(b.dataset.themeOpt));
    });

    // Nav
    document.querySelectorAll('.nav-item').forEach((b) => {
      b.addEventListener('click', () => switchTab(b.dataset.tab));
    });

    // Media buttons
    $('btn-media-add-files').addEventListener('click', async () => addMediaFromPaths(await pickFiles()));
    $('btn-media-add-folder').addEventListener('click', async () => addMediaFromPaths(await pickFolder()));
    $('btn-media-from-oversize').addEventListener('click', async () => {
      const oversize = queueJobs.filter((j) => j.size > TELEGRAM_LIMIT).map((j) => j.path);
      if (!oversize.length) { toast('上传队列没有超过 2 GB 的视频'); return; }
      await addMediaFromPaths(oversize);
      switchTab('media');
    });
    $('btn-media-remove').addEventListener('click', () => {
      if (mediaBusy) return;
      mediaTasks = mediaTasks.filter((t) => !selectedMedia.has(t.id));
      selectedMedia.clear();
      renderMedia();
    });
    $('btn-media-clear').addEventListener('click', () => {
      if (mediaBusy) return;
      mediaTasks = [];
      selectedMedia.clear();
      renderMedia();
      $('media-status').textContent = '列表已清空，未删除文件';
    });
    $('btn-media-choose-out').addEventListener('click', async () => {
      const [dir] = await pickFolder();
      if (dir) $('media-output').value = dir;
    });
    $('btn-media-start').addEventListener('click', startMedia);
    $('btn-media-cancel').addEventListener('click', () => {
      invoke('cancel_media');
      $('media-status').textContent = '正在取消，保留原视频…';
    });
    $('btn-media-queue-results').addEventListener('click', async () => {
      const list = mediaTasks.filter((t) => selectedMedia.has(t.id) && t.result);
      if (!list.length) { toast('请选择已经处理完成的视频'); return; }
      try {
        for (const t of list) await addProcessedToQueue(t, $('media-replace').checked);
        toast('已加入上传队列');
      } catch (e) {
        toast(`加入上传队列失败：${e}`);
      }
    });
    $('btn-media-open-src').addEventListener('click', () => {
      const t = mediaTasks.find((x) => selectedMedia.has(x.id));
      if (t) openLocal(t.path);
    });
    $('btn-media-open-res').addEventListener('click', () => {
      const t = mediaTasks.find((x) => selectedMedia.has(x.id));
      if (t?.result?.files?.[0]) openLocal(t.result.files[0]);
    });
    $('btn-media-open-dir').addEventListener('click', () => {
      const t = mediaTasks.find((x) => selectedMedia.has(x.id));
      if (t?.result?.files?.[0]) {
        const p = t.result.files[0];
        openLocal(p.slice(0, Math.max(p.lastIndexOf('\\'), p.lastIndexOf('/'))));
      } else {
        openLocal($('media-output').value);
      }
    });

    // Queue buttons
    $('btn-q-add-files').addEventListener('click', async () => addQueueFromPaths(await pickFiles()));
    $('btn-q-add-folder').addEventListener('click', async () => addQueueFromPaths(await pickFolder()));
    $('btn-q-process-oversize').addEventListener('click', async () => {
      const oversize = queueJobs.filter((j) => j.size > TELEGRAM_LIMIT).map((j) => j.path);
      if (!oversize.length) { toast('没有超过 2 GB 的视频'); return; }
      await addMediaFromPaths(oversize);
      switchTab('media');
    });
    $('btn-q-process-selected').addEventListener('click', async () => {
      const paths = [...selectedQueue];
      if (!paths.length) { toast('请先选中队列中的视频'); return; }
      await addMediaFromPaths(paths);
      switchTab('media');
    });
    $('btn-q-start').addEventListener('click', startUpload);
    $('btn-q-pause').addEventListener('click', () => {
      invoke('cancel_upload');
      toast('已请求停止后续发送');
    });
    $('btn-q-confirm').addEventListener('click', async () => {
      const target = $('local-target').value.trim();
      if (!target) { toast('请填写对应的目标聊天标记'); return; }
      const paths = [...selectedQueue];
      if (!paths.length) { toast('请先选中已确认上传的视频'); return; }
      const count = await invoke('confirm_local_sent', { target, paths });
      for (const j of queueJobs) {
        if (paths.includes(j.path) && j.state.includes('待核验')) j.state = '已发送 · 人工确认';
      }
      renderQueue();
      await persistQueue();
      toast(`已确认 ${count} 项上传完成`);
    });
    $('btn-q-retry').addEventListener('click', () => {
      for (const j of queueJobs) {
        if (j.state.startsWith('失败')) j.state = '等待上传';
      }
      renderQueue();
    });
    $('btn-q-remove').addEventListener('click', async () => {
      if (!selectedQueue.size) return;
      queueJobs = queueJobs.filter((j) => !selectedQueue.has(j.path));
      selectedQueue.clear();
      renderQueue();
      await persistQueue();
    });
    $('btn-q-clear').addEventListener('click', async () => {
      if (!queueJobs.length) return;
      if (!confirm(`清空 ${queueJobs.length} 个队列任务？（不删除本地文件）`)) return;
      queueJobs = [];
      selectedQueue.clear();
      renderQueue();
      await persistQueue();
    });
    $('local-target').addEventListener('change', () => {
      invoke('save_target_name', { target: $('local-target').value.trim() });
    });

    // Settings
    $('btn-open-data-dir').addEventListener('click', () => openLocal(dataDir));
    $('btn-refresh-log').addEventListener('click', refreshLog);
    $('btn-clear-log').addEventListener('click', async () => {
      await invoke('clear_error_log');
      await refreshLog();
      toast('日志已清空');
    });

    // Keyboard shortcuts
    window.addEventListener('keydown', (e) => {
      if (e.target.tagName === 'INPUT' || e.target.tagName === 'TEXTAREA') return;
      if (e.key === 'Delete' && activeTab === 'upload') {
        $('btn-q-remove').click();
      } else if (e.key === 'Delete' && activeTab === 'media') {
        $('btn-media-remove').click();
      } else if ((e.ctrlKey || e.metaKey) && e.key.toLowerCase() === 'a') {
        if (activeTab === 'upload') {
          e.preventDefault();
          selectedQueue = new Set(queueJobs.map((j) => j.path));
          renderQueue();
        } else if (activeTab === 'media') {
          e.preventDefault();
          selectedMedia = new Set(mediaTasks.map((t) => t.id));
          renderMedia();
        }
      }
    });

    // Tauri progress event
    if (event?.listen) {
      await event.listen('media-progress', (ev) => {
        const p = ev.payload;
        const task = mediaTasks.find((t) => t.id === p.task_id);
        if (task && !task.result) {
          task.state = `${p.percent.toFixed(1)}% · ${p.detail}`;
          $('media-progress-bar').style.width = `${Math.min(100, Math.max(0, p.percent))}%`;
          $('media-pct').textContent = `${p.percent.toFixed(1)}%`;
          $('media-status').textContent = `${task.name} · ${p.detail}`;
          renderMedia();
        }
      });

      // Tauri drag-drop
      const dz = $('drop-zone');
      await event.listen('tauri://drag-enter', () => dz.classList.add('drag-over'));
      await event.listen('tauri://drag-leave', () => dz.classList.remove('drag-over'));
      await event.listen('tauri://drag-drop', async (ev) => {
        dz.classList.remove('drag-over');
        const paths = ev.payload?.paths || [];
        if (!paths.length) return;
        if (activeTab === 'upload') await addQueueFromPaths(paths);
        else await addMediaFromPaths(paths);
      });
    }

    // Load initial data from Rust
    try {
      const init = await invoke('get_init_data');
      dataDir = init.data_dir;
      $('settings-data-dir').textContent = dataDir;
      $('media-output').value = init.output_dir;
      $('local-target').value = init.local_target || '';
      queueJobs = (init.queue || []).map((r) => ({
        path: r.path,
        name: baseName(r.path),
        caption: r.caption,
        size: 0,
        state: '待重新确认',
      }));
      renderQueue();
      renderMedia();
    } catch (e) {
      $('media-status').textContent = `初始化失败：${e}`;
    }
  }

  document.addEventListener('DOMContentLoaded', wireEvents);
})();

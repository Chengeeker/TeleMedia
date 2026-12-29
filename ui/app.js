(() => {
  const { core, event, dialog, opener, window: tauriWindow } = window.__TAURI__ || {};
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

  // Hinge M3 Palettes (verbatim from Hinge/windows/Hinge.App/ThemeBrushes.cs)
  const PALETTES = {
    blue: {
      light: { primary: '#39608F', onPrimary: '#FFFFFF', primaryContainer: '#D3E4FF', onPrimaryContainer: '#1E4876', secondary: '#545F70', onSecondary: '#FFFFFF', secondaryContainer: '#D8E3F8', onSecondaryContainer: '#3C4758', surface: '#F8F9FF', surfaceLowest: '#FFFFFF', surfaceLow: '#F2F3FA', surfaceContainer: '#ECEDF4', surfaceHigh: '#E7E8EE', surfaceHighest: '#E1E2E8', onSurface: '#191C20', onSurfaceVariant: '#43474E', outline: '#73777F', outlineVariant: '#C3C6CF' },
      dark:  { primary: '#A3C9FE', onPrimary: '#00315B', primaryContainer: '#1E4876', onPrimaryContainer: '#D3E4FF', secondary: '#BCC7DB', onSecondary: '#263141', secondaryContainer: '#3C4758', onSecondaryContainer: '#D8E3F8', surface: '#111215', surfaceLowest: '#0C0E13', surfaceLow: '#191C20', surfaceContainer: '#202125', surfaceHigh: '#272A2F', surfaceHighest: '#32353A', onSurface: '#E1E2E8', onSurfaceVariant: '#C3C6CF', outline: '#8D9199', outlineVariant: '#43474E' },
    },
    teal: {
      light: { primary: '#006A60', onPrimary: '#FFFFFF', primaryContainer: '#9EF2E4', onPrimaryContainer: '#005048', secondary: '#4A635F', onSecondary: '#FFFFFF', secondaryContainer: '#CCE8E2', onSecondaryContainer: '#334B47', surface: '#F4FBF8', surfaceLowest: '#FFFFFF', surfaceLow: '#EFF5F2', surfaceContainer: '#E9EFED', surfaceHigh: '#E3EAE7', surfaceHighest: '#DDE4E1', onSurface: '#161D1B', onSurfaceVariant: '#3F4947', outline: '#6F7977', outlineVariant: '#BEC9C6' },
      dark:  { primary: '#82D5C8', onPrimary: '#003731', primaryContainer: '#005048', onPrimaryContainer: '#9EF2E4', secondary: '#B1CCC6', onSecondary: '#1C3531', secondaryContainer: '#334B47', onSecondaryContainer: '#CCE8E2', surface: '#111215', surfaceLowest: '#090F0E', surfaceLow: '#161D1B', surfaceContainer: '#202125', surfaceHigh: '#252B2A', surfaceHighest: '#303635', onSurface: '#DDE4E1', onSurfaceVariant: '#BEC9C6', outline: '#899390', outlineVariant: '#3F4947' },
    },
    sage: {
      light: { primary: '#3E6837', onPrimary: '#FFFFFF', primaryContainer: '#BEF0B2', onPrimaryContainer: '#265022', secondary: '#53634E', onSecondary: '#FFFFFF', secondaryContainer: '#D6E8CD', onSecondaryContainer: '#3C4B37', surface: '#F7FBF1', surfaceLowest: '#FFFFFF', surfaceLow: '#F2F5EB', surfaceContainer: '#ECEFE5', surfaceHigh: '#E6E9E0', surfaceHighest: '#E0E4DA', onSurface: '#191D17', onSurfaceVariant: '#42493F', outline: '#73796E', outlineVariant: '#C2C8BC' },
      dark:  { primary: '#A3D397', onPrimary: '#0E380D', primaryContainer: '#265022', onPrimaryContainer: '#BEF0B2', secondary: '#BACCB2', onSecondary: '#263422', secondaryContainer: '#3C4B37', onSecondaryContainer: '#D6E8CD', surface: '#111215', surfaceLowest: '#0B0F0A', surfaceLow: '#191D17', surfaceContainer: '#202125', surfaceHigh: '#272B25', surfaceHighest: '#323630', onSurface: '#E0E4DA', onSurfaceVariant: '#C2C8BC', outline: '#8C9388', outlineVariant: '#42493F' },
    },
    orange: {
      light: { primary: '#855318', onPrimary: '#FFFFFF', primaryContainer: '#FFDCBE', onPrimaryContainer: '#693C00', secondary: '#725A42', onSecondary: '#FFFFFF', secondaryContainer: '#FEDCBE', onSecondaryContainer: '#59422C', surface: '#FFF8F5', surfaceLowest: '#FFFFFF', surfaceLow: '#FFF1E7', surfaceContainer: '#FAEBE0', surfaceHigh: '#F4E5DB', surfaceHighest: '#EFE0D5', onSurface: '#211A14', onSurfaceVariant: '#51453A', outline: '#837468', outlineVariant: '#D5C3B5' },
      dark:  { primary: '#FDB975', onPrimary: '#4A2800', primaryContainer: '#693C00', onPrimaryContainer: '#FFDCBE', secondary: '#E1C1A4', onSecondary: '#402C18', secondaryContainer: '#59422C', onSecondaryContainer: '#FEDCBE', surface: '#111215', surfaceLowest: '#130D07', surfaceLow: '#211A14', surfaceContainer: '#202125', surfaceHigh: '#302822', surfaceHighest: '#3C332C', onSurface: '#EFE0D5', onSurfaceVariant: '#D5C3B5', outline: '#9D8E81', outlineVariant: '#51453A' },
    },
    neutral: {
      light: { primary: '#516164', onPrimary: '#FFFFFF', primaryContainer: '#D4E6E9', onPrimaryContainer: '#39494C', secondary: '#576062', onSecondary: '#FFFFFF', secondaryContainer: '#DBE4E6', onSecondaryContainer: '#3F484A', surface: '#FAF9F9', surfaceLowest: '#FFFFFF', surfaceLow: '#F4F3F3', surfaceContainer: '#EFEDED', surfaceHigh: '#E9E8E8', surfaceHighest: '#E3E2E2', onSurface: '#1B1C1C', onSurfaceVariant: '#464747', outline: '#777777', outlineVariant: '#C7C6C6' },
      dark:  { primary: '#B8CACD', onPrimary: '#233336', primaryContainer: '#39494C', onPrimaryContainer: '#D4E6E9', secondary: '#BFC8CA', onSecondary: '#293234', secondaryContainer: '#3F484A', onSecondaryContainer: '#DBE4E6', surface: '#111215', surfaceLowest: '#0D0E0F', surfaceLow: '#1B1C1C', surfaceContainer: '#202125', surfaceHigh: '#292A2A', surfaceHighest: '#343535', onSurface: '#E3E2E2', onSurfaceVariant: '#C7C6C6', outline: '#919191', outlineVariant: '#464747' },
    },
    purple: {
      light: { primary: '#6750A4', onPrimary: '#FFFFFF', primaryContainer: '#EADDFF', onPrimaryContainer: '#21005D', secondary: '#625B71', onSecondary: '#FFFFFF', secondaryContainer: '#E8DEF8', onSecondaryContainer: '#4A4458', surface: '#FEF7FF', surfaceLowest: '#FFFFFF', surfaceLow: '#F7F2FA', surfaceContainer: '#F3EDF7', surfaceHigh: '#ECE6F0', surfaceHighest: '#E6E0E9', onSurface: '#1D1B20', onSurfaceVariant: '#49454F', outline: '#79747E', outlineVariant: '#CAC4D0' },
      dark:  { primary: '#CFBDFE', onPrimary: '#36275D', primaryContainer: '#4D3D75', onPrimaryContainer: '#E9DDFF', secondary: '#CBC2DB', onSecondary: '#332D41', secondaryContainer: '#4A4458', onSecondaryContainer: '#E8DEF8', surface: '#111215', surfaceLowest: '#0F0D13', surfaceLow: '#1D1B20', surfaceContainer: '#202125', surfaceHigh: '#2B292F', surfaceHighest: '#36343A', onSurface: '#E6E0E9', onSurfaceVariant: '#CAC4CF', outline: '#948F99', outlineVariant: '#49454E' },
    },
  };

  function hexToHsl(hex) {
    const m = /^#?([0-9a-f]{2})([0-9a-f]{2})([0-9a-f]{2})$/i.exec(hex);
    if (!m) return { h: 213, s: 43, l: 39 };
    const r = parseInt(m[1], 16) / 255, g = parseInt(m[2], 16) / 255, b = parseInt(m[3], 16) / 255;
    const max = Math.max(r, g, b), min = Math.min(r, g, b), d = max - min;
    let h = 0;
    const l = (max + min) / 2;
    const s = d === 0 ? 0 : d / (1 - Math.abs(2 * l - 1));
    if (d !== 0) {
      if (max === r) h = ((g - b) / d + (g < b ? 6 : 0)) * 60;
      else if (max === g) h = ((b - r) / d + 2) * 60;
      else h = ((r - g) / d + 4) * 60;
    }
    return { h: Math.round(h), s: Math.round(s * 100), l: Math.round(l * 100) };
  }

  function hslCss(h, s, l) {
    return `hsl(${h} ${Math.max(0, Math.min(100, s))}% ${Math.max(0, Math.min(100, l))}%)`;
  }

  function deriveCustomPalette(hex, mode) {
    const { h, s } = hexToHsl(hex);
    const sat = Math.min(72, Math.max(18, s));
    const sec = Math.max(10, Math.round(sat * 0.35));
    const neu = Math.min(14, Math.round(sat * 0.14));
    if (mode === 'dark') {
      return {
        primary: hslCss(h, Math.min(82, sat + 10), 78),
        onPrimary: hslCss(h, sat, 18),
        primaryContainer: hslCss(h, sat, 28),
        onPrimaryContainer: hslCss(h, Math.min(82, sat + 10), 90),
        secondary: hslCss(h, sec, 76),
        onSecondary: hslCss(h, sec, 18),
        secondaryContainer: hslCss(h, sec, 27),
        onSecondaryContainer: hslCss(h, sec, 88),
        surface: '#111215',
        surfaceLowest: hslCss(h, neu, 5),
        surfaceLow: hslCss(h, neu, 11),
        surfaceContainer: '#202125',
        surfaceHigh: hslCss(h, neu, 17),
        surfaceHighest: hslCss(h, neu, 22),
        onSurface: hslCss(h, neu, 90),
        onSurfaceVariant: hslCss(h, neu, 78),
        outline: hslCss(h, neu, 58),
        outlineVariant: hslCss(h, neu, 28),
      };
    }
    return {
      primary: hslCss(h, sat, 36),
      onPrimary: '#FFFFFF',
      primaryContainer: hslCss(h, Math.min(85, sat + 14), 89),
      onPrimaryContainer: hslCss(h, sat, 19),
      secondary: hslCss(h, sec, 39),
      onSecondary: '#FFFFFF',
      secondaryContainer: hslCss(h, sec, 90),
      onSecondaryContainer: hslCss(h, sec, 22),
      surface: hslCss(h, neu, 98),
      surfaceLowest: '#FFFFFF',
      surfaceLow: hslCss(h, neu, 95),
      surfaceContainer: hslCss(h, neu, 93),
      surfaceHigh: hslCss(h, neu, 91),
      surfaceHighest: hslCss(h, neu, 89),
      onSurface: hslCss(h, neu, 11),
      onSurfaceVariant: hslCss(h, neu, 28),
      outline: hslCss(h, neu, 47),
      outlineVariant: hslCss(h, neu, 78),
    };
  }

  function applyPalette(name, customHex) {
    const palName = name || localStorage.getItem('telemedia-palette') || 'blue';
    const hex = customHex || localStorage.getItem('telemedia-custom-hex') || '#39608F';
    localStorage.setItem('telemedia-palette', palName);
    localStorage.setItem('telemedia-custom-hex', hex);
    const mode = document.documentElement.getAttribute('data-theme') || 'light';
    const tokens = palName === 'custom'
      ? deriveCustomPalette(hex, mode)
      : (PALETTES[palName] || PALETTES.blue)[mode];
    const root = document.documentElement.style;
    root.setProperty('--md-primary', tokens.primary);
    root.setProperty('--md-on-primary', tokens.onPrimary);
    root.setProperty('--md-primary-container', tokens.primaryContainer);
    root.setProperty('--md-on-primary-container', tokens.onPrimaryContainer);
    root.setProperty('--md-secondary', tokens.secondary);
    root.setProperty('--md-on-secondary', tokens.onSecondary);
    root.setProperty('--md-secondary-container', tokens.secondaryContainer);
    root.setProperty('--md-on-secondary-container', tokens.onSecondaryContainer);
    root.setProperty('--md-surface', tokens.surface);
    root.setProperty('--md-surface-lowest', tokens.surfaceLowest);
    root.setProperty('--md-surface-low', tokens.surfaceLow);
    root.setProperty('--md-surface-container', tokens.surfaceContainer);
    root.setProperty('--md-surface-high', tokens.surfaceHigh);
    root.setProperty('--md-surface-highest', tokens.surfaceHighest);
    root.setProperty('--md-card-bg', mode === 'dark' ? '#1B1C20' : tokens.surfaceLow);
    root.setProperty('--md-nav-bg', mode === 'dark' ? '#16171B' : tokens.surfaceContainer);
    root.setProperty('--md-on-surface', tokens.onSurface);
    root.setProperty('--md-on-surface-variant', tokens.onSurfaceVariant);
    root.setProperty('--md-outline', tokens.outline);
    root.setProperty('--md-outline-variant', tokens.outlineVariant);

    document.querySelectorAll('#palette-switch .swatch-btn').forEach((b) => {
      b.classList.toggle('active', b.dataset.palette === palName);
    });
    const wrap = $('custom-palette-wrap');
    if (wrap) wrap.classList.toggle('active', palName === 'custom');
    const picker = $('custom-palette-color');
    if (picker && picker.value.toLowerCase() !== hex.toLowerCase()) picker.value = hex;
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
    applyPalette();
  }
  systemDark.addEventListener('change', () => {
    if ((localStorage.getItem('telemedia-theme') || 'system') === 'system') applyTheme('system');
  });

  // Navigation Pane
  let activeTab = 'media';
  function switchTab(tab) {
    activeTab = tab;
    document.querySelectorAll('.nav-item').forEach((b) => b.classList.toggle('active', b.dataset.tab === tab));
    document.querySelectorAll('.view-panel').forEach((p) => p.classList.toggle('active', p.id === `panel-${tab}`));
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

  function applyRadius(val) {
    const allowed = ['8px', '12px', '16px'];
    const radius = allowed.includes(val) ? val : '12px';
    localStorage.setItem('telemedia-radius', radius);
    document.documentElement.style.setProperty('--hinge-radius', radius);
    document.querySelectorAll('#radius-switch button').forEach((b) => {
      b.classList.toggle('active', b.dataset.radiusOpt === radius);
    });
  }

  async function openFolderReliable(path) {
    if (!path) {
      toast('目录路径为空');
      return;
    }
    try {
      await invoke('open_folder', { path, createIfMissing: true });
    } catch (e) {
      toast(`无法打开目录：${e}`);
    }
  }

  async function wireEvents() {
    // Integrated Hinge titlebar window controls & collapsible sidebar
    const shell = $('hinge-shell');
    if (localStorage.getItem('telemedia-nav-collapsed') === '1') {
      shell.classList.add('collapsed');
    }
    $('btn-toggle-nav').addEventListener('click', () => {
      const collapsed = shell.classList.toggle('collapsed');
      localStorage.setItem('telemedia-nav-collapsed', collapsed ? '1' : '0');
    });
    const appWin = tauriWindow?.getCurrentWindow?.();
    $('btn-win-min').addEventListener('click', () => appWin?.minimize());
    $('btn-win-max').addEventListener('click', () => appWin?.toggleMaximize());
    const dragStrip = document.querySelector('.drag-strip');
    if (dragStrip) {
      dragStrip.addEventListener('dblclick', () => appWin?.toggleMaximize());
    }
    $('btn-win-close').addEventListener('click', () => {
      if (mediaBusy || uploadBusy) {
        if (!confirm('当前仍有任务正在运行，确定要强制关闭吗？')) return;
      }
      appWin?.close();
    });

    // Corner radius preference (synced with Hinge 12px)
    applyRadius(localStorage.getItem('telemedia-radius') || '12px');
    document.querySelectorAll('#radius-switch button').forEach((b) => {
      b.addEventListener('click', () => applyRadius(b.dataset.radiusOpt));
    });

    // Theme & Hinge M3 Palette
    const savedTheme = localStorage.getItem('telemedia-theme') || 'system';
    applyTheme(savedTheme);
    document.querySelectorAll('#theme-switch button').forEach((b) => {
      b.addEventListener('click', () => applyTheme(b.dataset.themeOpt));
    });
    document.querySelectorAll('#palette-switch .swatch-btn').forEach((b) => {
      b.addEventListener('click', () => applyPalette(b.dataset.palette));
    });
    $('custom-palette-color').addEventListener('input', (e) => {
      applyPalette('custom', e.target.value);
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
      if (dir) {
        $('media-output').value = dir;
        invoke('save_output_dir', { dir }).catch((e) => toast(`保存输出目录失败：${e}`));
      }
    });
    $('media-output').addEventListener('change', () => {
      const dir = $('media-output').value.trim();
      if (dir) invoke('save_output_dir', { dir }).catch((e) => toast(`保存输出目录失败：${e}`));
    });
    $('btn-media-open-output-top').addEventListener('click', () => openFolderReliable($('media-output').value.trim()));
    $('btn-nav-open-output').addEventListener('click', () => openFolderReliable($('media-output').value.trim()));
    $('media-target').addEventListener('change', () => localStorage.setItem('telemedia-target-gb', $('media-target').value));
    $('media-method').addEventListener('change', () => localStorage.setItem('telemedia-method', $('media-method').value));
    $('media-auto-queue').addEventListener('change', () => localStorage.setItem('telemedia-auto-queue', $('media-auto-queue').checked ? '1' : '0'));
    $('media-replace').addEventListener('change', () => localStorage.setItem('telemedia-replace', $('media-replace').checked ? '1' : '0'));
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
        openFolderReliable(p.slice(0, Math.max(p.lastIndexOf('\\'), p.lastIndexOf('/'))));
      } else {
        openFolderReliable($('media-output').value.trim());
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
    $('btn-open-data-dir').addEventListener('click', () => openFolderReliable(dataDir));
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

    // Restore saved media preferences
    const savedTarget = localStorage.getItem('telemedia-target-gb');
    if (savedTarget) $('media-target').value = savedTarget;
    const savedMethod = localStorage.getItem('telemedia-method');
    if (savedMethod && [...$('media-method').options].some((o) => o.value === savedMethod)) {
      $('media-method').value = savedMethod;
    }
    const savedAutoQueue = localStorage.getItem('telemedia-auto-queue');
    if (savedAutoQueue !== null) $('media-auto-queue').checked = savedAutoQueue === '1';
    const savedReplace = localStorage.getItem('telemedia-replace');
    if (savedReplace !== null) $('media-replace').checked = savedReplace === '1';

    // Load initial data from Rust
    try {
      const init = await invoke('get_init_data');
      dataDir = init.data_dir;
      $('settings-data-dir').textContent = dataDir;
      $('media-output').value = init.output_dir;
      $('local-target').value = init.local_target || '';
      queueJobs = (init.queue || []).map((r) => {
        const sz = r.size || 0;
        return {
          path: r.path,
          name: baseName(r.path),
          caption: r.caption,
          size: sz,
          state: sz > TELEGRAM_LIMIT ? '超过 2 GB · 请压缩或分割' : '待重新确认',
        };
      });
      renderQueue();
      renderMedia();
    } catch (e) {
      $('media-status').textContent = `初始化失败：${e}`;
    }
  }

  document.addEventListener('DOMContentLoaded', wireEvents);
})();

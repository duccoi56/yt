'use strict';

(function () {
  // ---------- Text ----------
  const STATUS_LABEL = {
    queued: 'Đang chờ',
    resolving: 'Đang lấy thông tin',
    downloading: 'Đang tải âm thanh',
    converting: 'Đang chuyển đổi',
    tagging: 'Đang gắn ảnh bìa',
    completed: 'Hoàn tất',
    failed: 'Lỗi',
    cancelled: 'Đã huỷ',
  };

  function errorText(code, extra) {
    switch (code) {
      case 'InvalidUrl': return 'Link YouTube không hợp lệ.';
      case 'InvalidOptions': return 'Tuỳ chọn không hợp lệ.';
      case 'VideoUnavailable': return 'Video không khả dụng (riêng tư, đã xoá, hoặc YouTube đang chặn máy chủ).';
      case 'BlockedByYoutube': return 'YouTube đang chặn máy chủ này (kiểm tra chống bot). Cần thêm cookie YouTube hoặc chạy trên máy tính ở nhà.';
      case 'VideoTooLong': return `Video dài hơn giới hạn ${config.maxDurationMinutes} phút.`;
      case 'LiveStreamNotSupported': return 'Không hỗ trợ video đang phát trực tiếp.';
      case 'NoAudioStream': return 'Video không có âm thanh.';
      case 'DownloadFailed': return 'Không tải được từ YouTube. Thử lại sau.';
      case 'FfmpegNotFound': return 'Máy chủ chưa cài ffmpeg.';
      case 'ConversionFailed': return 'Chuyển đổi thất bại.';
      case 'TooManyUrls': return `Tối đa ${extra?.max ?? config.maxUrlsPerJob} link mỗi lần.`;
      case 'QueueFull': return 'Máy chủ đang bận. Vui lòng thử lại sau ít phút.';
      case 'JobNotFound':
      case 'Expired': return 'Phiên chuyển đổi đã hết hạn. Vui lòng chuyển đổi lại.';
      case 'Network': return 'Không kết nối được máy chủ.';
      default: return 'Đã xảy ra lỗi. Vui lòng thử lại.';
    }
  }

  const FORMAT_HINT = {
    mp3: 'MP3 luôn được mã hoá lại theo bitrate bạn chọn. 192 kbps là đủ cho hầu hết mọi người.',
    ogg: 'YouTube thường có sẵn âm thanh Opus: file OGG giữ nguyên chất lượng gốc, bitrate chỉ dùng khi phải mã hoá lại.',
    m4a: 'Nếu YouTube có sẵn AAC, file M4A giữ nguyên chất lượng gốc; bitrate chỉ dùng khi phải mã hoá lại.',
  };

  // ---------- State ----------
  let config = { formats: ['mp3', 'ogg', 'm4a'], bitrates: [64, 96, 128, 160, 192, 256, 320], defaultBitrate: 192, maxUrlsPerJob: 20, maxDurationMinutes: 60 };
  let entries = [];   // { key, url, status: 'loading' | 'ready' | 'error', info, error }
  let job = null;     // latest job snapshot from the server
  let events = null;  // EventSource
  let nextKey = 1;
  const jobRows = new Map();

  // ---------- DOM helpers ----------
  const $ = (id) => document.getElementById(id);

  function el(tag, props, ...children) {
    const node = document.createElement(tag);
    for (const [k, v] of Object.entries(props || {})) {
      if (v === undefined || v === null || v === false) continue;
      if (k === 'class') node.className = v;
      else if (k === 'text') node.textContent = v;
      else if (k.startsWith('on')) node.addEventListener(k.slice(2), v);
      else node.setAttribute(k, v === true ? '' : v);
    }
    for (const c of children.flat()) if (c != null) node.append(c);
    return node;
  }

  function thumbnail(url) {
    const img = el('img', { class: 'thumb', alt: '', loading: 'lazy', referrerpolicy: 'no-referrer' });
    if (url) img.src = url; else img.removeAttribute('src');
    return img;
  }

  function formatDuration(seconds) {
    if (seconds == null) return '';
    const s = Math.round(seconds), h = Math.floor(s / 3600), m = Math.floor((s % 3600) / 60), r = s % 60;
    const pad = (n) => String(n).padStart(2, '0');
    return h > 0 ? `${h}:${pad(m)}:${pad(r)}` : `${m}:${pad(r)}`;
  }

  function formatSize(bytes) {
    if (bytes == null) return '';
    return bytes >= 1048576 ? `${(bytes / 1048576).toFixed(1)} MB` : `${Math.max(1, Math.round(bytes / 1024))} KB`;
  }

  function toast(message, isError) {
    const node = el('div', { class: 'toast' + (isError ? ' error' : ''), text: message });
    $('toasts').append(node);
    setTimeout(() => node.remove(), 4500);
  }

  async function api(path, options) {
    let response;
    try {
      response = await fetch(path, options);
    } catch {
      return { ok: false, status: 0, body: { code: 'Network' } };
    }
    const body = await response.json().catch(() => ({}));
    return { ok: response.ok, status: response.status, body };
  }

  // ---------- Theme ----------
  function initTheme() {
    $('theme-toggle').addEventListener('click', () => {
      const root = document.documentElement;
      const current = root.dataset.theme || (matchMedia('(prefers-color-scheme: dark)').matches ? 'dark' : 'light');
      const next = current === 'dark' ? 'light' : 'dark';
      root.dataset.theme = next;
      localStorage.setItem('ytmp3.theme', next);
    });
  }

  // ---------- Options ----------
  function selectedFormat() {
    return document.querySelector('input[name="format"]:checked').value;
  }

  function initOptions() {
    const select = $('bitrate');
    select.replaceChildren(...config.bitrates.map((b) => el('option', { value: b, text: `${b} kbps` })));

    const saved = JSON.parse(localStorage.getItem('ytmp3.options') || '{}');
    const format = config.formats.includes(saved.format) ? saved.format : 'mp3';
    document.querySelector(`input[name="format"][value="${format}"]`).checked = true;
    select.value = String(config.bitrates.includes(saved.bitrate) ? saved.bitrate : config.defaultBitrate);
    $('embed-cover').checked = saved.embedCover !== false;

    const save = () => {
      localStorage.setItem('ytmp3.options', JSON.stringify({
        format: selectedFormat(), bitrate: Number(select.value), embedCover: $('embed-cover').checked,
      }));
      $('format-hint').textContent = FORMAT_HINT[selectedFormat()];
    };
    document.querySelectorAll('input[name="format"]').forEach((r) => r.addEventListener('change', save));
    select.addEventListener('change', save);
    $('embed-cover').addEventListener('change', save);
    $('format-hint').textContent = FORMAT_HINT[format];
  }

  // ---------- Step 1: entries ----------
  function addUrls(text) {
    const urls = text.split(/[\s,]+/).map((s) => s.trim()).filter(Boolean);
    let skipped = 0;
    for (const url of urls) {
      if (entries.some((e) => e.url === url)) { skipped++; continue; }
      if (entries.length >= config.maxUrlsPerJob) {
        toast(errorText('TooManyUrls'), true);
        break;
      }
      const entry = { key: nextKey++, url, status: 'loading', info: null, error: null };
      entries.push(entry);
      loadInfo(entry);
    }
    if (skipped) toast(`Bỏ qua ${skipped} link trùng.`);
    renderEntries();
  }

  async function loadInfo(entry) {
    const { ok, body } = await api(`api/info?url=${encodeURIComponent(entry.url)}`);
    if (!entries.includes(entry)) return; // removed meanwhile

    if (!ok) {
      entry.status = 'error';
      entry.error = errorText(body.code, body);
    } else if (entries.some((e) => e !== entry && e.info && e.info.id === body.id)) {
      entries = entries.filter((e) => e !== entry);
      toast('Video này đã có trong danh sách.');
    } else {
      entry.info = body;
      if (body.isLive) {
        entry.status = 'error';
        entry.error = errorText('LiveStreamNotSupported');
      } else if (config.maxDurationMinutes > 0 && body.durationSeconds > config.maxDurationMinutes * 60) {
        entry.status = 'error';
        entry.error = errorText('VideoTooLong');
      } else {
        entry.status = 'ready';
      }
    }
    renderEntries();
  }

  function renderEntries() {
    const list = $('entry-list');
    list.replaceChildren(...entries.map((entry) => {
      const title = entry.info
        ? el('div', { class: 'item-title', title: entry.info.title, text: entry.info.title })
        : el('div', { class: 'item-title' }, entry.status === 'loading' ? el('span', { class: 'skeleton' }) : entry.url);

      const meta = entry.error
        ? el('div', { class: 'item-error', text: entry.error })
        : el('div', { class: 'item-meta', text: entry.info ? `${entry.info.author} · ${formatDuration(entry.info.durationSeconds)}` : entry.url });

      return el('li', { class: 'item' },
        thumbnail(entry.info?.thumbnailUrl),
        el('div', { class: 'item-body' }, title, meta),
        el('div', { class: 'item-actions' },
          el('button', {
            type: 'button', class: 'remove', 'aria-label': 'Xoá khỏi danh sách', title: 'Xoá',
            onclick: () => { entries = entries.filter((e) => e !== entry); renderEntries(); },
          }, '×')));
    }));

    const usable = entries.filter((e) => e.status !== 'error').length;
    const loading = entries.some((e) => e.status === 'loading');
    $('entry-list-wrap').hidden = entries.length === 0;
    $('entry-count').textContent = `${entries.length} / ${config.maxUrlsPerJob} link`;
    const button = $('convert-button');
    button.disabled = usable === 0 || loading;
    button.textContent = usable > 1 ? `Chuyển đổi ${usable} video` : 'Chuyển đổi';
  }

  async function submit() {
    const usable = entries.filter((e) => e.status !== 'error');
    if (usable.length === 0) return;

    const button = $('convert-button');
    button.disabled = true;
    const { ok, body } = await api('api/jobs', {
      method: 'POST',
      headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify({
        urls: usable.map((e) => e.url),
        format: selectedFormat(),
        bitrate: Number($('bitrate').value),
        embedCover: $('embed-cover').checked,
      }),
    });

    if (!ok) {
      if (Array.isArray(body.invalidUrls)) {
        for (const e of entries) {
          if (body.invalidUrls.includes(e.url)) { e.status = 'error'; e.error = errorText('InvalidUrl'); }
        }
      }
      toast(errorText(body.code, body), true);
      renderEntries();
      return;
    }

    sessionStorage.setItem('ytmp3.job', body.id);
    showJob(body);
  }

  // ---------- Step 2: job progress ----------
  function showJob(snapshot) {
    job = snapshot;
    jobRows.clear();
    $('job-list').replaceChildren();
    $('compose').hidden = true;
    $('progress').hidden = false;
    renderJob();
    if (!snapshot.finishedAt) subscribe(snapshot.id);
  }

  function subscribe(id) {
    if (events) events.close();
    events = new EventSource(`api/jobs/${id}/events`);
    events.addEventListener('job', (e) => { job = JSON.parse(e.data); renderJob(); });
    events.addEventListener('done', () => { events.close(); events = null; });
    events.onerror = () => {
      // The browser retries automatically; if it gave up (e.g. job expired), fall back to one poll.
      if (events && events.readyState === EventSource.CLOSED) { events = null; refreshJob(id); }
    };
  }

  async function refreshJob(id) {
    const { ok, body } = await api(`api/jobs/${id}`);
    if (!ok) {
      toast(errorText(body.code), true);
      reset();
      return;
    }
    job = body;
    renderJob();
    if (!body.finishedAt) setTimeout(() => refreshJob(id), 2000);
  }

  function jobRow(item) {
    let row = jobRows.get(item.index);
    if (!row) {
      row = {
        li: el('li', { class: 'item' }),
        img: thumbnail(null),
        title: el('div', { class: 'item-title' }),
        meta: el('div', { class: 'item-meta' }),
        status: el('div', { class: 'status' }),
        bar: el('div', { class: 'bar', role: 'progressbar', 'aria-valuemin': 0, 'aria-valuemax': 100 }, el('span')),
        actions: el('div', { class: 'item-actions' }),
      };
      row.li.append(row.img, el('div', { class: 'item-body' }, row.title, row.meta, row.bar, row.status), row.actions);
      jobRows.set(item.index, row);
      $('job-list').append(row.li);
    }
    return row;
  }

  function renderJob() {
    if (!job) return;

    for (const item of job.items) {
      const row = jobRow(item);
      if (item.thumbnailUrl && row.img.getAttribute('src') !== item.thumbnailUrl) row.img.src = item.thumbnailUrl;
      row.title.textContent = item.title || item.url;
      row.title.title = item.title || item.url;

      const meta = [item.author, formatDuration(item.durationSeconds), formatSize(item.sizeBytes)].filter(Boolean).join(' · ');
      row.meta.textContent = meta;
      if (item.cacheHit) row.meta.append(el('span', { class: 'chip info', text: 'Có sẵn' }));
      if (item.streamCopied) row.meta.append(el('span', { class: 'chip ok', text: 'Chất lượng gốc' }));

      const percent = Math.round(item.progress * 100);
      row.bar.firstChild.style.width = `${item.status === 'failed' ? 100 : percent}%`;
      row.bar.setAttribute('aria-valuenow', percent);
      row.bar.className = 'bar' + (item.status === 'completed' ? ' success' : item.status === 'failed' ? ' failed' : '');
      row.bar.hidden = item.status === 'cancelled';

      const running = !['queued', 'completed', 'failed', 'cancelled'].includes(item.status);
      row.status.className = `status ${item.status}`;
      row.status.textContent = item.status === 'failed'
        ? errorText(item.error?.code)
        : `${STATUS_LABEL[item.status] || item.status}${running ? ` · ${percent}%` : ''}`;
      if (item.error) row.status.title = item.error.message;

      if (item.downloadUrl && !row.actions.firstChild) {
        row.actions.append(el('a', { class: 'button secondary', href: item.downloadUrl, download: item.fileName || true, text: 'Tải' }));
      }
    }

    const finished = !!job.finishedAt;
    const overall = Math.round(job.progress * 100);
    $('overall-bar').firstChild.style.width = `${overall}%`;
    $('overall-bar').setAttribute('aria-valuenow', overall);

    const done = job.completed + job.failed + job.cancelled;
    if (!finished) {
      $('summary-title').textContent = job.status === 'queued' ? 'Đang chờ đến lượt…' : `Đang xử lý ${done}/${job.total}…`;
    } else if (job.status === 'cancelled') {
      $('summary-title').textContent = 'Đã huỷ';
    } else if (job.completed === 0) {
      $('summary-title').textContent = 'Không chuyển đổi được video nào';
    } else {
      $('summary-title').textContent = job.completed === job.total ? 'Hoàn tất!' : `Hoàn tất ${job.completed}/${job.total}`;
    }

    const copiedCandidates = job.items.filter((i) => i.status === 'completed');
    const allCopied = copiedCandidates.length > 0 && copiedCandidates.every((i) => i.streamCopied);
    const parts = [`${job.format.toUpperCase()} · ${allCopied ? 'chất lượng gốc' : `${job.bitrate} kbps`}`];
    if (job.failed) parts.push(`${job.failed} lỗi`);
    if (job.cancelled) parts.push(`${job.cancelled} đã huỷ`);
    $('summary-detail').textContent = parts.join(' · ');

    $('cancel-button').hidden = finished;
    $('done-actions').hidden = !finished;

    const all = $('download-all');
    all.hidden = !job.downloadUrl;
    if (job.downloadUrl) {
      all.href = job.downloadUrl;
      all.textContent = job.downloadIsZip ? `Tải tất cả (.zip, ${job.completed} file)` : 'Tải file';
    }
  }

  async function cancel() {
    if (!job) return;
    $('cancel-button').disabled = true;
    const { ok, body } = await api(`api/jobs/${job.id}/cancel`, { method: 'POST' });
    $('cancel-button').disabled = false;
    if (ok) { job = body; renderJob(); } else toast(errorText(body.code), true);
  }

  function reset() {
    if (events) { events.close(); events = null; }
    job = null;
    sessionStorage.removeItem('ytmp3.job');
    entries = [];
    renderEntries();
    $('progress').hidden = true;
    $('compose').hidden = false;
    $('url-input').focus();
  }

  // ---------- Init ----------
  async function init() {
    initTheme();

    const cfg = await api('api/config');
    if (cfg.ok) config = cfg.body;
    initOptions();
    renderEntries();

    const input = $('url-input');
    $('add-form').addEventListener('submit', (e) => {
      e.preventDefault();
      if (input.value.trim()) addUrls(input.value);
      input.value = '';
      input.focus();
    });
    input.addEventListener('keydown', (e) => {
      if (e.key === 'Enter' && !e.shiftKey && !e.isComposing) {
        e.preventDefault();
        $('add-form').requestSubmit();
      }
    });
    $('clear-entries').addEventListener('click', () => { entries = []; renderEntries(); });
    $('convert-button').addEventListener('click', submit);
    $('cancel-button').addEventListener('click', cancel);
    $('new-button').addEventListener('click', reset);

    // Resume a job after a page reload.
    const saved = sessionStorage.getItem('ytmp3.job');
    if (saved) {
      const { ok, body } = await api(`api/jobs/${saved}`);
      if (ok) showJob(body); else sessionStorage.removeItem('ytmp3.job');
    }
  }

  init();
})();

let queue = [];
let current = null;
let lastClassifiedId = null;
let currentBlobUrl = null;

function getToken() {
  const params = new URLSearchParams(window.location.search);
  const urlToken = params.get('token');
  if (urlToken) {
    localStorage.setItem('kouki.token', urlToken);
    return urlToken;
  }
  return localStorage.getItem('kouki.token') || '';
}

function setToken(token) {
  localStorage.setItem('kouki.token', token.trim());
}

async function apiFetch(path, options = {}) {
  const token = getToken();
  const headers = Object.assign({}, options.headers);
  if (token) {
    headers['Authorization'] = 'Bearer ' + token;
  }
  const separator = path.includes('?') ? '&' : '?';
  const urlWithToken = token ? `${path}${separator}token=${encodeURIComponent(token)}` : path;

  const res = await fetch(urlWithToken, Object.assign({}, options, { headers }));
  if (res.status === 401) {
    showAuthPrompt();
  }
  return res;
}

function showAuthPrompt() {
  const statsEl = document.getElementById('stats');
  if (statsEl) {
    statsEl.innerHTML = `
      <span style="color:#f85149">Требуется токен:</span>
      <input type="password" id="input-token" placeholder="Bearer токен" style="padding:4px 8px; border-radius:4px; border:1px solid #30363d; background:#0d1117; color:#fff;" />
      <button type="button" id="btn-save-token" style="padding:4px 10px; background:#2ea043; color:#fff; border:none; border-radius:4px; cursor:pointer;">Войти</button>
    `;
    const btn = document.getElementById('btn-save-token');
    const inp = document.getElementById('input-token');
    if (btn && inp) {
      btn.onclick = () => {
        if (inp.value.trim()) {
          setToken(inp.value.trim());
          loadStats();
          fetchQueue();
        }
      };
      inp.onkeydown = (e) => {
        if (e.key === 'Enter' && inp.value.trim()) {
          setToken(inp.value.trim());
          loadStats();
          fetchQueue();
        }
      };
    }
  }
}

async function loadStats() {
  try {
    const res = await apiFetch('/api/v1/telemetry/stats');
    if (res.ok) {
      const s = await res.json();
      const statsEl = document.getElementById('stats');
      if (statsEl) {
        statsEl.innerHTML =
          `Очередь: <span>${s.reviewQueueCount}</span> | Не-речь (auto): <span>${s.autoNoiseCount}</span> | Размечено: <span>${s.labeledCount}</span> | Всего: <span>${s.totalSamples}</span>`;
      }
    }
  } catch (e) {
    console.error('Ошибка загрузки статистики', e);
  }
}

async function fetchQueue() {
  try {
    const res = await apiFetch('/api/v1/telemetry/review-queue?limit=50');
    if (res.ok) {
      queue = await res.json();
      nextSample();
    }
  } catch (e) {
    console.error('Ошибка загрузки очереди', e);
  }
}

async function nextSample() {
  const contentEl = document.getElementById('content');
  if (queue.length === 0) {
    if (contentEl) {
      contentEl.innerHTML = '<div class="empty-state"><h3>Очередь аудита пуста!</h3><p>Все сэмплы проверены или ещё не поступили со станции.</p></div>';
    }
    current = null;
    return;
  }
  current = queue.shift();
  const setText = (id, val) => {
    const el = document.getElementById(id);
    if (el) el.textContent = val;
  };
  setText('m-id', current.sampleId);
  setText('m-station', current.stationId);
  setText('m-trigger', current.triggerType);
  setText('m-scores', `${current.l1Score.toFixed(2)} / ${current.l2Score.toFixed(2)}`);
  setText('m-thresholds', `${current.l1Threshold.toFixed(2)} / ${current.l2Threshold.toFixed(2)}`);
  setText('m-time', new Date(current.capturedAtUnixMs).toLocaleTimeString());

  const audio = document.getElementById('audio');
  if (audio) {
    try {
      const audioRes = await apiFetch(`/api/v1/telemetry/audio/${current.sampleId}`);
      if (audioRes.ok) {
        const blob = await audioRes.blob();
        if (currentBlobUrl) URL.revokeObjectURL(currentBlobUrl);
        currentBlobUrl = URL.createObjectURL(blob);
        audio.src = currentBlobUrl;
        audio.play().catch(() => {});
      }
    } catch (e) {
      console.error('Ошибка загрузки аудио', e);
    }
  }
}

async function classify(label) {
  if (!current) return;
  const sampleId = current.sampleId;
  lastClassifiedId = sampleId;
  try {
    await apiFetch(`/api/v1/telemetry/classify/${sampleId}`, {
      method: 'POST',
      headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify({ label })
    });
    loadStats();
    nextSample();
  } catch (e) {
    console.error('Ошибка отправки классификации', e);
  }
}

async function undo() {
  if (!lastClassifiedId) return;
  try {
    await apiFetch(`/api/v1/telemetry/undo/${lastClassifiedId}`, { method: 'POST' });
    lastClassifiedId = null;
    loadStats();
    fetchQueue();
  } catch (e) {
    console.error('Ошибка отмены', e);
  }
}

document.addEventListener('DOMContentLoaded', () => {
  document.addEventListener('click', (e) => {
    const btn = e.target.closest('button[data-action]');
    if (!btn) return;
    const action = btn.dataset.action;
    if (action === 'classify') {
      const label = btn.dataset.label;
      if (label) classify(label);
    } else if (action === 'undo') {
      undo();
    }
  });

  window.addEventListener('keydown', (e) => {
    if (e.target.tagName === 'INPUT' || e.target.tagName === 'TEXTAREA') return;
    if (e.code === 'Space') {
      e.preventDefault();
      const audio = document.getElementById('audio');
      if (audio) {
        if (audio.paused) audio.play(); else audio.pause();
      }
    } else if (e.key === '1') {
      classify('TP');
    } else if (e.key === '2') {
      classify('CONFUSER');
    } else if (e.key === '3') {
      classify('SPEECH_NEG');
    } else if (e.key === '4') {
      classify('NOISE');
    } else if (e.key === 'Delete' || e.key === 'Backspace') {
      classify('DISCARD');
    } else if (e.key === 'z' || e.key === 'Z' || e.key === 'я' || e.key === 'Я') {
      undo();
    }
  });

  loadStats();
  fetchQueue();
});

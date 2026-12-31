/* =========================================================================
   Xenoblade Chronicles 2: PC Edition Launcher
   - Communicates with .NET 10 WinHost via chrome.webview.postMessage
   - Sample-exact Web Audio BGM loop engine (from romfs/stream/bgm/*.nop)
   - Silent, calm UI interactions (no intrusive generic click/selection beeps)
   - Full Keyboard + Gamepad (Xbox / DualSense / Switch Pro) navigation
   ========================================================================= */

const state = {
  screen: 'home',
  subtab: 'video',
  logTab: 'gameLog',
  config: null,
  install: null,
  hardware: null,
  recommendation: null,
  presets: [],
  launchPlan: null,
  bgmTracks: [],
  saves: null,
  mods: null,
  ini: {},
  steam: [],
  setup: { running: false, preflight: null },
  setupProgress: null,
  dlss: { running: false },
  dlssProgress: null,
  unburger: { running: false },
  unburgerProgress: null,
  shaderBuild: { running: false },
  shaderProgress: null,
  updater: { currentVersion: '0.2.0', checking: false, applying: false, result: null },
  updateProgress: null,
  playing: { running: false },
  logs: {},
  focusedEl: null,
  windowFocused: document.hasFocus(),
  gamepadMode: false,
  playingTimerInterval: null,
  playingStartMs: 0,
  onboarding: {
    open: false,
    pane: 'install',
    forceNupView: false,
    simulateMissing: false,
    simulateFresh: false,
    autoOpenedOnce: false,
    padTestLock: false
  }
};

const $ = (id) => document.getElementById(id);
const esc = (s) => String(s ?? '').replace(/[&<>"']/g, c => ({
  '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;', "'": '&#39;'
}[c]));

const LINUX = /Linux/i.test(navigator.platform); // only for the names of files shown on the screen

function fmtBytes(b) {
  if (!b || b <= 0) return '0 B';
  if (b >= 1024 ** 3) return (b / 1024 ** 3).toFixed(2) + ' GiB';
  if (b >= 1024 ** 2) return (b / 1024 ** 2).toFixed(1) + ' MiB';
  if (b >= 1024) return (b / 1024).toFixed(0) + ' KiB';
  return b + ' B';
}

function fmtGold(g) {
  return Number(g || 0).toLocaleString(I18N.locale) + ' G';
}

function post(obj) {
  if (window.chrome && window.chrome.webview) {
    window.chrome.webview.postMessage(JSON.stringify(obj));
  }
}

function cmd(c, extra = {}) {
  post({ t: 'cmd', c, ...extra });
}

const icon = (id) => `<svg class="i" aria-hidden="true"><use href="#${id}"/></svg>`;

// ==================== Web Audio Engine (BGM + Subtle Native XC2 UI SFX) ====================
const AudioEngine = (() => {
  let ctx = null;
  let music = null;
  let sfxWarmed = false;
  const sfxCache = new Map();
  const sfxInFlight = new Map();
  const sfxMissing = new Set();
  const lastSfxTs = new Map();

  function ensureCtx() {
    if (!ctx) {
      ctx = new (window.AudioContext || window.webkitAudioContext)({ sampleRate: 48000 });
      music = Music(ctx);
    }
    if (ctx.state === 'suspended') ctx.resume().catch(() => {});
    return ctx;
  }

  function levelGain(level) {
    switch (level) {
      case 'off': return 0;
      case 'low': return 0.22;
      case 'med': return 0.46;
      case 'high': return 0.78;
      default: return 0.22;
    }
  }

  function loadSfx(id) {
    if (sfxCache.has(id)) return Promise.resolve(sfxCache.get(id));
    if (sfxMissing.has(id)) return Promise.resolve(null);
    if (sfxInFlight.has(id)) return sfxInFlight.get(id);

    const p = (async () => {
      try {
        const res = await fetch(`/media/sfx/${id}.wav`);
        if (!res.ok) { sfxMissing.add(id); return null; }
        const arr = await res.arrayBuffer();
        const ac = ensureCtx();
        const buf = await ac.decodeAudioData(arr);
        sfxCache.set(id, buf);
        return buf;
      } catch {
        return null;
      } finally {
        sfxInFlight.delete(id);
      }
    })();
    sfxInFlight.set(id, p);
    return p;
  }

  function playSfx(id, gainScale = 1.0) {
    if (!id || !state.config || state.config.soundLevel === 'off' || state.playing.running) return;
    if (!state.install?.hasRomfs) return;
    const nowMs = performance.now();
    const minGap = id === 'cursor' ? 45 : 70;
    if (nowMs - (lastSfxTs.get(id) || 0) < minGap) return;
    lastSfxTs.set(id, nowMs);

    const vol = levelGain(state.config.soundLevel) * 0.40 * gainScale;
    if (vol <= 0.001) return;

    const ac = ensureCtx();
    const cached = sfxCache.get(id);
    if (cached) {
      playBuffer(ac, cached, vol);
      return;
    }
    loadSfx(id).then(buf => {
      if (buf && state.config?.soundLevel !== 'off' && !state.playing.running) {
        playBuffer(ac, buf, vol);
      }
    });
  }

  function playBuffer(ac, buf, vol) {
    try {
      const src = ac.createBufferSource();
      const g = ac.createGain();
      g.gain.value = vol;
      src.buffer = buf;
      src.connect(g);
      g.connect(ac.destination);
      src.start(0);
    } catch {}
  }

  function warmupSfx() {
    if (sfxWarmed || !state.install?.hasRomfs) return;
    sfxWarmed = true;
    for (const id of ['cursor', 'decide', 'open', 'cancel', 'play', 'error']) {
      loadSfx(id);
    }
  }

  function resetMediaCache() {
    sfxMissing.clear();
    sfxWarmed = false;
  }

  // Each title plays its own piece on its own screens; the shelf is silent
  function wanted() {
    const de = document.body.dataset.game === 'de', three = de ? state.musicOne : state.musicThree, s = state.config ? { on: state.config.musicEnabled, level: state.config.soundLevel } : three;
    if (!s?.on || s.level === 'off' || state.playing.running || document.body.classList.contains('in-game')) return null;
    const volume = levelGain(s.level) * 0.52;
    if (document.body.classList.contains('tr-open')) {
      const t = (de || document.body.dataset.game === 'xc3') && (three?.tracks.find(x => x.id === three.track) || three?.tracks[0]);
      return t ? { url: `/media/bgm${de ? 1 : 3}/${t.id}.ogg`, volume: volume * t.gain, start: t.loopStartSec || undefined, end: t.loopEndSec, tail: t.tail } : null;
    }
    if (!state.config) return null;
    const id = state.config.musicTrack || 'm01', t = state.bgmTracks.find(x => x.id === id);
    return { url: `/media/bgm/${id}.ogg`, volume, start: t?.loopStartSec, end: t?.loopEndSec };
  }
  function stopBgm(fade) { music?.stop(fade); }
  function syncBgm() {
    const w = wanted();
    if (!w) { stopBgm(); return; }
    ensureCtx();
    music.play(w);
  }

  return { syncBgm, stopBgm, playSfx, warmupSfx, resetMediaCache, get playing() { return music?.playing || ''; } };
})();

let lastMediaRomfs = false;
function refreshRuntimeMedia() {
  const v = Date.now();
  AudioEngine.resetMediaCache();

  document.querySelectorAll('img').forEach(img => {
    const raw = img.getAttribute('src') || '';
    if (!raw.startsWith('/media/art/') && !raw.startsWith('/media/icon/')) return;
    const base = raw.split('?')[0];
    img.style.display = '';
    img.parentElement?.classList.remove('logo-missing');
    img.setAttribute('src', `${base}?v=${v}`);
  });

  AudioEngine.warmupSfx();
  AudioEngine.syncBgm();
}

window.addEventListener('pointerdown', () => AudioEngine.warmupSfx(), { once: true, passive: true });
window.addEventListener('keydown', () => AudioEngine.warmupSfx(), { once: true, passive: true });

// ==================== Toast ====================
let toastTimer = null;
function showToast(text, isError = false, sfx = null) {
  const el = $('toast');
  el.textContent = text;
  el.classList.toggle('err', !!isError);
  el.classList.add('on');
  if (isError) AudioEngine.playSfx('error', 0.85);
  else if (sfx) AudioEngine.playSfx(sfx, 0.75);
  clearTimeout(toastTimer);
  toastTimer = setTimeout(() => el.classList.remove('on'), 3800);
}

// ==================== Helpers for Clean Player-Facing Copy ====================
function cleanSaveLabel(raw, info) {
  if (!raw) return info?.landmarkName || 'Save';
  if (/Save de Produ[çc][ãa]o/i.test(raw)) return 'Save Principal';
  if (/Save 100%.*Cofre/i.test(raw)) return 'Save 100% · Teatro Olethro';
  if (/Progresso Inicial/i.test(raw)) return 'Progresso Inicial';
  const m = raw.match(/Salvo anterior\s*\(([^)]+)\)/i);
  if (m) {
    const dt = m[1].match(/(\d{4})(\d{2})(\d{2})/);
    return dt ? `Backup anterior (${dt[3]}/${dt[2]}/${dt[1]})` : 'Backup anterior';
  }
  return raw;
}

function detectEmulatorName(dirPath) {
  const low = String(dirPath || '').toLowerCase();
  if (low.includes('ryujinx')) return 'Ryujinx';
  if (low.includes('eden')) return 'Eden';
  if (low.includes('sudachi')) return 'Sudachi';
  if (low.includes('citron')) return 'Citron';
  if (low.includes('yuzu')) return 'Yuzu';
  return 'Emulador';
}


// ==================== The list a select opens, the same for every screen ====================
const Menu = (() => {
  const box = $('menu');
  let anchor = null, pick = null, at = -1;
  const items = () => [...box.children];
  function mark(i) {
    const all = items();
    if (!all.length) return;
    at = (i + all.length) % all.length;
    all.forEach((b, k) => b.classList.toggle('at', k === at));
    all[at].scrollIntoView({ block: 'nearest' });
  }
  function close() {
    if (!anchor) return;
    anchor.classList.remove('open');
    anchor.setAttribute('aria-expanded', 'false');
    anchor = pick = null;
    box.hidden = true;
  }
  // list: { text, sub, on, raw }. The box is lined up with the right edge of what opened it.
  function open(el, list, done) {
    if (anchor === el) { close(); return; }
    close();
    if (!list.length) return;
    anchor = el; pick = done;
    el.classList.add('open');
    el.setAttribute('aria-expanded', 'true');
    box.innerHTML = list.map((o, i) =>
      `<button type="button" role="option" tabindex="-1" aria-selected="${!!o.on}" data-i="${i}">${o.on ? icon('i-check') : ''}<span${o.raw ? ' data-raw' : ''}>${esc(o.text)}</span>${o.sub ? `<small>${esc(o.sub)}</small>` : ''}</button>`).join('');
    box.hidden = false;
    const r = (el.querySelector('.select') || el).getBoundingClientRect(), rem = parseFloat(getComputedStyle(document.documentElement).fontSize), gap = rem / 4;
    box.style.maxHeight = '';
    const below = innerHeight - r.bottom - gap - rem, above = r.top - gap - rem, high = box.offsetHeight;
    const up = high > below && above > below;
    box.style.maxHeight = Math.min(up ? above : below, 31 * rem) + 'px';
    box.style.minWidth = Math.max(r.width, 11 * rem) + 'px';
    const left = r.left > innerWidth - 16 * rem && r.left < innerWidth / 2 ? r.left : r.right - box.offsetWidth;
    box.style.left = Math.max(rem, left) + 'px';
    box.style.top = (up ? r.top - gap - box.offsetHeight : r.bottom + gap) + 'px';
    mark(Math.max(0, list.findIndex(o => o.on)));
  }
  function choose(i = at) { const f = pick; close(); f?.(i); }
  box.addEventListener('pointermove', e => { const b = e.target.closest('button'); if (b) mark(+b.dataset.i); });
  box.addEventListener('click', e => { const b = e.target.closest('button'); e.stopPropagation(); if (b) choose(+b.dataset.i); });
  window.addEventListener('pointerdown', e => { if (anchor && !box.contains(e.target) && !anchor.contains(e.target)) close(); }, true);
  window.addEventListener('scroll', e => { if (e.target !== box) close(); }, true);
  window.addEventListener('resize', close);
  window.addEventListener('blur', close);
  window.addEventListener('keydown', e => {
    if (!anchor) return;
    const go = { ArrowDown: () => mark(at + 1), ArrowUp: () => mark(at - 1), Home: () => mark(0), End: () => mark(-1), Enter: () => choose(), ' ': () => choose(), Escape: close, Tab: close, Backspace: close }[e.key];
    if (go) { e.preventDefault(); go(); }
    e.stopImmediatePropagation();
  }, true);
  return { open, close, step: d => mark(at + d), choose, isOpen: () => !!anchor };
})();

// A <select> or a switch keeps the value; what is seen is the value between the two arrows of the game's own menus.
// An arrow takes the next one, the value itself opens the whole list.
const XCSelect = (() => {
  const map = new Map();
  const isSwitch = el => el.type === 'checkbox';
  function syncButton(el) {
    const v = map.get(el);
    if (!v) return;
    v.querySelector('.select span').textContent = isSwitch(el) ? (el.checked ? 'Ligado' : 'Desligado') : el.options[el.selectedIndex]?.textContent ?? '';
    const list = isSwitch(el) ? 2 : el.options.length, at = isSwitch(el) ? +el.checked : el.selectedIndex;
    v.firstElementChild.disabled = at <= 0; v.lastElementChild.disabled = at >= list - 1;
  }
  function put(el, i) {
    if (isSwitch(el)) { if (el.checked === !!i) return; el.checked = !!i; }
    else { if (i < 0 || i >= el.options.length || i === el.selectedIndex) return; el.selectedIndex = i; }
    syncButton(el);
    el.dispatchEvent(new Event('change', { bubbles: true }));
  }
  const step = (el, d) => put(el, (isSwitch(el) ? +el.checked : el.selectedIndex) + d);
  function open(el) {
    const v = map.get(el);
    if (!v) return;
    if (isSwitch(el)) { put(el, +!el.checked); return; }
    Menu.open(v.querySelector('.select'), [...el.options].map(o => ({ text: o.textContent, on: o.selected })), i => put(el, i));
  }
  function enhanceAll() {
    document.querySelectorAll('.opt-ctrl select, .opt-ctrl .switch input').forEach(el => {
      if (map.has(el)) { syncButton(el); return; }
      const v = document.createElement('span'), arrow = d => `<button type="button" class="arw" tabindex="-1" data-step="${d}" aria-label="${d < 0 ? 'Valor anterior' : 'Próximo valor'}">${icon('i-arw')}</button>`;
      v.className = 'val';
      v.innerHTML = arrow(-1) + `<button type="button" class="select" data-f ${isSwitch(el) ? 'role="switch"' : 'aria-haspopup="listbox"'}><span></span></button>` + arrow(1);
      v.addEventListener('click', e => { const b = e.target.closest('button'); if (b?.dataset.step) step(el, +b.dataset.step); else if (b) open(el); });
      v.source = el;
      const from = el.closest('.switch') || el;
      el.removeAttribute('data-f');
      from.insertAdjacentElement('afterend', v);
      map.set(el, v);
      syncButton(el);
    });
  }
  return { enhanceAll, syncAll: () => map.forEach((_, el) => syncButton(el)), syncButton, open, close: Menu.close, stepAt: (node, d) => { const v = node?.closest?.('.val'); if (!v) return false; step(v.source, d); return true; } };
})();
XCSelect.enhanceAll();

// The explanation of a setting is read at the foot of the page, one at a time
function guide(el) {
  const row = el?.closest?.('#settingsBody .opt-row'), out = $('settingsHint');
  const text = row?.querySelector('.hint')?.textContent.trim();
  if (text) { out.dataset.raw = ''; out.textContent = text; }
  else { delete out.dataset.raw; out.textContent = ''; }
}
$('settingsBody').addEventListener('pointerover', e => guide(e.target));
$('settingsBody').addEventListener('focusin', e => guide(e.target));

// ==================== Navigation ====================
function goScreen(name) {
  if (name === 'system') {
    goScreen('settings');
    goSettingsSubtab('system');
    return;
  }
  if (state.playing.running) {
    if (name === 'home') {
      name = 'playing';
    } else if (name === 'saves' || name === 'mods') {
      showToast('Feche o jogo para mexer em saves ou mods.');
      return;
    } else if (name !== 'playing' && name !== 'settings') {
      name = 'playing';
    }
  }
  const changed = state.screen !== name;
  state.screen = name;
  XCSelect.close();
  if (changed && name !== 'playing') AudioEngine.playSfx('open', 0.72);

  document.querySelectorAll('.screen').forEach(s => s.classList.toggle('active', s.dataset.screen === name));
  document.querySelectorAll('#mainNav button').forEach(t => t.classList.toggle('on', t.dataset.nav === (name === 'playing' ? 'home' : name)));
  showPage();
  guide(null);

  if (name === 'saves') cmd('saves.list');
  if (name === 'mods') cmd('mods.list');
  if (name === 'settings') {
    cmd('ini.refresh');
    if (state.subtab === 'launcher') cmd('steam.list');
    if (state.subtab === 'system') cmd('system.logs');
  }
  clearFocus();
}

// The stage behind the menus: in the open on the first screen, veiled in Alrest's blue behind a page
function showPage() {
  const on = state.onboarding.open || !['home', 'playing'].includes(state.screen);
  $('win').dataset.screen = state.onboarding.open ? 'onboarding' : state.screen;
  document.body.dataset.page = on ? 'page' : 'home';
  if (!document.body.classList.contains('tr-open')) Palco.page(on);
}

function goSettingsSubtab(stab) {
  const changed = state.subtab !== stab;
  state.subtab = stab;
  XCSelect.close();
  if (changed) AudioEngine.playSfx('cursor', 0.75);
  document.querySelectorAll('[data-stab]').forEach(b => b.classList.toggle('on', b.dataset.stab === stab));
  document.querySelectorAll('.spane').forEach(p => p.classList.toggle('on', p.dataset.spane === stab));
  $('resetSettingsBtn').classList.toggle('hidden', stab === 'system' || stab === 'launcher');
  $('win').dataset.sub = stab;
  $('settingsBody').scrollTop = 0;
  guide(null);
  if (stab === 'launcher') cmd('steam.list');
  if (stab === 'system') cmd('system.logs');
}

// Expose for automated visual QA shots (XC2_LAUNCHER_SHOT)
window.__xc2 = {
  go: (s, sub, theme) => {
    closeOnboarding(false);
    if (theme) document.documentElement.dataset.theme = theme;
    goScreen(s);
    if (sub && (s === 'settings' || s === 'system')) goSettingsSubtab(sub);
  },
  theme: (t) => { document.documentElement.dataset.theme = t; },
  openSelect: (id) => { const el = $(id); if (el) XCSelect.open(el); },
  openHelp: () => { closeOnboarding(false); $('helpBtn').click(); },
  openOnboarding: (pane = 'install', opts = {}) => {
    state.onboarding.simulateMissing = !!opts.simulateMissing;
    state.onboarding.simulateMissingOpt = !!opts.simulateMissingOpt;
    state.onboarding.simulateFresh = !!opts.simulateFresh;
    state.onboarding.forceNupView = !!opts.forceNupView;
    openOnboarding(pane);
  },
  closeOnboarding: () => closeOnboarding(false)
};

// A click that replaces something asks for a second one
function armed(btn) {
  if (btn.dataset.armed === '1') { btn.dataset.armed = ''; return true; }
  const label = btn.textContent;
  btn.dataset.armed = '1';
  btn.textContent = 'Confirmar?';
  setTimeout(() => {
    if (btn.isConnected && btn.dataset.armed === '1') { btn.dataset.armed = ''; btn.textContent = label; }
  }, 4000);
  return false;
}

// ==================== Render Functions ====================
function renderAll() {
  renderChrome();
  renderHome();
  renderPlaying();
  renderSaves();
  renderMods();
  renderSettings();
  renderSystem();
  if (state.onboarding.open) renderOnboarding();
  AudioEngine.syncBgm();
}

function renderChrome() {
  if (!state.config) return;
  document.documentElement.dataset.theme = state.config.accentTheme === 'torna' ? 'torna' : 'aegis';
  const muted = state.config.soundLevel === 'off' || !state.config.musicEnabled || state.playing.running;
  const btn = $('musicBtn');
  $('musicIcon').setAttribute('href', muted ? '#i-mute' : '#i-sound');
  btn.title = muted ? 'Ligar a música' : 'Silenciar a música';
  btn.setAttribute('aria-label', btn.title);

  const upRes = state.updater?.result, showUp = !!upRes?.hasUpdate && !state.playing?.running;
  $('topbarUpdateBtn').classList.toggle('hidden', !showUp);
  if (showUp) $('topbarUpdateLabel').textContent = `Nova versão ${upRes.latestTag || ''}`.trim();
}

const partyOf = s => s.activeBladeName ? `${s.leaderName} & ${s.activeBladeName}` : s.leaderName;
const saveLine = s => [s.regionName, partyOf(s), `Nv. ${s.leaderLevel}`, s.playTimeFormatted].filter(Boolean).join(' · ');

function renderHome() {
  const save = state.saves?.activeMain;
  const plan = state.launchPlan;

  if (save && save.isValid) {
    $('homeLandmark').textContent = save.landmarkName;
    $('homeMeta').textContent = saveLine(save);
  } else {
    $('homeLandmark').textContent = 'Nova aventura';
    $('homeMeta').textContent = 'Seu save aparece aqui depois da primeira partida.';
  }

  const playLabel = document.querySelector('#playBtn .play-btn-label');
  if (playLabel && state.install) {
    playLabel.textContent = state.preparing?.play ? 'Preparando' : state.install.isReadyToPlay ? 'Jogar' : 'Instalar';
  }

  if (plan) {
    $('playProfileLabel').textContent = state.install && !state.install.isReadyToPlay
      ? 'O jogo ainda não está instalado'
      : plan.profileSummary;
  }

}

function renderPlaying() {
  Palco.sleep(state.playing.running);
  $('playingProfile').textContent = state.playing.profile || 'Xenoblade Chronicles 2';
  if (state.playing.running) {
    if (!state.playingStartMs) state.playingStartMs = Date.now();
    clearInterval(state.playingTimerInterval);
    state.playingTimerInterval = setInterval(() => {
      const sec = Math.floor((Date.now() - state.playingStartMs) / 1000);
      const h = String(Math.floor(sec / 3600)).padStart(2, '0');
      const m = String(Math.floor((sec % 3600) / 60)).padStart(2, '0');
      const s = String(sec % 60).padStart(2, '0');
      $('playingTimer').textContent = `${h}:${m}:${s}`;
    }, 1000);
  } else {
    clearInterval(state.playingTimerInterval);
    state.playingStartMs = 0;
  }
}

function renderSaves() {
  const s = state.saves;
  if (!s) return;
  const active = s.activeMain;
  const snaps = s.snapshots || [];

  if (active && active.isValid) {
    $('activeSaveCard').innerHTML = `
      <div class="current">
        <h1>${esc(active.landmarkName)}</h1>
        <p>${esc(saveLine(active))}</p>
        <p>${esc(fmtGold(active.gold))}${s.activeTorna ? ' · Torna incluído' : ''}</p>
        <div class="backup">
          <input type="text" class="field" id="backupLabelInput" placeholder="Nome da cópia (opcional)">
          <button class="btn main" id="createBackupBtn" type="button" data-f>Salvar cópia</button>
        </div>
      </div>
    `;
    $('createBackupBtn').addEventListener('click', () => {
      AudioEngine.playSfx('decide', 0.8);
      cmd('saves.backup', { label: $('backupLabelInput').value.trim() });
    });
  } else {
    $('activeSaveCard').innerHTML = `<div class="current"><h1>Nenhum save ainda</h1><p>Comece a jogar ou importe um save.</p></div>`;
  }

  $('snapshotsList').innerHTML = snaps.length === 0
    ? `<p class="empty">Nenhuma cópia ainda. Salve uma antes de um momento importante.</p>`
    : snaps.map(sn => {
        const title = cleanSaveLabel(sn.label, sn.info);
        const subParts = [sn.info.landmarkName];
        if (sn.info.regionName && !sn.info.landmarkName.toLowerCase().startsWith(sn.info.regionName.toLowerCase())) subParts.push(sn.info.regionName);
        subParts.push(sn.info.summaryLine);
        return `
          <div class="row tall">
            <div><strong>${esc(title)}</strong><span class="say">${esc(subParts.join(' · '))}</span></div>
            <div class="opt-ctrl">${sn.isActiveMatch
              ? '<span class="value">Em uso</span>'
              : `<button class="btn" type="button" data-restore="${esc(sn.filePath)}" data-f>Restaurar</button>`}</div>
          </div>
        `;
      }).join('');

  $('snapshotsList').querySelectorAll('[data-restore]').forEach(btn => {
    btn.addEventListener('click', () => {
      if (!armed(btn)) return;
      cmd('saves.restore', { path: btn.dataset.restore });
    });
  });

  const emus = s.detectedEmulatorDirs || [];
  $('emulatorSavesWrap').innerHTML = emus.length === 0 ? '' :
    emus.map(d => {
      const emuName = detectEmulatorName(d);
      return `<button class="btn" type="button" data-import-emu="${esc(d)}" data-f title="${esc(d)}">Importar do ${esc(emuName)}</button>`;
    }).join('');
  $('emulatorSavesWrap').querySelectorAll('[data-import-emu]').forEach(btn => {
    btn.addEventListener('click', () => {
      if (active?.isValid && !armed(btn)) return;
      cmd('saves.restore', { path: btn.dataset.importEmu });
    });
  });
}

function cleanAddonTitle(addon) {
  const tid = String(addon.titleId || '').toLowerCase();
  if (tid.endsWith('9001')) return 'Torna — The Golden Country';
  if (tid.endsWith('9002')) return 'Pacote de Itens Úteis';
  if (tid.endsWith('9003')) return 'Novas Missões & Desafios';
  if (tid.endsWith('9004')) return 'Novas Blades Raras';
  if (tid.endsWith('9063')) return 'Vozes em Japonês';
  return addon.displayName;
}

const addonArt = { 9001: 'torna_bg', 9002: 'dlc_items', 9003: 'dlc_quests', 9004: 'dlc_blades', 9063: 'dlc_crest' };
const addonArtFor = a => `/media/art/small_${addonArt[String(a.titleId || '').slice(-4)] || 'argentum_bg'}.png`;

function packArt(id) {
  if (!id) return `url('/media/art/small_keyart_bg.png')`;
  const own = /^(pt[-_]?br[-_]?jp|en[-_]?unburger)$/i.test(id) ? 'dlc_blades' : /^pt[-_]?br$/i.test(id) ? 'dlc_battle' : 'argentum_bg';
  return `url('/media/pack-thumb/${encodeURIComponent(id)}.png'), url('/media/art/small_${own}.png')`;
}

function renderUnburgerControls() {
  const btn = $('unburgerDownloadBtn');
  if (!btn) return;
  const cancelBtn = $('unburgerCancelBtn');
  const hint = $('unburgerHint');
  const progWrap = $('unburgerProgInline');
  const prog = state.unburgerProgress;
  const running = !!state.unburger?.running;
  const installedPack = (state.mods?.installedPacks || []).find(p => p.id.toLowerCase() === 'en-unburger');
  const hasRomfs = !!state.install?.hasRomfs;
  const playing = !!state.playing?.running;

  if (hint) {
    hint.textContent = !installedPack ? 'Tradução em inglês mais próxima do roteiro japonês.'
      : installedPack.isActive ? 'Em uso. Você pode procurar uma versão mais nova.'
      : 'Instalado. Ative na lista acima.';
  }

  btn.textContent = installedPack ? 'Atualizar' : 'Baixar';
  btn.classList.toggle('hidden', running);
  btn.disabled = !hasRomfs || playing || running;
  cancelBtn?.classList.toggle('hidden', !running);

  if (progWrap) {
    const showProg = running || (prog && !prog.isDone);
    progWrap.classList.toggle('hidden', !showProg);
    if (showProg && prog) {
      $('unburgerProgFill').style.width = `${Math.max(0, Math.min(100, prog.percent || 0))}%`;
      $('unburgerProgFill').classList.toggle('err', !!prog.isError);
      $('unburgerProgText').textContent = `${prog.detail || prog.stage} (${Math.round(prog.percent || 0)}%)`;
    }
  }
}

function renderMods() {
  const m = state.mods;
  if (!m) {
    renderUnburgerControls();
    return;
  }

  const items = [
    {
      id: '',
      name: 'Original do jogo',
      sub: 'Sem pacotes',
      active: !m.activeResourcePack
    },
    ...(m.installedPacks || []).map(p => {
      const subParts = [];
      if (p.version && !/^ptbr_/i.test(p.version)) subParts.push(p.version);
      subParts.push(fmtBytes(p.sizeBytes));
      return {
        id: p.id,
        name: p.name,
        sub: subParts.join(' · '),
        active: p.isActive
      };
    })
  ];
  $('packsList').innerHTML = items.map(it => `
    <div class="row">
      <span class="thumb" style="background-image:${packArt(it.id).replace(/"/g, '')}"></span>
      <div><strong>${esc(it.name)}</strong><span class="say">${esc(it.sub)}</span></div>
      <div class="opt-ctrl">${it.active ? '<span class="value">Em uso</span>' : `<button class="btn" type="button" data-pack="${esc(it.id)}" data-f>Ativar</button>`}</div>
    </div>`).join('');

  $('packsList').querySelectorAll('[data-pack]').forEach(btn => {
    btn.addEventListener('click', () => {
      AudioEngine.playSfx('decide', 0.8);
      cmd('mods.activate', { id: btn.dataset.pack });
    });
  });

  // Hide tiny 576-byte internal license keys so players only see real expansions & voice packs
  const visibleAddons = (m.addons || []).filter(a =>
    a.sizeBytes > 10000 && !/Licen[çc]a Expansion Pass/i.test(a.displayName)
  );
  $('addonsGrid').innerHTML = visibleAddons.length ? visibleAddons.map(a => `
    <div class="row">
      <span class="thumb" style="background-image:url('${addonArtFor(a)}')"></span>
      <div><strong>${esc(cleanAddonTitle(a))}</strong></div>
      <span class="value">${esc(fmtBytes(a.sizeBytes))}</span>
    </div>`).join('') : '<p class="empty">Nenhuma expansão instalada.</p>';

  renderUnburgerControls();
}

function renderSettings() {
  const cfg = state.config;
  const ini = state.ini || {};
  const hw = state.hardware;
  if (!cfg) return;

  $('cfgPreset').innerHTML = (state.presets || []).map(p =>
    `<option value="${esc(p.id)}">${esc(p.name)}</option>`
  ).join('');
  $('cfgPreset').value = cfg.preset;

  setSelect('iniWindowMode', ini['Display.window_mode'] || 'auto');
  setSelect('iniOutputRes', ini['Display.output_resolution'] || 'auto');
  const upscale = $('iniUpscale');
  if (state.hardware?.fsr4 && !upscale.querySelector('[value^=fsr4]')) // the cards AMD has a model for
    upscale.querySelector('[value=fsr3_native]').insertAdjacentHTML('beforebegin',
      [['native', 'Nativo'], ['quality', 'Qualidade'], ['balanced', 'Equilibrado'], ['performance', 'Desempenho']].map(([v, name]) => `<option value="fsr4_${v}">FSR 4 · ${name}</option>`).join(''));
  setSelect('iniUpscale', ini['Graphics.upscale'] || 'off');
  setSelect('iniDlssPreset', ini['Graphics.dlss_preset'] || 'auto');
  setSelect('iniResolution', ini['Graphics.resolution'] || '1');
  const activePackId = (ini['Display.resource_pack'] || '').toLowerCase();
  const activePackMeta = (state.mods?.installedPacks || []).find(p => p.id.toLowerCase() === activePackId);
  const jpNames = activePackId === 'pt-br-jp' || activePackId === 'en-unburger' || !!activePackMeta?.jpNames;
  const amiiboSel = $('iniAmiibo');
  if (amiiboSel && amiiboSel.options.length >= 3) {
    amiiboSel.options[1].textContent = jpNames ? 'Homura' : 'Pyra';
    amiiboSel.options[2].textContent = jpNames ? 'Hikari' : 'Mythra';
  }
  setSelect('iniPrompts', ini['Input.controller_prompts'] || 'auto');
  setSelect('iniAmiibo', ini['Input.amiibo'] || '0');
  setSelect('iniAnisotropy', ini['Graphics.anisotropy'] || '0');
  setSelect('iniSharpness', ini['Graphics.upscale_sharpness'] || '0.1');
  setSelect('iniMipBias', ini['Graphics.upscale_mip_bias'] || 'auto');
  setSelect('iniTonemap', ini['Graphics.tonemap'] || 'native');
  setSelect('iniBloomMode', ini['Graphics.bloom_mode'] || 'native');
  setSelect('iniLanguage', ini['Display.language'] || '1');

  $('iniShadows').checked = (ini['Graphics.shadows'] ?? '1') !== '0';
  setSelect('iniVsync', ini['Graphics.vsync'] ?? '1');
  $('iniContactShadows').checked = (ini['Graphics.contact_shadows'] ?? '0') === '1';
  $('iniSunShafts').checked = (ini['Graphics.sun_shafts'] ?? '0') === '1';
  $('iniShowFps').checked = (ini['Performance.show_fps'] ?? '0') === '1';
  $('iniDocked').checked = (ini['Display.docked'] ?? '1') !== '0';
  $('iniDiscord').checked = (ini['Network.discord_presence'] ?? '1') !== '0';
  if ($('iniMuteUnfocused')) $('iniMuteUnfocused').checked = (ini['Display.mute_unfocused'] ?? '0') === '1';

  const liveFps = ini['Performance.fps_limit'];
  const fpsVal = (liveFps !== undefined && liveFps !== 'game' && /^\d+$/.test(liveFps))
    ? liveFps
    : String(cfg.customXc2Fps ?? 120);
  setSelect('cfgCustomFps', fpsVal);
  setSelect('cfgXc2Distance', cfg.xc2Distance || 'auto');
  setSelect('cfgOnLaunch', cfg.closeAfterLaunch ? 'close' : cfg.minimizeOnLaunch ? 'min' : 'stay');
  fillLanguages();
  if ($('cfgAutoCheckUpdates')) $('cfgAutoCheckUpdates').checked = cfg.autoCheckUpdates !== false;
  $('cfgTrack').innerHTML = '<option value="">Desligada</option>' + (state.bgmTracks || []).filter(t => t.available).map(t => `<option value="${esc(t.id)}">${esc(t.title)}</option>`).join('');
  setSelect('cfgTrack', cfg.musicEnabled && cfg.soundLevel !== 'off' ? cfg.musicTrack || 'm01' : '');
  setSelect('cfgSound', cfg.soundLevel || 'low');
  setSelect('cfgArt', cfg.accentTheme === 'torna' ? 'torna' : 'aegis');

  if (hw) {
    $('fpsMonitorHint').textContent = `Seu monitor está em ${hw.monitorRefreshHz} Hz. As cenas de história seguem em 30 FPS.`;
  }

  const inst = state.install;
  renderDlssAndShaderControls(inst, hw);

  renderSteamAccounts();
  XCSelect.syncAll();
}

function renderDlssAndShaderControls(inst, hw) {
  const dlssRow = $('dlssLibraryRow');
  const dlssRun = !!state.dlss?.running;
  const dlssProg = state.dlssProgress;
  if (dlssRow) {
    const showDlssRow = !!(hw?.isNvidiaRtx || inst?.hasDlss);
    dlssRow.classList.toggle('hidden', !showDlssRow);
    const hint = $('dlssLibraryHint');
    if (hint && inst) {
      if (inst.hasDlss) {
        hint.textContent = inst.dlssVersion ? `Instalada · versão ${inst.dlssVersion}` : 'Instalada';
      } else {
        hint.textContent = 'Não instalada: o jogo usa FSR. Baixe do GitHub da NVIDIA ou escolha a sua.';
      }
    }
    const dlBtn = $('dlssDownloadBtn');
    const pickBtn = $('dlssPickLocalBtn');
    const cancelBtn = $('dlssCancelBtn');
    if (dlBtn) {
      dlBtn.textContent = inst?.hasDlss ? 'Atualizar' : 'Baixar';
      dlBtn.classList.toggle('hidden', dlssRun);
      dlBtn.disabled = !!state.playing?.running;
    }
    if (pickBtn) {
      pickBtn.classList.toggle('hidden', dlssRun);
      pickBtn.disabled = !!state.playing?.running;
    }
    cancelBtn?.classList.toggle('hidden', !dlssRun);

    const progWrap = $('dlssProgInline');
    if (progWrap) {
      const showProg = dlssRun || (dlssProg && !dlssProg.isDone);
      progWrap.classList.toggle('hidden', !showProg);
      if (showProg && dlssProg) {
        $('dlssProgFill').style.width = `${Math.max(0, Math.min(100, dlssProg.percent || 0))}%`;
        $('dlssProgFill').classList.toggle('err', !!dlssProg.isError);
        $('dlssProgText').textContent = `${dlssProg.detail || dlssProg.stage} (${Math.round(dlssProg.percent || 0)}%)`;
      }
    }
  }

  const shRun = !!state.shaderBuild?.running;
  const shProg = state.shaderProgress;
  if (inst && $('shaderCacheHint')) {
    const cnt = inst.shaderCatalogCount ? inst.shaderCatalogCount.toLocaleString(I18N.locale) : null;
    $('shaderCacheHint').textContent = inst.shaderCachePrecompiled && cnt ? `${cnt} shaders prontos para a sua placa.`
      : cnt ? `${cnt} shaders serão preparados na próxima vez que o jogo abrir.`
      : 'Preparar antes evita engasgos na primeira vez em cada lugar.';
  }
  const buildBtn = $('buildShaderCatalogBtn');
  const cancelShBtn = $('cancelShaderCatalogBtn');
  if (buildBtn) {
    buildBtn.textContent = inst?.shaderCatalogCount > 0 ? 'Refazer' : 'Preparar';
    buildBtn.classList.toggle('hidden', shRun);
    buildBtn.disabled = !inst?.hasRomfs || !!state.playing?.running;
  }
  cancelShBtn?.classList.toggle('hidden', !shRun);
  const shProgWrap = $('shaderProgInline');
  if (shProgWrap) {
    const showShProg = shRun || (shProg && !shProg.isDone);
    shProgWrap.classList.toggle('hidden', !showShProg);
    if (showShProg && shProg) {
      $('shaderProgFill').style.width = `${Math.max(0, Math.min(100, shProg.percent || 0))}%`;
      $('shaderProgFill').classList.toggle('err', !!shProg.isError);
      $('shaderProgText').textContent = `${shProg.detail || shProg.stage} (${Math.round(shProg.percent || 0)}%)`;
    }
  }
}

function renderSteamAccounts() {
  const accs = state.steam || [], wrap = $('steamAccountsArea');
  if (!accs.length) { wrap.innerHTML = ''; return; }
  const open = accs.some(a => a.isSteamRunning);
  wrap.innerHTML = accs.map(a => `
    <div class="row opt-row">
      <div class="opt-label"><strong>${accs.length > 1 ? `Steam · ${esc(a.personaName)}` : 'Steam'}</strong><span class="hint">${open ? 'Feche a Steam para mudar o atalho.' : 'Põe o Xenoblade Chronicles 2 na sua biblioteca, com capa e ícone.'}</span></div>
      <div class="opt-ctrl">
        ${a.hasShortcut ? `<button class="btn" type="button" data-steam-rem="${esc(a.userId)}" data-f>Remover</button>` : ''}
        <button class="btn" type="button" data-steam-add="${esc(a.userId)}" data-f>${a.hasShortcut ? 'Atualizar' : 'Adicionar à biblioteca'}</button>
      </div>
    </div>`).join('');
  wrap.querySelectorAll('[data-steam-add]').forEach(btn => btn.addEventListener('click', () => cmd('steam.add', { userId: btn.dataset.steamAdd, launchViaLauncher: true })));
  wrap.querySelectorAll('[data-steam-rem]').forEach(btn => btn.addEventListener('click', () => cmd('steam.remove', { userId: btn.dataset.steamRem })));
}

function renderSystem() {
  const inst = state.install;
  const hw = state.hardware;
  if (inst) {
    $('sysInstallPath').textContent = inst.installDir;
    const dirs = inst.availableInstallDirs || [];
    $('installSwitcher').innerHTML = dirs.filter(d => d.toLowerCase() !== inst.installDir.toLowerCase()).map(d => {
      const low = d.toLowerCase();
      const label = low.endsWith('\\work\\test') ? 'Usar a cópia de teste' : low.endsWith('\\games') ? 'Usar a principal' : `Usar ${d}`;
      return `<button class="btn" type="button" data-switch-inst="${esc(d)}" title="${esc(d)}" data-f>${esc(label)}</button>`;
    }).join('') + `<button class="btn" id="pickInstallBtn" type="button" data-f>Trocar pasta</button>`;

    $('installSwitcher').querySelectorAll('[data-switch-inst]').forEach(btn => {
      btn.addEventListener('click', () => {
        cmd('system.switchInstall', { path: btn.dataset.switchInst });
      });
    });
    $('pickInstallBtn')?.addEventListener('click', () => cmd('system.pickInstall'));

    const checks = [
      ['Executável', inst.hasExe, inst.hasExe ? 'OK' : 'Ausente'],
      ['Código do jogo', inst.hasAotDll, inst.hasAotDll ? 'OK' : 'Ausente'],
      ['Arquivos', inst.hasRomfs, inst.hasRomfs ? 'OK' : 'Ausente'],
      ['Upscaling', inst.hasDlss, inst.hasDlss ? 'DLSS / DLAA' : 'FSR 3.1'],
      ['Expansões', inst.addons.length > 0, `${inst.addons.length} pacotes`],
      ['Shaders', inst.shaderCacheFiles > 0, fmtBytes(inst.shaderCacheBytes)]
    ];
    $('integrityGrid').innerHTML = checks.map(([name, ok, tag]) => `<div><dt>${esc(name)}</dt><dd${ok ? '' : ' class="warn"'}>${esc(tag)}</dd></div>`).join('');
  }

  if (hw) {
    $('hwGrid').innerHTML = [
      ['Placa de vídeo', `${hw.gpuName.replace('NVIDIA GeForce ', '')} · ${hw.gpuVramGb} GB`],
      ['Monitor', `${hw.screenWidth} × ${hw.screenHeight} · ${hw.monitorRefreshHz} Hz`],
      ['Memória', `${hw.totalRamGb} GB`],
      ['Espaço livre', `${hw.installDriveLetter} ${hw.freeInstallDriveGb} GB`]
    ].map(([k, v]) => `<div><dt>${k}</dt><dd>${esc(v)}</dd></div>`).join('');
  }

  renderUpdater();
  renderSetup();
  renderLogs();
}

function renderUpdater() {
  const u = state.updater || { currentVersion: '', checking: false, applying: false, result: null };
  const res = u.result;
  const badge = $('updateVersionBadge');
  const desc = $('updateStatusDesc');
  const notes = $('updateNotesBox');
  const applyBtn = $('updateApplyBtn');
  const checkBtn = $('updateCheckBtn');
  const cancelBtn = $('updateCancelBtn');
  const progWrap = $('updateProgressWrap');
  if (!badge || !desc) return;

  const busy = !!u.checking || !!u.applying;
  const gameRunning = !!state.playing?.running;
  const curVer = u.currentVersion || '';

  if (u.applying) {
    badge.textContent = 'Atualizando…';
    badge.className = 'value warn';
  } else if (u.checking) {
    badge.textContent = 'Verificando…';
    badge.className = 'value';
  } else if (res?.hasUpdate) {
    badge.textContent = `v${curVer} → ${res.latestTag}`;
    badge.className = 'value warn';
  } else {
    badge.textContent = `v${curVer}`;
    badge.className = 'value';
  }

  desc.textContent = u.applying ? 'Baixando. Saves, jogo e configurações não são tocados.'
    : u.checking ? 'Procurando…'
    : res?.hasUpdate ? `A versão ${res.latestTag} está disponível. O launcher reinicia ao terminar.`
    : res?.error ? res.error
    : res ? 'Você está na versão mais recente.' : 'Procure por correções e novidades.';

  if (notes) {
    const body = (res?.hasUpdate && res.releaseNotes) ? res.releaseNotes.trim() : '';
    notes.classList.toggle('hidden', !body);
    if (body) notes.innerHTML = window.formatReleaseNotes(body);
  }

  if (applyBtn) {
    applyBtn.classList.toggle('hidden', !(res?.hasUpdate) || !!u.applying);
    applyBtn.disabled = busy || gameRunning || !!state.setup?.running || !!state.dlss?.running || !!state.shaderBuild?.running;
    applyBtn.textContent = 'Atualizar agora';
  }
  if (checkBtn) {
    checkBtn.classList.toggle('hidden', !!u.applying || !!res?.hasUpdate);
    checkBtn.disabled = busy;
    checkBtn.textContent = u.checking ? 'Procurando…' : 'Procurar';
  }
  cancelBtn?.classList.toggle('hidden', !u.applying);

  const p = state.updateProgress;
  if (progWrap) {
    const showProg = !!u.applying || (p && (!p.isDone || p.isError));
    progWrap.classList.toggle('hidden', !showProg);
    if (showProg && p) {
      $('updateProgStage').textContent = p.stage || 'Atualizando…';
      $('updateProgPct').textContent = `${Math.round(p.percent || 0)}%`;
      $('updateProgFill').style.width = `${Math.max(0, Math.min(100, p.percent || 0))}%`;
      $('updateProgFill').classList.toggle('err', !!p.isError);
      $('updateProgDetail').textContent = p.detail || '';
    }
  }
}

function renderSetup() {
  const s = state.setup || { running: false };
  const inst = state.install;
  const aotBtn = $('aotRecompileBtn');
  const progWrap = $('setupProgressWrap');
  const locked = !!s.running || !!state.playing?.running || !!state.updater?.applying;
  const newer = !!inst?.hintsNewerThanAot;
  aotBtn.classList.toggle('hidden', !inst?.hasExefsForAot || !!s.running);
  aotBtn.disabled = locked;
  aotBtn.classList.toggle('main', newer);
  $('setupFromNupBtn').classList.toggle('hidden', !!s.running);
  $('setupFromNupBtn').disabled = locked;
  $('setupPanelDesc').textContent = newer
    ? 'O jogo encontrou trechos novos enquanto você jogava. Compilar de novo deixa essas partes mais rápidas. Leva alguns minutos.'
    : 'O jogo do Switch é traduzido para o seu processador uma vez só. Só compile de novo se algo der errado.';
  $('setupCancelBtn')?.classList.toggle('hidden', !s.running);

  if (state.setupProgress && progWrap) {
    const p = state.setupProgress;
    progWrap.classList.remove('hidden');
    $('setupProgStage').textContent = p.stageCount > 0 && p.stageIndex > 0
      ? `Etapa ${p.stageIndex} de ${p.stageCount} · ${p.stage}`
      : p.stage;
    $('setupProgPct').textContent = `${Math.round(p.percent || 0)}%`;
    $('setupProgFill').style.width = `${Math.max(0, Math.min(100, p.percent || 0))}%`;
    $('setupProgFill').classList.toggle('err', !!p.isError);
    $('setupProgDetail').textContent = p.detail || '';
  }
}

function renderLogs() {
  const txt = state.logs?.[state.logTab] || '';
  const pre = $('logViewer');
  if (!pre) return;
  pre.textContent = txt;
  pre.scrollTop = pre.scrollHeight;
}

function setSelect(id, val) {
  const el = $(id);
  if (!el) return;
  if ([...el.options].some(o => o.value === val)) el.value = val;
  XCSelect.syncButton(el);
}

// ==================== Interactive Onboarding Wizard ====================
// Only the steps this person needs: names when there is a translation to choose, the save when there is none yet.
// 'controls' is not a step: the help menu opens it by itself.
function obSteps() {
  const steps = ['install', 'graphics'];
  const packs = state.mods?.installedPacks || [];
  if (packs.some(p => /^pt-br(-jp)?$/i.test(p.id) && (I18N.lang === 'pt' || p.isActive))) steps.push('language');
  if (!state.saves?.activeMain?.isValid || state.onboarding.simulateFresh) steps.push('saves');
  return steps;
}
const OB_NAMES = { install: 'Jogo', graphics: 'Imagem', language: 'Nomes', saves: 'Save' };

function isInstallReadyForOnboarding() {
  return !state.onboarding.simulateMissing && !!state.install?.isReadyToPlay;
}

function openOnboarding(pane = 'install') {
  XCSelect.close();
  state.onboarding.autoOpenedOnce = true;
  state.onboarding.open = true;
  state.onboarding.pane = pane;
  state.onboarding.padTestLock = false;
  document.body.classList.add('onboarding-open');
  showPage();
  $('onboardingOverlay').setAttribute('aria-hidden', 'false');
  renderOnboarding();
  clearFocus();
}

function closeOnboarding(markComplete = false) {
  if (!state.onboarding.open && !markComplete) return;
  if (state.onboarding.open && !markComplete) AudioEngine.playSfx('cancel', 0.72);
  state.onboarding.open = false;
  state.onboarding.padTestLock = false;
  state.onboarding.forceNupView = false;
  state.onboarding.simulateMissing = false;
  state.onboarding.simulateFresh = false;
  document.body.classList.remove('onboarding-open');
  showPage();
  $('onboardingOverlay').setAttribute('aria-hidden', 'true');
  XCSelect.close();
  if (markComplete) cmd('onboarding.complete');
  clearFocus();
}

function moveOnboarding(delta) {
  const steps = obSteps(), at = steps.indexOf(state.onboarding.pane);
  if (at < 0) return;
  const next = Math.max(0, Math.min(steps.length - 1, at + delta));
  if (delta > 0 && !isInstallReadyForOnboarding()) return; // nothing to set up without the game
  setOnboardingPane(steps[next]);
}

function setOnboardingPane(pane) {
  if (pane !== state.onboarding.pane) {
    const steps = obSteps();
    AudioEngine.playSfx(steps.indexOf(pane) > steps.indexOf(state.onboarding.pane) ? 'decide' : 'cancel', 0.72);
  }
  XCSelect.close();
  state.onboarding.pane = pane;
  renderOnboarding();
  clearFocus();
}

function leaveOnboarding() {
  const ready = isInstallReadyForOnboarding(), help = state.onboarding.pane === 'controls';
  closeOnboarding(ready && !help);
  if (!ready && !help) window.libraryBack?.();
}

function finishOnboarding() {
  closeOnboarding(true);
  goScreen('home');
  showToast('Tudo pronto.');
}

function renderOnboarding() {
  if (!state.onboarding.open) return;
  const steps = obSteps(), help = state.onboarding.pane === 'controls';
  if (!help && !steps.includes(state.onboarding.pane)) state.onboarding.pane = steps[steps.length - 1];
  const pane = state.onboarding.pane, at = steps.indexOf(pane), ready = isInstallReadyForOnboarding();

  document.querySelector('#onboardingOverlay .plate-head h2').textContent = help ? 'Controle e atalhos' : 'Guia inicial';
  $('obStepper').innerHTML = help ? '' : steps.map((k, i) =>
    `<button type="button" class="${i === at ? 'on' : ''}" data-ob-step="${k}" ${i && !ready ? 'disabled' : ''} data-f>${OB_NAMES[k]}</button>`).join('');
  $('obStepper').querySelectorAll('[data-ob-step]').forEach(b => b.addEventListener('click', () => setOnboardingPane(b.dataset.obStep)));
  document.querySelectorAll('.ob-pane').forEach(p => p.classList.toggle('on', p.dataset.obPane === pane));

  renderOnboardingInstall();
  renderOnboardingGraphics();
  renderOnboardingLanguage();
  renderOnboardingSaves();
  renderOnboardingControls();
  fillLanguages();

  $('obPrevBtn').classList.toggle('hidden', at <= 0);
  $('obSkipBtn').textContent = help || state.config?.onboardingCompleted ? 'Fechar' : 'Agora não';
  const next = $('obNextBtn');
  next.classList.toggle('hidden', help);
  next.disabled = !ready || !!state.setup?.running;
  next.textContent = at === steps.length - 1 ? 'Concluir' : 'Continuar';
}

function renderOnboardingInstall() {
  const inst = state.install;
  const hw = state.hardware;
  const rec = state.recommendation;
  const isReady = isInstallReadyForOnboarding();
  const showNup = !isReady || state.onboarding.forceNupView;

  $('obInstallReadyView')?.classList.toggle('hidden', showNup);
  $('obInstallNupView')?.classList.toggle('hidden', !showNup);

  if (inst && !showNup) {
    const visibleAddons = (inst.addons || []).filter(a =>
      a.sizeBytes > 10000 && !/Licen[çc]a Expansion Pass/i.test(a.displayName)
    );
    const hasTorna = visibleAddons.some(a => String(a.titleId || '').toLowerCase().endsWith('9001'));
    const hasJpVoice = visibleAddons.some(a => String(a.titleId || '').toLowerCase().endsWith('9063'));
    const addonDetail = [
      hasTorna ? 'Torna' : null,
      hasJpVoice ? 'Vozes em japonês' : null
    ].filter(Boolean).join(' · ') || 'Só o jogo principal';

    const gpuShort = hw ? hw.gpuName.replace(/^NVIDIA GeForce\s+/i, '') : 'GPU Vulkan';
    const shaderCnt = inst.shaderCatalogCount ? inst.shaderCatalogCount.toLocaleString(I18N.locale) : null;
    const shaderSub = inst.shaderCachePrecompiled && shaderCnt ? 'Já preparados para a sua placa' : 'Preparados na primeira vez que o jogo abrir';

    const row = (name, detail) => `<div class="row"><div><strong>${name}</strong></div><span class="value">${detail}</span></div>`;
    $('obReadyChecklist').innerHTML =
      row('Jogo', 'Switch 2 Edition 3.0.1') +
      row('Expansões', esc(addonDetail)) +
      row('Placa de vídeo', `${esc(gpuShort)}${hw ? ` · ${hw.gpuVramGb} GB` : ''}`) +
      row('Shaders', shaderSub);
    $('obReadyPath').textContent = inst.installDir || '—';
  }

  // NUP View checklist & setup progress
  if (showNup) {
    const simMissing = state.onboarding.simulateMissing;
    const hasExe = !simMissing && !!inst?.hasExe;
    const hasAot = !simMissing && !!inst?.hasAotDll;
    const hasRom = !simMissing && !!inst?.hasRomfs;
    const diskOk = hw ? hw.diskBudgetOk : true;

    const diskText = hw ? `${esc(hw.installDriveLetter)} ${hw.freeInstallDriveGb} GB livres` : 'Verificando…';

    const check = (name, detail, ok, no, soon) => `<div class="row"><div><strong>${name}</strong></div><span class="value ${ok || soon ? '' : 'warn'}">${ok ? detail : no}</span></div>`;
    $('obNupChecklist').innerHTML =
      check('Espaço em disco', diskText, diskOk, 'Pouco espaço') +
      check('Motor', LINUX ? 'xenoblade2' : 'xenoblade2.exe', hasExe, 'Vem com o launcher', true) +
      check('Arquivos do jogo', 'romfs', hasRom, 'Vem do .nup', true) +
      check('Código do jogo', LINUX ? 'xenoblade2_code.so' : 'xenoblade2_code.dll', hasAot, 'Será compilado', true);
    $('obBackToReadyBtn')?.classList.toggle('hidden', !isReady);

    const s = state.setup || { running: false, preflight: null };
    const pre = s.preflight;
    const pickBtn = $('obPickNupBtn');
    const preBox = $('obNupPreflight');
    const startBtn = $('obStartInstallBtn');
    const cancelBtn = $('obCancelInstallBtn');
    const progWrap = $('obNupProgress');

    if (pickBtn) pickBtn.disabled = !!s.running;
    if (pre && pre.nup) {
      const nup = pre.nup;
      $('obDropTitle').textContent = `${nup.gameTitle}${nup.displayVersion ? ' ' + nup.displayVersion : ''}`;
      $('obDropSub').textContent = 'Clique para escolher outro arquivo';
      preBox?.classList.remove('hidden');
      preBox.innerHTML = `
        <div class="row"><div><strong>Conteúdo</strong></div><span class="value">${nup.packageCount} pacotes · ${Number(nup.totalFileCount || 0).toLocaleString(I18N.locale)} arquivos · est. ${fmtBytes(nup.estimatedOutputBytes)}</span></div>
        <div class="row tall"><div><strong>Pasta de destino</strong><span class="say path">${esc(pre.targetInstallDir)} (livre: ${fmtBytes(pre.freeDiskBytes)})</span></div></div>
        ${pre.blockingReason
          ? `<div class="setup-warn">${esc(pre.blockingReason)}</div>`
          : `<label class="setup-check"><input type="checkbox" id="obForceAot" ${!pre.targetAlreadyHasAot ? 'checked disabled' : ''}> Compilar o código do jogo de novo</label>`}
      `;
      startBtn?.classList.toggle('hidden', !pre.readyToRun || !!s.running);
    } else {
      $('obDropTitle').textContent = 'Arraste o arquivo .nup ou clique para escolher';
      $('obDropSub').textContent = 'Jogo, Torna e expansões entram juntos, se estiverem no arquivo.';
      preBox?.classList.add('hidden');
      startBtn?.classList.add('hidden');
    }
    cancelBtn?.classList.toggle('hidden', !s.running);

    if (state.setupProgress && progWrap) {
      const p = state.setupProgress;
      progWrap.classList.remove('hidden');
      $('obProgStage').textContent = p.stageCount > 0 && p.stageIndex > 0
        ? `Etapa ${p.stageIndex} de ${p.stageCount} · ${p.stage}`
        : p.stage;
      $('obProgPct').textContent = `${Math.round(p.percent || 0)}%`;
      $('obProgFill').style.width = `${Math.max(0, Math.min(100, p.percent || 0))}%`;
      $('obProgFill').classList.toggle('err', !!p.isError);
      $('obProgDetail').textContent = p.detail || '';

    } else {
      progWrap?.classList.add('hidden');
    }
  }
}

function pickOnboardingPresets(allPresets, recId) {
  const byId = new Map((allPresets || []).map(p => [p.id, p]));
  const picked = [];
  const add = (id) => {
    const p = byId.get(id);
    if (p && !picked.some(x => x.id === p.id)) picked.push(p);
  };
  add(recId || '120_1440_dlaa');
  // Choose complementary options: sharper/higher-res + smoother/lighter + Original Switch 2
  // A simple card is offered what sits next to its own setting, not 4K.
  const pool = recId === '60_1080_qual' ? ['60_1080_dlaa', '120_1080_dlaa'] : ['120_4k_dlss_qual', '120_1440_dlss_qual', '120_1440_dlaa', '60_1440_dlss_qual', '60_1440_dlaa', '120_1080_dlaa', '60_1080_dlaa', '60_4k_dlaa'];
  for (const id of pool) {
    if (picked.length >= 3) break;
    add(id);
  }
  add('original');
  return picked.slice(0, 4);
}

function adaptPresetCopy(preset, hw, inst) {
  if (preset.id === 'original') return { title: 'Original', desc: 'A mesma imagem e o mesmo ritmo do console.' };
  const rtx = hw?.isNvidiaRtx && inst?.hasDlss;
  return { title: rtx ? preset.name : preset.name.replace(/DLSS|DLAA/g, 'FSR'), desc: preset.description };
}

function renderOnboardingGraphics() {
  const hw = state.hardware;
  const inst = state.install;
  const cfg = state.config;
  const rec = state.recommendation;
  if (!cfg) return;

  if (rec) {
    $('obRecBanner').innerHTML = `<p class="lead">${esc(rec.reason)}</p>${rec.diskWarning ? `<p class="lead warn">${esc(rec.diskWarning)}</p>` : ''}`;
  }

  const cards = pickOnboardingPresets(state.presets, rec?.recommendedPresetId);
  $('obPresetGrid').innerHTML = cards.map(p => {
    const isSel = cfg.preset === p.id;
    const isRec = rec && p.id === rec.recommendedPresetId;
    const copy = adaptPresetCopy(p, hw, inst);
    return `
      <button class="row pick" type="button" role="radio" aria-checked="${isSel}" data-ob-preset="${esc(p.id)}" data-f>
        <span class="radio"></span>
        <span class="pick-text"><strong>${esc(copy.title)}</strong><span class="say">${esc(copy.desc)}</span></span>
        ${isRec ? '<span class="value">Recomendado</span>' : ''}
      </button>`;
  }).join('');

  $('obPresetGrid').querySelectorAll('[data-ob-preset]').forEach(btn => {
    btn.addEventListener('click', () => {
      AudioEngine.playSfx('decide', 0.78);
      cmd('preset.set', { id: btn.dataset.obPreset });
    });
  });

  renderOnboardingOptCards(hw, inst);
}

function renderOnboardingOptCards(hw, inst) {
  const wrap = $('obOptGrid');
  if (!wrap) return;

  const simOpt = !!state.onboarding.simulateMissingOpt;
  const isRtx = !!hw?.isNvidiaRtx;
  const hasDlss = !simOpt && !!inst?.hasDlss;
  const hasRomfs = !state.onboarding.simulateMissing && !!inst?.hasRomfs;
  const shaderCnt = simOpt ? 0 : (inst?.shaderCatalogCount || 0);
  const precompiled = !simOpt && !!inst?.shaderCachePrecompiled;
  const dlssRun = !!state.dlss?.running;
  const dlssProg = state.dlssProgress;
  const shRun = !!state.shaderBuild?.running;
  const shProg = state.shaderProgress;

  const row = (name, say, ctrl, prog) => `
    <div class="row tall">
      <div><strong>${name}</strong><span class="say">${say}</span>${prog ? `<div class="progress"><div class="track"><div style="width:${Math.round(prog.percent || 0)}%"></div></div><small>${esc(prog.detail || '')}</small></div>` : ''}</div>
      <div class="opt-ctrl">${ctrl}</div>
    </div>`;
  const rows = [];

  if (isRtx) rows.push(
    dlssRun ? row('DLSS', `${esc(dlssProg?.stage || 'Baixando…')} · ${Math.round(dlssProg?.percent || 0)}%`, '<button class="btn" id="obDlssCancelBtn" type="button" data-f>Cancelar</button>', dlssProg || {})
    : hasDlss ? row('DLSS', 'Sua placa RTX usa DLSS e DLAA.', '<span class="value">Instalado</span>')
    : row('DLSS', 'Imagem melhor na sua placa RTX. Vem direto do GitHub da NVIDIA. Sem ele, o jogo usa FSR.',
        '<button class="link" id="obDlssPickBtn" type="button" data-f>Já tenho o arquivo</button><button class="btn" id="obDlssDownloadBtn" type="button" data-f>Baixar</button>'));

  const cnt = shaderCnt.toLocaleString(I18N.locale);
  rows.push(
    shRun ? row('Shaders', `${esc(shProg?.stageIndex > 0 ? `Etapa ${shProg.stageIndex} de 4 · ${shProg.stage}` : shProg?.stage || 'Preparando…')} · ${Math.round(shProg?.percent || 0)}%`, '<button class="btn" id="obShaderCancelBtn" type="button" data-f>Cancelar</button>', shProg || {})
    : shaderCnt > 0 ? row('Shaders', precompiled ? `${cnt} shaders prontos para a sua placa.` : 'O jogo prepara tudo uma vez, na primeira abertura.', precompiled ? '<span class="value">Prontos</span>' : '')
    : row('Shaders', hasRomfs ? 'Preparar agora evita engasgos na primeira vez em cada lugar.' : 'Depois que o jogo estiver instalado.',
        `<button class="btn" id="obShaderBuildBtn" type="button" ${hasRomfs ? '' : 'disabled'} data-f>Preparar</button>`));
  wrap.innerHTML = rows.join('');

  $('obDlssDownloadBtn')?.addEventListener('click', () => { AudioEngine.playSfx('decide', 0.8); cmd('dlss.download'); });
  $('obDlssPickBtn')?.addEventListener('click', () => { AudioEngine.playSfx('open', 0.75); cmd('dlss.pickLocal'); });
  $('obDlssCancelBtn')?.addEventListener('click', () => { AudioEngine.playSfx('cancel', 0.8); cmd('dlss.cancel'); });
  $('obShaderBuildBtn')?.addEventListener('click', () => { AudioEngine.playSfx('decide', 0.8); cmd('shaders.buildCatalog'); });
  $('obShaderCancelBtn')?.addEventListener('click', () => { AudioEngine.playSfx('cancel', 0.8); cmd('shaders.cancelBuild'); });
}

function renderOnboardingLanguage() {
  const mods = state.mods;
  const inst = state.install;
  const isReady = isInstallReadyForOnboarding();
  const packs = mods?.installedPacks || [];
  const activeId = (mods?.activeResourcePack || '').toLowerCase();

  const hasPtBr = packs.some(p => p.id.toLowerCase() === 'pt-br');
  const hasPtBrJp = packs.some(p => p.id.toLowerCase() === 'pt-br-jp');

  const options = [
    {
      id: 'pt-br',
      title: 'Português · nomes ocidentais',
      desc: 'Os nomes do lançamento em inglês.',
      available: isReady && hasPtBr,
      active: activeId === 'pt-br',
      names: 'Pyra, Mythra, Malos, Morag, Elísio'
    },
    {
      id: 'pt-br-jp',
      title: 'Português · nomes japoneses',
      desc: 'Os nomes do roteiro japonês. Combina com as vozes em japonês.',
      available: isReady && hasPtBrJp,
      active: activeId === 'pt-br-jp',
      names: 'Homura, Hikari, Metsu, Meleph, Paraíso'
    },
    {
      id: '',
      title: 'Original do jogo',
      desc: 'Sem tradução em português.',
      available: isReady,
      active: !activeId,
      names: ''
    }
  ].filter(o => !o.id || o.available);

  $('obLangGrid').innerHTML = options.map(opt => `
    <button class="row pick" type="button" role="radio" aria-checked="${!!opt.active}" data-ob-pack="${esc(opt.id)}" ${opt.available ? '' : 'disabled'} data-f>
      <span class="radio"></span>
      <span class="pick-text"><strong>${esc(opt.title)}</strong><span class="say">${esc(opt.desc)}</span>${opt.names ? `<span class="say" data-raw>${esc(opt.names)}</span>` : ''}</span>
    </button>`).join('');

  $('obLangGrid').querySelectorAll('[data-ob-pack]').forEach(btn => {
    btn.addEventListener('click', () => {
      if (btn.disabled) return;
      cmd('mods.activate', { id: btn.dataset.obPack });
    });
  });

  const hasJpVoice = (inst?.addons || []).some(a => String(a.titleId || '').toLowerCase().endsWith('9063'));
  $('obVoiceBar').classList.toggle('hidden', !hasJpVoice);
  $('obVoiceBar').textContent = hasJpVoice ? 'As vozes em japonês estão instaladas. Troque em Sistema › Opções, dentro do jogo.' : '';
}

function renderOnboardingSaves() {
  const s = state.saves;
  const active = s?.activeMain;

  $('obActiveSaveCard').innerHTML = active?.isValid
    ? `<div class="row tall"><div><strong>${esc(active.landmarkName)}</strong><span class="say">${esc(saveLine(active))}</span></div><span class="value">Em uso</span></div>` : '';

  const found = (s?.emulatorSaves || []).map(c => [c.emulatorName, `${c.info.landmarkName}${c.info.regionName ? ' · ' + c.info.regionName : ''} · ${c.info.summaryLine}${c.hasTorna ? ' · +Torna' : ''}`, c.dirPath]);
  if (!found.length) for (const d of s?.detectedEmulatorDirs || []) found.push([detectEmulatorName(d), d, d]);
  $('obEmuList').innerHTML = found.length ? found.map(([name, say, dir]) => `
    <div class="row tall">
      <div><strong>${esc(name)}</strong><span class="say">${esc(say)}</span></div>
      <div class="opt-ctrl"><button class="btn" type="button" data-ob-import-emu="${esc(dir)}" data-f>Importar</button></div>
    </div>`).join('') : '<p class="empty">Nenhum save de emulador nas pastas de costume.</p>';

  const hasActive = !!active?.isValid;
  $('obEmuList').querySelectorAll('[data-ob-import-emu]').forEach(btn => {
    btn.addEventListener('click', () => {
      if (hasActive && !armed(btn)) return;
      cmd('saves.restore', { path: btn.dataset.obImportEmu });
    });
  });
}

function renderOnboardingControls() {
  const lockBtn = $('obPadLockBtn');
  if (lockBtn) {
    lockBtn.textContent = state.onboarding.padTestLock
      ? 'Parar o teste (Esc)'
      : 'Testar todos os botões';
  }
}

function updateGamepadTester(gp) {
  if (!state.onboarding.open || state.onboarding.pane !== 'controls') return;
  const title = $('obPadTitle');
  const sub = $('obPadSub');
  const readout = $('obPadReadout');
  if (!title || !readout) return;

  if (!gp) {
    title.textContent = 'Aguardando controle…';
    sub.textContent = 'Conecte e aperte qualquer botão';
    return;
  }

  const idLow = String(gp.id || '').toLowerCase();
  const isPs = idLow.includes('dualsense') || idLow.includes('dualshock') || idLow.includes('wireless controller') || idLow.includes('054c');
  const isSwitch = idLow.includes('pro controller') || idLow.includes('nintendo') || idLow.includes('057e');
  const family = isPs ? 'PlayStation / DualSense' : isSwitch ? 'Nintendo Switch Pro' : 'Xbox / XInput';

  title.textContent = family;
  sub.textContent = gp.id.length > 56 ? gp.id.slice(0, 56) + '…' : gp.id;

  // Adapt face labels dynamically for PlayStation vs Xbox/Nintendo
  const labels = isPs ? ['✕', '○', '□', '△'] : ['A', 'B', 'X', 'Y'];
  for (let i = 0; i < 4; i++) {
    const t = $(`gpLbl${i}`);
    if (t) t.textContent = labels[i];
  }

  const btnNames = isPs
    ? ['✕', '○', '□', '△', 'L1', 'R1', 'L2', 'R2', 'Create', 'Options', 'L3', 'R3', 'D-Pad ▲', 'D-Pad ▼', 'D-Pad ◀', 'D-Pad ▶']
    : ['A', 'B', 'X', 'Y', 'LB', 'RB', 'LT', 'RT', 'View', 'Menu', 'L3', 'R3', 'D-Pad ▲', 'D-Pad ▼', 'D-Pad ◀', 'D-Pad ▶'];

  const activeNames = [];
  document.querySelectorAll('#obPadSvg [data-gp-btn]').forEach(el => {
    const idx = Number(el.dataset.gpBtn);
    const b = gp.buttons[idx];
    const val = b ? (b.value ?? (b.pressed ? 1 : 0)) : 0;
    const on = !!(b?.pressed || val > 0.2);
    el.classList.toggle('active', on);
    if (on) {
      activeNames.push((idx === 6 || idx === 7) && val < 0.99
        ? `${btnNames[idx]} (${Math.round(val * 100)}%)`
        : btnNames[idx]);
    }
  });

  const lx = gp.axes[0] || 0, ly = gp.axes[1] || 0;
  const rx = gp.axes[2] || 0, ry = gp.axes[3] || 0;
  $('gpStickL')?.setAttribute('cx', (114 + lx * 11).toFixed(1));
  $('gpStickL')?.setAttribute('cy', (108 + ly * 11).toFixed(1));
  $('gpStickR')?.setAttribute('cx', (272 + rx * 11).toFixed(1));
  $('gpStickR')?.setAttribute('cy', (154 + ry * 11).toFixed(1));

  if (Math.hypot(lx, ly) > 0.25) activeNames.push(`L (${Math.round(Math.min(1, Math.hypot(lx, ly)) * 100)}%)`);
  if (Math.hypot(rx, ry) > 0.25) activeNames.push(`R (${Math.round(Math.min(1, Math.hypot(rx, ry)) * 100)}%)`);

  if (activeNames.length > 0) {
    readout.textContent = activeNames.join(' · ');
  } else {
    readout.textContent = state.onboarding.padTestLock
      ? 'Aperte os botões e mova os analógicos.'
      : 'Pronto. B e o direcional ainda navegam no launcher.';
  }
}

// ==================== Event Wiring (Silent & Responsive) ====================
$('winMin').addEventListener('click', () => post({ t: 'win', a: 'min' }));
$('winMax').addEventListener('click', () => post({ t: 'win', a: 'max' }));
$('winClose').addEventListener('click', () => post({ t: 'win', a: 'close' }));

$('helpBtn').addEventListener('click', () => Menu.open($('helpBtn'), [{ text: 'Controle e atalhos' }, { text: 'Guia inicial' }], i => openOnboarding(i ? 'install' : 'controls')));

// The first guide
$('obPrevBtn').addEventListener('click', () => moveOnboarding(-1));
$('obNextBtn').addEventListener('click', () => {
  if (state.onboarding.pane === obSteps().at(-1)) finishOnboarding();
  else moveOnboarding(1);
});
$('obSkipBtn').addEventListener('click', leaveOnboarding);

$('obShowNupInstallerBtn')?.addEventListener('click', () => {
  state.onboarding.forceNupView = true;
  renderOnboardingInstall();
});
$('obBackToReadyBtn')?.addEventListener('click', () => {
  state.onboarding.forceNupView = false;
  renderOnboardingInstall();
});
$('obPickNupBtn')?.addEventListener('click', () => cmd('setup.pickNup'));
$('obStartInstallBtn')?.addEventListener('click', () => {
  const pre = state.setup?.preflight;
  if (!pre?.nup?.nupPath) return;
  AudioEngine.playSfx('decide', 0.85);
  const forceAot = $('obForceAot')?.checked ?? false;
  cmd('setup.start', {
    nupPath: pre.nup.nupPath,
    targetDir: pre.targetInstallDir,
    forceRecompileAot: forceAot
  });
});
$('obCancelInstallBtn')?.addEventListener('click', () => { AudioEngine.playSfx('cancel', 0.8); cmd('setup.cancel'); });
$('obReadyPickFolderBtn')?.addEventListener('click', () => cmd('system.pickInstall'));
$('obPickExistingFolderBtn')?.addEventListener('click', () => cmd('system.pickInstall'));
$('obImportFileBtn')?.addEventListener('click', () => cmd('saves.import.pickFile'));
$('obPadLockBtn')?.addEventListener('click', () => {
  state.onboarding.padTestLock = !state.onboarding.padTestLock;
  renderOnboardingControls();
});

// The lit plate of the first screen follows the pointer and the controller
const light = el => { const li = el?.closest?.('.plates li'); if (li) [...li.parentElement.children].forEach(x => x.classList.toggle('on', x === li)); };
document.querySelectorAll('.plates').forEach(ul => { light(ul.querySelector('.hex')); ul.addEventListener('pointerover', e => light(e.target)); });
document.querySelector('[data-shelf]').addEventListener('click', () => window.libraryBack?.());

document.querySelectorAll('[data-nav]').forEach(el => {
  el.addEventListener('click', () => goScreen(el.dataset.nav));
});

// The effects of the game being compiled: the button says it, and there is a way around it
window.renderPreparing = p => {
  state.preparing = p;
  $('prepareLine').hidden = !p;
  if (p) {
    $('preparePct').textContent = p.percent + '%';
    const say = p.play ? 'O jogo abre quando terminar' : 'Preparando os efeitos do jogo';
    if ($('prepareSay').textContent !== say) $('prepareSay').textContent = say;
  }
  const label = document.querySelector('#playBtn .play-btn-label');
  if (label && state.install) label.textContent = p?.play ? 'Preparando' : state.install.isReadyToPlay ? 'Jogar' : 'Instalar';
};
$('prepareSkipBtn').addEventListener('click', () => { AudioEngine.playSfx('play', 0.95); cmd('prepare.skip'); });

$('playBtn').addEventListener('click', () => {
  if (state.install && !state.install.isReadyToPlay) {
    AudioEngine.playSfx('open', 0.8);
    state.onboarding.forceNupView = true;
    openOnboarding('install');
    return;
  }
  AudioEngine.playSfx('play', 0.95);
  cmd('play');
});

$('profileChip').addEventListener('click', () => { goScreen('settings'); goSettingsSubtab('video'); });

$('focusGameBtn').addEventListener('click', () => cmd('game.focus'));
$('openSettingsWhilePlaying')?.addEventListener('click', () => goScreen('settings'));

$('musicBtn').addEventListener('click', () => cmd('music.toggle'));

// Saves buttons
$('savesOpenActive').addEventListener('click', () => cmd('open.folder', { what: 'saves' }));
$('importSaveFileBtn').addEventListener('click', () => cmd('saves.import.pickFile'));
$('exportSaveBtn').addEventListener('click', () => cmd('saves.export'));

// Mods buttons
$('modsOpenLoc').addEventListener('click', () => cmd('open.folder', { what: 'localization' }));
$('installModZipBtn').addEventListener('click', () => cmd('mods.install.pickZip'));
$('unburgerDownloadBtn')?.addEventListener('click', () => { AudioEngine.playSfx('decide', 0.8); cmd('mods.unburger.download'); });
$('unburgerCancelBtn')?.addEventListener('click', () => { AudioEngine.playSfx('cancel', 0.8); cmd('mods.unburger.cancel'); });
$('unburgerRepoBtn')?.addEventListener('click', () => { AudioEngine.playSfx('open', 0.75); cmd('mods.unburger.openRepo'); });

// Settings subtabs & controls
document.querySelectorAll('[data-stab]').forEach(b => {
  b.addEventListener('click', () => goSettingsSubtab(b.dataset.stab));
});

$('cfgArt').addEventListener('change', e => cmd('theme.set', { accent: e.target.value }));
$('cfgSound').addEventListener('change', e => { cmd('sound.set', { level: e.target.value }); setTimeout(() => AudioEngine.playSfx('cursor', 0.85), 60); });
$('cfgTrack').addEventListener('change', e => {
  const on = state.config.musicEnabled && state.config.soundLevel !== 'off';
  if (e.target.value) cmd('music.track', { id: e.target.value });
  if (!!e.target.value !== on) cmd('music.toggle');
});

// Every setting is kept as soon as it changes, and only the one that changed is sent: what was set inside the game stays.
function keep(ini, launcher) {
  AudioEngine.playSfx('cursor', 0.75);
  cmd('settings.save', { ini, launcher });
}
const INI_CONTROLS = {
  iniWindowMode: 'Display.window_mode', iniOutputRes: 'Display.output_resolution', iniLanguage: 'Display.language', iniDocked: 'Display.docked',
  iniUpscale: 'Graphics.upscale', iniDlssPreset: 'Graphics.dlss_preset', iniResolution: 'Graphics.resolution', iniAnisotropy: 'Graphics.anisotropy',
  iniSharpness: 'Graphics.upscale_sharpness', iniMipBias: 'Graphics.upscale_mip_bias', iniShadows: 'Graphics.shadows', iniVsync: 'Graphics.vsync',
  iniTonemap: 'Graphics.tonemap', iniBloomMode: 'Graphics.bloom_mode', iniContactShadows: 'Graphics.contact_shadows', iniSunShafts: 'Graphics.sun_shafts',
  iniShowFps: 'Performance.show_fps', iniPrompts: 'Input.controller_prompts', iniAmiibo: 'Input.amiibo', iniDiscord: 'Network.discord_presence', iniMuteUnfocused: 'Display.mute_unfocused'
};
for (const [id, key] of Object.entries(INI_CONTROLS))
  $(id).addEventListener('change', e => keep({ [key]: e.target.type === 'checkbox' ? (e.target.checked ? '1' : '0') : e.target.value }));
$('cfgPreset').addEventListener('change', e => cmd('preset.set', { id: e.target.value }));
$('cfgCustomFps').addEventListener('change', e => keep(undefined, { customXc2Fps: parseInt(e.target.value, 10) }));
$('cfgXc2Distance').addEventListener('change', e => keep(undefined, { xc2Distance: e.target.value }));
$('cfgOnLaunch').addEventListener('change', e => keep(undefined, { minimizeOnLaunch: e.target.value === 'min', closeAfterLaunch: e.target.value === 'close' }));
$('cfgAutoCheckUpdates').addEventListener('change', e => keep(undefined, { autoCheckUpdates: e.target.checked }));

function fillLanguages() {
  for (const id of ['cfgLanguage', 'obLanguage']) {
    const el = $(id);
    if (!el.options.length)
      el.innerHTML = `<option value="auto">Automático</option>` + I18N.languages.map(([k, name]) => `<option value="${k}">${name}</option>`).join('');
    setSelect(id, state.config?.language || 'auto');
  }
}
for (const id of ['cfgLanguage', 'obLanguage'])
  $(id).addEventListener('change', e => { AudioEngine.playSfx('decide', 0.8); cmd('language.set', { id: e.target.value }); });

$('resetSettingsBtn').addEventListener('click', e => { if (armed(e.currentTarget)) { AudioEngine.playSfx('decide', 0.8); cmd('settings.resetRecommended'); } });
$('buildShaderCatalogBtn')?.addEventListener('click', () => { AudioEngine.playSfx('decide', 0.8); cmd(state.install?.shaderCatalogCount > 0 ? 'shaders.rebuild' : 'shaders.buildCatalog'); });
$('cancelShaderCatalogBtn')?.addEventListener('click', () => { AudioEngine.playSfx('cancel', 0.8); cmd('shaders.cancelBuild'); });
$('dlssDownloadBtn')?.addEventListener('click', () => { AudioEngine.playSfx('decide', 0.8); cmd('dlss.download'); });
$('dlssPickLocalBtn')?.addEventListener('click', () => { AudioEngine.playSfx('open', 0.75); cmd('dlss.pickLocal'); });
$('dlssCancelBtn')?.addEventListener('click', () => { AudioEngine.playSfx('cancel', 0.8); cmd('dlss.cancel'); });
$('createDesktopShortcutBtn').addEventListener('click', () => { AudioEngine.playSfx('decide', 0.8); cmd('shortcut.desktop'); });

// System controls (inside Settings -> Sistema)
$('topbarUpdateBtn')?.addEventListener('click', () => {
  AudioEngine.playSfx('open', 0.8);
  goScreen('settings');
  goSettingsSubtab('system');
});
$('updateCheckBtn')?.addEventListener('click', () => { AudioEngine.playSfx('cursor', 0.8); cmd('update.check'); });
$('updateApplyBtn')?.addEventListener('click', () => { AudioEngine.playSfx('decide', 0.85); cmd('update.apply'); });
$('updateCancelBtn')?.addEventListener('click', () => { AudioEngine.playSfx('cancel', 0.8); cmd('update.cancel'); });
$('aotRecompileBtn')?.addEventListener('click', () => { AudioEngine.playSfx('decide', 0.85); cmd('aot.recompile'); });
$('sysOpenInstallBtn').addEventListener('click', () => cmd('open.folder', { what: 'install' }));
$('setupFromNupBtn').addEventListener('click', () => { state.onboarding.forceNupView = true; openOnboarding('install'); });
$('setupCancelBtn')?.addEventListener('click', () => { AudioEngine.playSfx('cancel', 0.8); cmd('setup.cancel'); });

$('sysExportDiagBtn')?.addEventListener('click', () => { AudioEngine.playSfx('open', 0.75); cmd('system.exportDiagnostics'); });

$('sysCopyReportBtn').addEventListener('click', async () => {
  const report = [
    '=== Xenoblade Chronicles 2 PC Edition — Diagnóstico ===',
    `Instalação: ${state.install?.installDir} (${state.install?.modeLabel}) | v${state.updater?.currentVersion} | ${I18N.lang}`,
    `Exe SHA-256: ${state.install?.exeShortHash} | AOT SHA-256: ${state.install?.aotShortHash}`,
    `GPU: ${state.hardware?.gpuName} (${state.hardware?.gpuVramGb} GB) | Monitor: ${state.hardware?.screenWidth}x${state.hardware?.screenHeight}@${state.hardware?.monitorRefreshHz}Hz`,
    `Disco: C:${state.hardware?.freeCDriveGb} GiB | ${state.hardware?.installDriveLetter} ${state.hardware?.freeInstallDriveGb} GiB`,
    `Perfil: ${state.launchPlan?.profileSummary}`,
    `Save: ${state.saves?.activeMain?.landmarkName} (${state.saves?.activeMain?.summaryLine})`
  ].join('\n');
  try {
    await navigator.clipboard.writeText(report);
    showToast('Diagnóstico copiado.');
  } catch {
    showToast('Não foi possível copiar o diagnóstico.', true);
  }
});

document.querySelectorAll('[data-log]').forEach(btn => {
  btn.addEventListener('click', () => {
    state.logTab = btn.dataset.log;
    document.querySelectorAll('[data-log]').forEach(b => b.classList.toggle('on', b.dataset.log === state.logTab));
    renderLogs();
  });
});

// ==================== Drag & Drop ====================
let dragDepth = 0;
window.addEventListener('dragenter', (e) => {
  e.preventDefault();
  dragDepth++;
  if (state.onboarding.open && state.onboarding.pane === 'install') {
    $('dropTitle').textContent = 'Solte para instalar';
    $('dropDesc').textContent = 'Arquivo .nup da Switch 2 Edition 3.0.1';
  } else if (state.onboarding.open && state.onboarding.pane === 'saves') {
    $('dropTitle').textContent = 'Solte para importar';
    $('dropDesc').textContent = 'Arquivo bf2savefile.sav';
  } else {
    $('dropTitle').textContent = 'Solte para importar';
    $('dropDesc').textContent = 'Save .sav, mod .zip ou jogo .nup';
  }
  $('dropOverlay').classList.add('on');
});
window.addEventListener('dragover', (e) => e.preventDefault());
window.addEventListener('dragleave', () => {
  dragDepth = Math.max(0, dragDepth - 1);
  if (dragDepth === 0) $('dropOverlay').classList.remove('on');
});
window.addEventListener('drop', (e) => {
  e.preventDefault();
  dragDepth = 0;
  $('dropOverlay').classList.remove('on');
  if (e.dataTransfer?.files?.length && window.chrome?.webview?.postMessageWithAdditionalObjects) {
    window.chrome.webview.postMessageWithAdditionalObjects(
      JSON.stringify({ t: 'drop', context: state.onboarding.open ? 'onboarding' : state.screen }),
      [...e.dataTransfer.files]
    );
  }
});

// ==================== Keyboard & Gamepad Spatial Navigation ====================
// A switch is a hidden checkbox: what counts on screen is the switch itself
const box = el => (el.closest('.switch') || el).getBoundingClientRect();
function visibleFocusables() {
  let list;
  if (state.onboarding.open) {
    list = [...document.querySelectorAll('#obStepper [data-f], .ob-pane.on [data-f], .page-foot [data-f]')];
  } else {
    const activeScreen = document.querySelector('.screen.active');
    if (!activeScreen) return [];
    list = [
      ...document.querySelectorAll('#topbar [data-f]'),
      ...activeScreen.querySelectorAll('[data-f]')
    ];
  }
  return list.filter(el => !el.disabled && el.tagName !== 'SELECT' && el.offsetParent !== null && box(el).width > 0);
}

function clearFocus() {
  if (state.focusedEl) state.focusedEl.classList.remove('kbd-focus');
  state.focusedEl = null;
}

function setFocus(el) {
  clearFocus();
  if (!el) return;
  state.focusedEl = el;
  el.classList.add('kbd-focus');
  (el.closest('.row') || el).scrollIntoView({ block: 'nearest', behavior: 'smooth' });
  guide(el);
  light(el);
}

function moveFocus(dir) {
  if (Menu.isOpen()) { if (dir === 'up' || dir === 'down') Menu.step(dir === 'up' ? -1 : 1); return; }
  if ((dir === 'left' || dir === 'right') && XCSelect.stepAt(state.focusedEl, dir === 'left' ? -1 : 1)) return;
  const items = visibleFocusables();
  if (items.length === 0) return;
  if (!state.focusedEl || !items.includes(state.focusedEl)) {
    const preferred = state.onboarding.open
        ? $('obNextBtn')
        : (document.querySelector('.screen.active #playBtn') || items[0]);
    setFocus(preferred && items.includes(preferred) ? preferred : items[0]);
    return;
  }
  const cur = box(state.focusedEl);
  const cx = cur.left + cur.width / 2;
  const cy = cur.top + cur.height / 2;

  let best = null, bestScore = Infinity;
  for (const el of items) {
    if (el === state.focusedEl) continue;
    const r = box(el);
    const dx = (r.left + r.width / 2) - cx;
    const dy = (r.top + r.height / 2) - cy;
    let primary = 0, perp = 0;
    if (dir === 'right') { if (dx <= 10) continue; primary = dx; perp = Math.abs(dy); }
    if (dir === 'left')  { if (dx >= -10) continue; primary = -dx; perp = Math.abs(dy); }
    if (dir === 'down')  { if (dy <= 10) continue; primary = dy; perp = Math.abs(dx); }
    if (dir === 'up')    { if (dy >= -10) continue; primary = -dy; perp = Math.abs(dx); }
    // What is on the same line, or in the same column, comes before anything nearer in a diagonal
    const level = dir === 'up' || dir === 'down' ? r.left < cur.right && r.right > cur.left : r.top < cur.bottom && r.bottom > cur.top;
    const score = primary + perp * 2.4 + (level ? 0 : 5000);
    if (score < bestScore) { bestScore = score; best = el; }
  }
  if (dir === 'left' && state.focusedEl.closest('#settingsBody') && !(bestScore < 5000 && $('settingsBody').contains(best))) best = document.querySelector('[data-stab].on');
  if (best) {
    setFocus(best);
    AudioEngine.playSfx('cursor', 0.55);
  }
}

// One step back: from a setting to its section, from a page to the first screen, from there to the collection
function stepBack() {
  const inside = state.screen === 'settings' && state.focusedEl?.closest('#settingsBody');
  if (inside) { setFocus(document.querySelector('[data-stab].on')); return; }
  if (state.screen === 'home') { window.libraryBack?.(); return; }
  const from = state.screen;
  goScreen(state.playing.running ? 'playing' : 'home');
  if (state.gamepadMode) setFocus(document.querySelector(`#homeList [data-nav="${from}"]`) || $('playBtn'));
}
const navOrder = ['home', 'saves', 'mods', 'settings'];
function cycleNav(delta) {
  if (state.onboarding.open) {
    moveOnboarding(delta);
    return;
  }
  if (state.playing.running) return;
  const idx = navOrder.indexOf(state.screen);
  const next = navOrder[(idx + delta + navOrder.length) % navOrder.length];
  goScreen(next);
}

window.addEventListener('focus', () => { state.windowFocused = true; });
window.addEventListener('blur', () => { state.windowFocused = false; clearFocus(); });
window.addEventListener('mousedown', () => { clearFocus(); state.gamepadMode = false; $('inputHint').hidden = true; });
window.addEventListener('keydown', (e) => {
  if (document.body.classList.contains('tr-open') || !state.windowFocused || document.hidden) return;
  if (e.key === 'Escape') {
    if (state.onboarding.open) {
      if (state.onboarding.padTestLock) {
        state.onboarding.padTestLock = false;
        renderOnboardingControls();
        return;
      }
      leaveOnboarding();
      return;
    }
  }
  if (document.activeElement && document.activeElement.matches('input[type=text]')) {
    if (e.key === 'Escape') document.activeElement.blur();
    return;
  }
  if (e.key === 'ArrowRight') { e.preventDefault(); moveFocus('right'); }
  else if (e.key === 'ArrowLeft') { e.preventDefault(); moveFocus('left'); }
  else if (e.key === 'ArrowDown') { e.preventDefault(); moveFocus('down'); }
  else if (e.key === 'ArrowUp') { e.preventDefault(); moveFocus('up'); }
  else if (e.key === 'Enter' && state.focusedEl) { e.preventDefault(); if(!e.repeat) state.focusedEl.click(); }
  else if (e.key === 'Escape') stepBack();
});

// Shared helpers: bilingual release-note markdown formatter + dynamic controller button glyphs
window.formatReleaseNotes = function formatReleaseNotes(raw) {
  let text = String(raw || '').replace(/\r\n/g, '\n').trim();
  if (!text) return '<p>' + esc(I18N.t('Sem notas para esta versão.')) + '</p>';
  const parts = text.split(/\n[ \t]*---+[ \t]*\n/);
  if (parts.length >= 2) text = (I18N.lang === 'pt' ? parts[0] : parts[1]).trim();
  const inline = s => esc(s)
    .replace(/\*\*([^*]+)\*\*/g, '<strong>$1</strong>')
    .replace(/`([^`]+)`/g, '<code>$1</code>');
  const out = [];
  let inList = false;
  const closeList = () => { if (inList) { out.push('</ul>'); inList = false; } };
  for (const line of text.split('\n')) {
    const t = line.trim();
    if (!t) { closeList(); continue; }
    const h = t.match(/^#{1,3}\s+(.*)$/);
    if (h) { closeList(); out.push('<h4>' + inline(h[1]) + '</h4>'); continue; }
    const li = t.match(/^[-*]\s+(.*)$/);
    if (li) { if (!inList) { out.push('<ul>'); inList = true; } out.push('<li>' + inline(li[1]) + '</li>'); continue; }
    closeList();
    out.push('<p>' + inline(t) + '</p>');
  }
  closeList();
  return out.join('');
};

window.padStyle = function padStyle(gp, override) {
  if (override === 'switch' || override === 'playstation' || override === 'xbox') return override;
  const id = (gp?.id || '').toLowerCase().trim();
  if (/054c|sony|dualsense|dualshock|playstation/.test(id) || /^wireless controller(\s*\(|$)/.test(id)) return 'playstation';
  if (/057e|nintendo|pro controller|joy-con|switch/.test(id)) return 'switch';
  return 'xbox';
};

window.padGlyphs = function padGlyphs(gp, override) {
  const s = window.padStyle(gp, override);
  if (s === 'playstation') return { a: '✕', b: '○', y: '△', lb: 'L1', rb: 'R1' };
  if (s === 'switch') return { a: 'A', b: 'B', y: 'Y', lb: 'L', rb: 'R' };
  return { a: 'A', b: 'B', y: 'Y', lb: 'LB', rb: 'RB' };
};

// Gamepad polling loop (XInput / DualSense / Switch Pro)
// Strictly paused whenever the launcher loses Win32/DOM focus, is hidden, or the game is running.
(function initGamepadLoop() {
  if (window.launcherPreview) return;
  const prev = {};
  let armedPad = null;
  let lastHintStyle = '';
  window.addEventListener('blur', () => { armedPad = null; resetPrev(); });
  let lastAxisTs = 0;

  function resetPrev() {
    for (const k of Object.keys(prev)) delete prev[k];
  }

  function syncInputHint(gp) {
    if (!state.gamepadMode) return;
    const style = window.padStyle(gp, state.ini?.['Input.controller_prompts']);
    const hint = $('inputHint');
    if (style === lastHintStyle && !hint.hidden) return;
    lastHintStyle = style;
    const g = window.padGlyphs(gp, state.ini?.['Input.controller_prompts']);
    hint.innerHTML = `<span><kbd>${g.a}</kbd> ${esc(I18N.t('Confirmar'))}</span><span><kbd>${g.b}</kbd> ${esc(I18N.t('Voltar'))}</span><span><kbd>${g.lb}</kbd><kbd>${g.rb}</kbd> ${esc(I18N.t('Abas'))}</span>`;
    hint.hidden = false;
  }

  function poll() {
    const gameRunning = !!state.playing?.running || !!document.querySelector('#trilogy.in-game:not([hidden])');
    const canReadGamepad = state.windowFocused && document.hasFocus() && !document.hidden && !gameRunning;
    if (!canReadGamepad) {
      armedPad = null;
      resetPrev();
      requestAnimationFrame(poll);
      return;
    }

    const pads = navigator.getGamepads ? navigator.getGamepads() : [];
    const gp = pads && [...pads].find(p => p && p.connected);
    // On connection or refocus, require a neutral sample before accepting any button.
    if (!gp) armedPad = null;
    if (gp && armedPad !== gp.index) {
      resetPrev();
      if (!gp.buttons.some(b=>b.pressed) && Math.abs(gp.axes[0]||0)<.5 && Math.abs(gp.axes[1]||0)<.5)
        armedPad=gp.index;
      requestAnimationFrame(poll);
      return;
    }

    if (document.body.classList.contains('tr-open')) {
      window.libraryPad?.(gp);
      resetPrev();
      requestAnimationFrame(poll);
      return;
    }
    if (window.libraryRelease?.(gp)) { requestAnimationFrame(poll); return; }
    if (state.onboarding.open && state.onboarding.pane === 'controls') {
      updateGamepadTester(gp || null);
    }

    if (gp) {
      const anyActive = gp.buttons.some(b => b.pressed) || Math.abs(gp.axes[0] || 0) > 0.55 || Math.abs(gp.axes[1] || 0) > 0.55;
      if (anyActive && !state.gamepadMode) {
        state.gamepadMode = true;
        lastHintStyle = '';
      }
      syncInputHint(gp);

      if (state.onboarding.open && state.onboarding.pane === 'controls' && state.onboarding.padTestLock) {
        requestAnimationFrame(poll);
        return;
      }

      const btn = (i) => gp.buttons[i]?.pressed;
      const edge = (k, on) => { const hit = on && !prev[k]; prev[k] = !!on; return hit; };

      const now = performance.now();
      const ax = gp.axes[0] || 0, ay = gp.axes[1] || 0;
      if (edge('up', btn(12)) || (ay < -0.6 && now - lastAxisTs > 210)) { lastAxisTs = now; moveFocus('up'); }
      if (edge('down', btn(13)) || (ay > 0.6 && now - lastAxisTs > 210)) { lastAxisTs = now; moveFocus('down'); }
      if (edge('left', btn(14)) || (ax < -0.6 && now - lastAxisTs > 210)) { lastAxisTs = now; moveFocus('left'); }
      if (edge('right', btn(15)) || (ax > 0.6 && now - lastAxisTs > 210)) { lastAxisTs = now; moveFocus('right'); }
      if (edge('lb', btn(4))) cycleNav(-1);
      if (edge('rb', btn(5))) cycleNav(1);
      if (edge('a', btn(0))) {
        if (Menu.isOpen()) Menu.choose();
        else if (state.focusedEl) state.focusedEl.click();
        else moveFocus('down');
      }
      if (edge('b', btn(1))) {
        if (Menu.isOpen()) Menu.close();
        else if (state.onboarding.open) {
          if (obSteps().indexOf(state.onboarding.pane) > 0) moveOnboarding(-1);
          else leaveOnboarding();
        } else stepBack();
      }
    }
    requestAnimationFrame(poll);
  }
  requestAnimationFrame(poll);
})();

// ==================== Host Message Receiver ====================
if (window.chrome && window.chrome.webview) {
  window.chrome.webview.addEventListener('message', (ev) => {
    let m;
    try { m = typeof ev.data === 'string' ? JSON.parse(ev.data) : ev.data; }
    catch { return; }
    if (!m) return;

    if (m.t === 'state') {
      const prevRomfs = lastMediaRomfs;
      for (const k of ['config', 'install', 'hardware', 'recommendation', 'presets', 'launchPlan', 'bgmTracks', 'saves', 'mods', 'ini', 'steam', 'setup', 'dlss', 'unburger', 'shaderBuild', 'updater', 'playing', 'logs']) {
        if (m[k] !== undefined) state[k] = m[k];
      }
      if (m.playing?.running) {
        closeOnboarding(false);
        if (state.screen !== 'playing' && state.screen !== 'settings') goScreen('playing');
      }
      renderAll();

      const nowRomfs = !!state.install?.hasRomfs;
      if (nowRomfs && !prevRomfs) {
        lastMediaRomfs = true;
        refreshRuntimeMedia();
      } else if (!nowRomfs) {
        lastMediaRomfs = false;
      }

      if (!document.body.classList.contains('tr-open') && !state.onboarding.autoOpenedOnce && !state.onboarding.open && state.config && state.install && !state.playing.running) {
        state.onboarding.autoOpenedOnce = true;
        if (!state.config.onboardingCompleted || !state.install.isReadyToPlay) {
          openOnboarding('install');
        }
      }
    } else if (m.t === 'setupProgress') {
      state.setupProgress = m;
      renderSetup();
      if (state.onboarding.open) renderOnboardingInstall();
      if (m.isDone && !m.isError) refreshRuntimeMedia();
    } else if (m.t === 'dlssProgress') {
      state.dlssProgress = m;
      if (m.isDone) state.dlss = { running: false };
      renderDlssAndShaderControls(state.install, state.hardware);
      if (state.onboarding.open && state.onboarding.pane === 'graphics') renderOnboardingOptCards(state.hardware, state.install);
    } else if (m.t === 'unburgerProgress') {
      state.unburgerProgress = m;
      if (m.isDone) state.unburger = { running: false };
      renderUnburgerControls();
    } else if (m.t === 'shaderProgress') {
      state.shaderProgress = m;
      if (m.isDone) state.shaderBuild = { running: false };
      renderDlssAndShaderControls(state.install, state.hardware);
      if (state.onboarding.open && state.onboarding.pane === 'graphics') renderOnboardingOptCards(state.hardware, state.install);
    } else if (m.t === 'updateProgress') {
      state.updateProgress = m;
      if (m.isDone && state.updater) state.updater.applying = false;
      renderUpdater();
    } else if (m.t === 'focus') {
      state.windowFocused = !!m.on;
      if (!state.windowFocused) clearFocus();
    } else if (m.t === 'go' && m.s) {
      goScreen(m.s);
    } else if (m.t === 'lang') {
      I18N.use(m.lang, m.dict);
      renderAll();
    } else if (m.t === 'toast') {
      showToast(m.text, m.error, m.sfx || null);
    } else if (m.t === 'max') {
      $('maxIcon').setAttribute('href', m.on ? '#i-restore' : '#i-max');
      $('winMax').title = m.on ? 'Restaurar' : 'Maximizar';
      $('winMax').setAttribute('aria-label', $('winMax').title);
    }
  });
}

// Signal host that the page is ready
// Collection opens first. XC2 starts its own setup and audio only when selected.

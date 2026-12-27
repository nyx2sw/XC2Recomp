'use strict';

const { app, BrowserWindow, dialog, ipcMain, protocol, screen, session, shell } = require('electron');
const fs = require('node:fs');
const { createInterface } = require('node:readline');
const path = require('node:path');

const scheme = 'xc2-app';
const origin = scheme + '://app.xc2';
const dev = process.env.XC2_CHROMIUM_DEV === '1';
const shots = process.env.XC2_LAUNCHER_SHOT ?? '';
const qa = shots.trim() !== '';
protocol.registerSchemesAsPrivileged([{
  scheme,
  privileges: { standard: true, secure: true, supportFetchAPI: true, stream: true }
}]);
app.setPath('userData', process.env.XC2_CHROMIUM_PROFILE);
app.commandLine.appendSwitch('autoplay-policy', 'no-user-gesture-required');

let window;
let nextRequest = 0;
let pageReady = false, shooting = false;
let early = [];
const falls = [];
const requests = new Map();
const send = payload => process.stdout.write(JSON.stringify(payload) + '\n');
const log = text => send({ type: 'log', text });

// Messages wait for the page to say it is there: before that nobody hears them
function post(text) {
  if (!window || window.isDestroyed()) return;
  if (pageReady) window.webContents.send('xc2:post', text);
  else if (early.length < 200) early.push(text);
}
const tell = value => post(JSON.stringify(value));

function openExternal(url) {
  if (/^https?:\/\//i.test(url)) void shell.openExternal(url).catch(error => log('link: ' + error.message));
}

function requestContent(request) {
  const url = new URL(request.url);
  if (url.hostname !== 'app.xc2' || request.method !== 'GET')
    return new Response(null, { status: 404 });
  return new Promise(resolve => {
    const id = ++nextRequest;
    const timeout = setTimeout(() => {
      requests.delete(id);
      resolve(new Response(null, { status: 504 }));
    }, 10000);
    requests.set(id, ({ data, mime }) => {
      clearTimeout(timeout);
      if (data === null) {
        resolve(new Response(null, { status: 404 }));
        return;
      }
      resolve(new Response(Buffer.from(data, 'base64'), {
        headers: {
          'Content-Type': mime,
          'Content-Security-Policy': "default-src 'self'; style-src 'self' 'unsafe-inline'; img-src 'self' data: blob:; media-src 'self' data: blob:; connect-src 'self' data: blob:",
          'Cache-Control': 'no-store'
        }
      }));
    });
    send({ type: 'content', id, path: url.pathname });
  });
}

function handleWindow(action) {
  if (!window || window.isDestroyed()) return;
  if (action === 'minimize') window.minimize();
  if (action === 'toggleMaximize') window.isMaximized() ? window.unmaximize() : window.maximize();
  if (action === 'activate') { window.restore(); window.show(); window.focus(); }
  if (action === 'close') window.close();
}

async function pick(message) {
  const { id, title, folder, filterName, filterSpec } = message;
  try {
    const options = { title, properties: [folder ? 'openDirectory' : 'openFile'] };
    if (!folder) {
      const extensions = filterSpec.split(';').map(spec => spec.split('.').pop()).filter(Boolean);
      if (extensions.length) options.filters = [{ name: filterName, extensions }];
    }
    const result = await dialog.showOpenDialog(window, options);
    send({ type: 'dialog', id, selected: result.canceled ? null : result.filePaths[0] ?? null });
  } catch (error) {
    console.error(error.message);
    send({ type: 'dialog', id, selected: null });
  }
}

// Pictures for checking the screens: XC2_LAUNCHER_SHOT="file|milliseconds|script;..." , as on Windows
async function takeShots() {
  try {
    for (const part of shots.split(';').filter(Boolean)) {
      const [file, wait, script] = part.split('|');
      if (script?.trim()) await window.webContents.executeJavaScript(script).then(said => { if (typeof said === 'string') log('shot: ' + said); }, error => log('shot script: ' + error.message));
      await new Promise(done => setTimeout(done, Number(wait) || 1400));
      const picture = await window.capturePage();
      fs.mkdirSync(path.dirname(path.resolve(file.trim())), { recursive: true });
      fs.writeFileSync(file.trim(), picture.toPNG());
      log('shot captured: ' + file.trim());
    }
  } catch (error) { log('shot error: ' + error.message); }
  window.close();
}

const input = createInterface({ input: process.stdin, terminal: false });
input.on('line', line => {
  try {
    const message = JSON.parse(line);
    switch (message.type) {
      case 'content': {
        const reply = requests.get(message.id);
        requests.delete(message.id);
        if (reply) reply(message);
        break;
      }
      case 'post':
        post(message.message);
        break;
      case 'window':
        handleWindow(message.action);
        break;
      case 'dialog':
        void pick(message);
        break;
    }
  } catch (error) { console.error(error.message); }
});
input.on('close', () => app.quit());
app.on('window-all-closed', () => app.quit());

app.whenReady().then(() => {
  protocol.handle(scheme, requestContent);
  session.defaultSession.setPermissionRequestHandler((_contents, _permission, callback) => callback(false));
  const { width, height } = screen.getPrimaryDisplay().workAreaSize;
  const scale = Math.min(1, width * 0.92 / 1280, height * 0.92 / 800);
  window = new BrowserWindow({
    width: Math.floor(scale * 1280),
    height: Math.floor(scale * 800),
    frame: false,
    resizable: false,
    maximizable: true,
    show: !qa,
    title: 'Xenoblade PC Edition',
    backgroundColor: '#05060f',
    webPreferences: {
      preload: path.join(__dirname, 'preload.cjs'),
      contextIsolation: true,
      sandbox: true,
      nodeIntegration: false,
      ...(qa ? { offscreen: true, backgroundThrottling: false } : {}), // pictures are taken without a window on the screen, and the page has to go on moving
      devTools: dev
    }
  });
  window.webContents.setWindowOpenHandler(({ url }) => { openExternal(url); return { action: 'deny' }; });
  window.webContents.on('will-navigate', event => {
    if (event.url.startsWith(origin + '/ui/')) { pageReady = false; return; } // the page starting over, to take the pictures that arrived
    event.preventDefault();
    openExternal(event.url);
  });
  window.on('maximize', () => tell({ t: 'max', on: true }));
  window.on('unmaximize', () => tell({ t: 'max', on: false }));
  window.on('focus', () => tell({ t: 'focus', on: true }));
  window.on('blur', () => tell({ t: 'focus', on: false }));
  // The page fell: put it back instead of leaving a dead window, unless it keeps falling
  window.webContents.on('render-process-gone', (_event, details) => {
    log('page failed: ' + details.reason);
    const now = Date.now();
    while (falls.length && now - falls[0] > 60000) falls.shift();
    falls.push(now);
    pageReady = false;
    if (falls.length <= 3) window.webContents.reload(); else log('page: gave up putting it back');
  });
  ipcMain.on('xc2:message', (event, payload) => {
    if (event.sender !== window.webContents || !event.senderFrame?.url.startsWith(origin + '/ui/'))
      return;
    if (!payload || typeof payload.message !== 'string' || payload.message.length > 65536)
      return;
    if (!pageReady && /"t":"(ready|collection)"/.test(payload.message)) {
      pageReady = true;
      for (const text of early) window.webContents.send('xc2:post', text);
      early = [];
      if (qa && !shooting) { shooting = true; void takeShots(); }
    }
    const paths = Array.isArray(payload.paths) ? payload.paths.filter(p => typeof p === 'string' && path.isAbsolute(p)).slice(0, 16) : [];
    send({ type: 'message', message: payload.message, paths });
  });
  const initial = process.env.XC2_LAUNCHER_START ?? '';
  window.loadURL(origin + '/ui/index.html' + initial).catch(error => { console.error(error); app.exit(2); });
}).catch(error => { console.error(error); app.exit(1); });
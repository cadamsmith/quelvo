// Renders public/og.png, the 1200x630 link-preview image, from the real replay numbers in src/data/report.ts.
// Run `npm run og` after report.ts changes; test/og-image.test.ts fails until you do. Needs Google Chrome installed
// (CHROME=/path/to/chrome to point at another one). The numbers the image shows are written to
// scripts/og-image.json so the test can compare them without reading pixels.
import { spawn } from 'node:child_process';
import { mkdtempSync, writeFileSync, rmSync } from 'node:fs';
import { tmpdir } from 'node:os';
import { join } from 'node:path';
import { pathToFileURL } from 'node:url';
import { report } from '../src/data/report.ts';

const root = join(import.meta.dirname, '..');
const font = (pkg: string, file: string) =>
  pathToFileURL(join(root, 'node_modules', '@fontsource-variable', pkg, 'files', file)).href;

export const shown = {
  app: report.app,
  date: report.date,
  requestsReplayed: report.requestsReplayed,
  openDifferences: report.openDifferences,
  acceptedDifferences: report.acceptedDifferences,
};

const html = `<!doctype html><html><head><meta charset="utf-8"><style>
@font-face { font-family: Inter; src: url(${font('inter', 'inter-latin-wght-normal.woff2')}); font-weight: 100 900; }
@font-face { font-family: Mono; src: url(${font('jetbrains-mono', 'jetbrains-mono-latin-wght-normal.woff2')}); font-weight: 100 800; }
* { box-sizing: border-box; margin: 0; }
body { width: 1200px; height: 630px; background: #0b0d0c; color: #e7ece9; font-family: Inter; padding: 64px 72px;
  display: flex; flex-direction: column; justify-content: space-between;
  background-image: radial-gradient(900px 420px at 100% 110%, rgb(74 222 128 / 0.14), transparent 70%); }
.logo { display: flex; align-items: center; gap: 14px; font-family: Mono; font-weight: 700; font-size: 34px; }
.mark { width: 48px; height: 48px; border-radius: 10px; background: #4ade80; color: #052e16; display: grid; place-items: center; font-size: 28px; }
h1 { font-size: 66px; line-height: 1.05; letter-spacing: -0.035em; font-weight: 700; }
h1 span { color: #4ade80; }
.stats { display: flex; gap: 56px; font-family: Mono; }
.stat b { display: block; font-size: 52px; font-weight: 700; }
.stat.zero b { color: #4ade80; }
.stat small { font-size: 20px; color: #9ba79f; }
.foot { display: flex; justify-content: space-between; font-family: Mono; font-size: 20px; color: #9ba79f;
  border-top: 1px solid #242b27; padding-top: 22px; }
</style></head><body>
<div class="logo"><span class="mark">q</span>quelvo</div>
<h1>Your legacy app, on modern .NET.<br><span>Proven, request by request.</span></h1>
<div class="stats">
  <div class="stat"><b>${shown.requestsReplayed}</b><small>requests replayed</small></div>
  <div class="stat zero"><b>${shown.openDifferences}</b><small>open differences</small></div>
  <div class="stat"><b>${shown.acceptedDifferences}</b><small>accepted, each with a reason</small></div>
</div>
<div class="foot"><span>Real replay: ${shown.app}, legacy vs hand-migrated, ${shown.date}</span><span>quelvo.dev</span></div>
</body></html>`;

async function render() {
  const work = mkdtempSync(join(tmpdir(), 'quelvo-og-'));
  const page = join(work, 'card.html');
  writeFileSync(page, html);
  const chrome = process.env.CHROME ?? '/Applications/Google Chrome.app/Contents/MacOS/Google Chrome';
  const port = 9300 + Math.floor(Math.random() * 500);
  const proc = spawn(chrome, ['--headless=new', `--remote-debugging-port=${port}`, `--user-data-dir=${join(work, 'profile')}`, 'about:blank']);
  try {
    let targets: { type: string; webSocketDebuggerUrl: string }[] = [];
    for (let i = 0; i < 50 && !targets.length; i++) {
      await new Promise((r) => setTimeout(r, 200));
      targets = await fetch(`http://127.0.0.1:${port}/json`).then((r) => r.json(), () => []);
    }
    const ws = new WebSocket(targets.find((t) => t.type === 'page')!.webSocketDebuggerUrl);
    await new Promise((r) => (ws.onopen = r));
    let id = 0;
    const pending = new Map<number, (v: any) => void>();
    ws.onmessage = (e) => {
      const m = JSON.parse(String(e.data));
      pending.get(m.id)?.(m.result);
      pending.delete(m.id);
    };
    const send = (method: string, params = {}) =>
      new Promise<any>((r) => {
        pending.set(++id, r);
        ws.send(JSON.stringify({ id, method, params }));
      });
    await send('Emulation.setDeviceMetricsOverride', { width: 1200, height: 630, deviceScaleFactor: 1, mobile: false });
    await send('Page.navigate', { url: pathToFileURL(page).href });
    await send('Runtime.evaluate', { expression: 'document.fonts.ready.then(() => true)', awaitPromise: true });
    const shot = await send('Page.captureScreenshot', { format: 'png', clip: { x: 0, y: 0, width: 1200, height: 630, scale: 1 } });
    writeFileSync(join(root, 'public', 'og.png'), Buffer.from(shot.data, 'base64'));
    writeFileSync(join(import.meta.dirname, 'og-image.json'), JSON.stringify(shown, null, 2) + '\n');
    ws.close();
  } finally {
    const exited = new Promise((r) => proc.once('exit', r));
    proc.kill();
    await exited;
    rmSync(work, { recursive: true, force: true });
  }
}

if (process.argv[1] === import.meta.filename) await render();

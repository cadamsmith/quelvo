// The eval's progress (quelvo ADR 0223): the /evals page and the homepage strip render it at build time from
// src/data/eval-progress.json, then the browser fetches the nightly run's file and renders it again with these same
// functions. Every number comes from a real eval run; nothing here estimates or fills in.

export interface ProgressCell {
  /** How far the app got: an index into `stages`. */
  s: number;
  /** Distinct errors the build reported. */
  e: number;
  /** Met the manifest's expectations. */
  m: boolean;
  /** Errors in projects compiled behind a failed one; null where not measured. */
  h: number | null;
}

export interface ProgressPoint {
  date: string;
  commit: string | null;
  source: 'archive' | 'baseline' | 'nightly' | string;
  cells: Record<string, ProgressCell>;
}

export interface ProgressEntry {
  name: string;
  kind: 'real' | 'synthetic' | string;
  shapes: string[];
}

export interface ProgressRun {
  date: string;
  commit: string | null;
  source: string;
}

export interface Progress {
  stages: string[];
  entries: ProgressEntry[];
  points: ProgressPoint[];
  /** The newest run, even one that changed nothing and so added no point. */
  lastRun?: ProgressRun | null;
}

/** Where the nightly workflow publishes the file. raw.githubusercontent.com allows cross-origin reads. */
export const LIVE_URL = 'https://raw.githubusercontent.com/cadamsmith/quelvo/eval-data/progress.json';
export const REPO = 'https://github.com/cadamsmith/quelvo';
/** A nightly run older than this is shown as stale, not as current. */
export const STALE_HOURS = 48;

/** The stage colours, darkest first: one green, validated as an ordinal ramp against the page's surface. */
const STAGE_COLOURS = ['#23573a', '#2a6b46', '#317f52', '#4ade80', '#c8f8d9'];
const BUILDS = 3; // "clean build"

const esc = (s: string) =>
  s.replace(/[&<>"']/g, (c) => ({ '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;', "'": '&#39;' })[c]!);
const fmt = (n: number) => n.toLocaleString('en-GB');

/** The points, each kept to the apps in the eval today (the file also keeps apps that were dropped or renamed). */
export function visiblePoints(p: Progress): ProgressPoint[] {
  const names = new Set(p.entries.map((e) => e.name));
  return p.points
    .map((pt) => ({ ...pt, cells: Object.fromEntries(Object.entries(pt.cells).filter(([n]) => names.has(n))) }))
    .filter((pt) => Object.keys(pt.cells).length > 0);
}

export function latest(p: Progress): ProgressPoint {
  const pts = visiblePoints(p);
  return pts[pts.length - 1];
}

export function lastRun(p: Progress): ProgressRun {
  const last = latest(p);
  return p.lastRun ?? { date: last.date, commit: last.commit, source: last.source };
}

export interface Summary {
  apps: number;
  builds: number;
  testsPass: number;
  notBuilding: number;
  errors: number;
  hidden: number;
}

export function summarize(point: ProgressPoint): Summary {
  const cells = Object.values(point.cells);
  return {
    apps: cells.length,
    builds: cells.filter((c) => c.s >= BUILDS).length,
    testsPass: cells.filter((c) => c.s >= BUILDS + 1).length,
    notBuilding: cells.filter((c) => c.s < BUILDS).length,
    errors: cells.reduce((t, c) => t + c.e, 0),
    hidden: cells.reduce((t, c) => t + (c.h ?? 0), 0),
  };
}

export function formatDate(iso: string): string {
  const d = new Date(iso);
  return `${d.getUTCDate()} ${d.toLocaleString('en-GB', { month: 'short', timeZone: 'UTC' })} ${d.getUTCFullYear()}, ${String(d.getUTCHours()).padStart(2, '0')}:${String(d.getUTCMinutes()).padStart(2, '0')} UTC`;
}

function commitLink(commit: string | null): string {
  return commit ? `<a href="${REPO}/commit/${esc(commit)}"><code>${esc(commit)}</code></a>` : '';
}

/** The line under the headline: when the numbers were produced, by what, and whether they are stale. */
export function renderRunLine(p: Progress, now?: Date): string {
  const last = lastRun(p);
  const what = last.source === 'nightly' ? 'nightly run' : 'committed baseline';
  const parts = [`Last ${what}: ${esc(formatDate(last.date))}`];
  if (last.commit) parts.push(`quelvo ${commitLink(last.commit)}`);
  let stale = '';
  if (now) {
    const hours = (now.getTime() - new Date(last.date).getTime()) / 3_600_000;
    if (last.source !== 'nightly') {
      stale = ' <span class="eval-stale">no nightly run has reported yet</span>';
    } else if (hours > STALE_HOURS) {
      stale = ` <span class="eval-stale">stale: no nightly run for ${Math.floor(hours / 24)} days</span>`;
    }
  }
  return parts.join(' · ') + stale;
}

export function renderHeadline(p: Progress): string {
  const s = summarize(latest(p));
  return `<p class="eval-big"><strong>${s.builds} of ${s.apps}</strong> corpus apps build on .NET 10 after migration</p>
<p class="eval-sub">${s.testsPass} also ${s.testsPass === 1 ? 'passes its' : 'pass their'} tests. The other ${s.notBuilding} don't build yet, with ${fmt(s.errors)} build errors left${
    s.hidden > 0 ? ` and ${fmt(s.hidden)} more in the projects behind them` : ''
  }.</p>`;
}

/** The latest run, one row per app: furthest first, then fewest errors. */
export function renderTable(p: Progress): string {
  const last = latest(p);
  const rows = p.entries
    .filter((e) => last.cells[e.name])
    .map((e) => ({ e, c: last.cells[e.name] }))
    .sort((a, b) => b.c.s - a.c.s || a.c.e + (a.c.h ?? 0) - (b.c.e + (b.c.h ?? 0)) || a.e.name.localeCompare(b.e.name))
    .map(
      ({ e, c }) => `<tr>
  <th scope="row"><code>${esc(e.name)}</code>${e.kind === 'synthetic' ? ' <span class="eval-tag">invented</span>' : ''}<span class="eval-shapes">${e.shapes.map(esc).join(' · ')}</span></th>
  <td><span class="eval-stage"><i style="background:${STAGE_COLOURS[c.s]}"></i>${esc(p.stages[c.s])}</span></td>
  <td class="num">${c.s >= BUILDS ? '–' : fmt(c.e)}</td>
  <td class="num">${c.h == null ? '–' : fmt(c.h)}</td>
</tr>`,
    )
    .join('\n');
  return `<table class="eval-table">
<thead><tr><th scope="col">App</th><th scope="col">Gets as far as</th><th scope="col" class="num">Build errors</th><th scope="col" class="num">Behind failed projects</th></tr></thead>
<tbody>
${rows}
</tbody>
</table>`;
}

interface Frame {
  w: number;
  h: number;
  left: number;
  right: number;
  top: number;
  bottom: number;
}

const FRAME: Frame = { w: 720, h: 240, left: 44, right: 12, top: 12, bottom: 28 };

/** Day ticks along the x axis: the first run of each day. */
function dayTicks(points: ProgressPoint[], x: (i: number) => number, f: Frame): string {
  let lastDay = '';
  let lastX = -Infinity;
  return points
    .map((p, i) => {
      const day = p.date.slice(0, 10);
      if (day === lastDay) return '';
      lastDay = day;
      const px = x(i);
      if (px - lastX < 46) return '';
      lastX = px;
      const d = new Date(p.date);
      const label = `${d.getUTCDate()} ${d.toLocaleString('en-GB', { month: 'short', timeZone: 'UTC' })}`;
      return `<text x="${px}" y="${f.h - 8}" class="eval-axis">${label}</text>`;
    })
    .join('');
}

function yGrid(max: number, y: (v: number) => number, f: Frame, step: number): string {
  let out = '';
  for (let v = 0; v <= max; v += step) {
    out += `<line x1="${f.left}" x2="${f.w - f.right}" y1="${y(v)}" y2="${y(v)}" class="eval-grid"/><text x="${f.left - 8}" y="${y(v) + 4}" class="eval-axis" text-anchor="end">${fmt(v)}</text>`;
  }
  return out;
}

function niceStep(max: number, ticks = 4): number {
  const raw = max / ticks;
  const pow = 10 ** Math.floor(Math.log10(raw || 1));
  return [1, 2, 5, 10].map((m) => m * pow).find((s) => s >= raw) ?? pow * 10;
}

/** Runs where apps joined the eval: index and how many joined. */
function joins(points: ProgressPoint[]): { i: number; n: number }[] {
  return points
    .map((p, i) => ({ i, n: i === 0 ? 0 : Object.keys(p.cells).length - Object.keys(points[i - 1].cells).length }))
    .filter((j) => j.n > 0);
}

/** One bar per run: how many apps reached each stage, the furthest at the bottom. Bars grow as apps join. */
export function renderStageChart(p: Progress): string {
  const f = FRAME;
  const pts = visiblePoints(p);
  const maxApps = Math.max(...pts.map((pt) => Object.keys(pt.cells).length));
  const plotW = f.w - f.left - f.right;
  const slot = plotW / pts.length;
  const barW = Math.max(2, slot - 2);
  const x = (i: number) => f.left + i * slot + slot / 2;
  const y = (v: number) => f.top + (f.h - f.top - f.bottom) * (1 - v / maxApps);
  const bars = pts
    .map((pt, i) => {
      const counts = p.stages.map(() => 0);
      for (const c of Object.values(pt.cells)) counts[c.s]++;
      let base = 0;
      const segs: string[] = [];
      for (let s = p.stages.length - 1; s >= 0; s--) {
        if (!counts[s]) continue;
        const y0 = y(base);
        const y1 = y(base + counts[s]);
        segs.push(`<rect x="${x(i) - barW / 2}" y="${y1 + 1}" width="${barW}" height="${Math.max(1, y0 - y1 - 2)}" rx="1.5" fill="${STAGE_COLOURS[s]}"/>`);
        base += counts[s];
      }
      const tip = `${formatDate(pt.date)}\n${p.stages.map((name, s) => (counts[s] ? `${name}: ${counts[s]}` : '')).filter(Boolean).reverse().join('\n')}`;
      return `<g class="eval-hit"><title>${esc(tip)}</title><rect x="${f.left + i * slot}" y="${f.top}" width="${slot}" height="${f.h - f.top - f.bottom}" fill="transparent"/>${segs.join('')}</g>`;
    })
    .join('');
  const legend = p.stages
    .map((name, s) => ({ name, s }))
    .reverse()
    .map(({ name, s }) => `<span><i style="background:${STAGE_COLOURS[s]}"></i>${esc(name)}</span>`)
    .join('');
  return `<figure class="eval-chart">
<figcaption>Apps by how far they get, per eval run</figcaption>
<div class="eval-legend">${legend}</div>
<svg viewBox="0 0 ${f.w} ${f.h}" role="img" aria-label="Stacked bars: for each eval run, how many apps reached each stage. The table below lists the latest run.">
${yGrid(maxApps, y, f, niceStep(maxApps))}
${bars}
${dayTicks(pts, x, f)}
</svg>
</figure>`;
}

/** Build errors left over time, with a marker where apps joined (each brings its own errors). */
export function renderErrorChart(p: Progress): string {
  const f = FRAME;
  const pts = visiblePoints(p);
  const totals = pts.map((pt) => Object.values(pt.cells).reduce((t, c) => t + c.e, 0));
  const max = Math.max(...totals, 1);
  const step = niceStep(max);
  const top = Math.ceil(max / step) * step;
  const plotW = f.w - f.left - f.right;
  const slot = plotW / pts.length;
  const x = (i: number) => f.left + i * slot + slot / 2;
  const y = (v: number) => f.top + (f.h - f.top - f.bottom) * (1 - v / top);
  const path = totals.map((t, i) => `${i ? 'L' : 'M'}${x(i).toFixed(1)},${y(t).toFixed(1)}`).join('');
  // Joins a few runs apart share one label, so the labels never overlap.
  const groups: { i: number; n: number }[] = [];
  for (const j of joins(pts)) {
    const g = groups[groups.length - 1];
    if (g && x(j.i) - x(g.i) < 60) g.n += j.n;
    else groups.push({ ...j });
  }
  const marks =
    joins(pts).map((j) => `<line x1="${x(j.i)}" x2="${x(j.i)}" y1="${f.top}" y2="${f.h - f.bottom}" class="eval-join"/>`).join('') +
    groups.map((g) => `<text x="${x(g.i) + 4}" y="${f.top + 10}" class="eval-axis">+${g.n} app${g.n > 1 ? 's' : ''} joined</text>`).join('');
  const hits = totals
    .map(
      (t, i) =>
        `<g class="eval-hit"><title>${esc(`${formatDate(pts[i].date)}\n${fmt(t)} build errors`)}</title><rect x="${f.left + i * slot}" y="${f.top}" width="${slot}" height="${f.h - f.top - f.bottom}" fill="transparent"/></g>`,
    )
    .join('');
  const lastI = totals.length - 1;
  return `<figure class="eval-chart">
<figcaption>Build errors left across the apps, per eval run</figcaption>
<svg viewBox="0 0 ${f.w} ${f.h}" role="img" aria-label="Line chart of build errors left per eval run; vertical lines mark runs where apps joined the eval.">
${yGrid(top, y, f, step)}
${marks}
<path d="${path}" fill="none" stroke="${STAGE_COLOURS[3]}" stroke-width="2" stroke-linejoin="round"/>
<circle cx="${x(lastI)}" cy="${y(totals[lastI])}" r="4" fill="${STAGE_COLOURS[3]}" stroke="var(--surface)" stroke-width="2"/>
${hits}
${dayTicks(pts, x, f)}
</svg>
<p class="eval-note">Errors the build reports, so the count rises when a fix lets a build get further, or when apps join. Errors in projects behind a failed one are in the table, not here.</p>
</figure>`;
}

/** The homepage strip: the headline numbers and the latest run's apps as one row of stage colours. */
export function renderStrip(p: Progress): string {
  const last = latest(p);
  const s = summarize(last);
  const cells = Object.entries(last.cells)
    .sort((a, b) => b[1].s - a[1].s)
    .map(([name, c]) => `<i style="background:${STAGE_COLOURS[c.s]}" title="${esc(`${name}: ${p.stages[c.s]}`)}"></i>`)
    .join('');
  return `<span class="eval-strip-cells" aria-hidden="true">${cells}</span><span><strong>${s.builds} of ${s.apps}</strong> corpus apps build on .NET 10 after migration, ${s.testsPass} also ${s.testsPass === 1 ? 'passes its' : 'pass their'} tests.</span>`;
}

/** Whether `fresh` is a newer run than `current`. */
export function isNewer(fresh: Progress | null, current: Progress): fresh is Progress {
  return !!fresh && Array.isArray(fresh.points) && visiblePoints(fresh).length > 0 && lastRun(fresh).date > lastRun(current).date;
}

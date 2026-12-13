namespace Quelvo.Evals;

public static partial class EvalDashboard
{
    /// <summary>
    /// The page. <c>/*DATA*/null</c> is replaced with the data as JSON. System.Text.Json escapes <c>&lt;</c>, so the data
    /// can't close its script element. Every name and message from the results reaches the page through
    /// <c>textContent</c>, never as markup. Colors are the dataviz reference palette; the stage ramp was checked with its
    /// validator (ordinal, light and dark).
    /// </summary>
    private const string Template = """
<!DOCTYPE html>
<html lang="en">
<head>
<meta charset="utf-8">
<meta name="viewport" content="width=device-width, initial-scale=1">
<title>Quelvo eval results</title>
<style>
:root {
  color-scheme: light;
  --surface-0: #f6f6f4; --surface-1: #ffffff; --surface-2: #efefef;
  --text-primary: #191919; --text-secondary: #666666; --text-tertiary: #8a8a8a;
  --grid: #e6e6e6; --axis: #c9c9c9;
  --series-1: #257de0; --series-2: #f47230;
  --stage-0: #c9c9c9; --stage-1: #84b9f3; --stage-2: #519ced; --stage-3: #2370cd; --stage-4: #0f4a96;
  --good: #0aac23; --good-text: #006c10; --critical: #dc3c3d; --critical-text: #b42324;
  --accent: #257de0; --muted-line: #b5b5b5;
}
@media (prefers-color-scheme: dark) {
  :root:where(:not([data-theme="light"])) {
    color-scheme: dark;
    --surface-0: #111111; --surface-1: #191919; --surface-2: #262626;
    --text-primary: #efefef; --text-secondary: #9c9c9c; --text-tertiary: #7a7a7a;
    --grid: #2c2c2c; --axis: #444444;
    --series-1: #338ced; --series-2: #e76624;
    --stage-0: #4a4a4a; --stage-1: #b6d5f8; --stage-2: #6aabf1; --stage-3: #2370cd; --stage-4: #0f4a96;
    --good: #0aac23; --good-text: #3ccf54; --critical: #dc3c3d; --critical-text: #f07a7b;
    --accent: #338ced; --muted-line: #5a5a5a;
  }
}
:root[data-theme="dark"] {
  color-scheme: dark;
  --surface-0: #111111; --surface-1: #191919; --surface-2: #262626;
  --text-primary: #efefef; --text-secondary: #9c9c9c; --text-tertiary: #7a7a7a;
  --grid: #2c2c2c; --axis: #444444;
  --series-1: #338ced; --series-2: #e76624;
  --stage-0: #4a4a4a; --stage-1: #b6d5f8; --stage-2: #6aabf1; --stage-3: #2370cd; --stage-4: #0f4a96;
  --good: #0aac23; --good-text: #3ccf54; --critical: #dc3c3d; --critical-text: #f07a7b;
  --accent: #338ced; --muted-line: #5a5a5a;
}
* { box-sizing: border-box; }
body { margin: 0; background: var(--surface-0); color: var(--text-primary);
  font: 14px/1.45 system-ui, -apple-system, "Segoe UI", Roboto, sans-serif; }
main { max-width: 1240px; margin: 0 auto; padding: 28px 24px 64px; }
header { display: flex; justify-content: space-between; align-items: flex-start; gap: 16px; margin-bottom: 20px; }
h1 { font-size: 22px; margin: 0 0 4px; font-weight: 600; }
h2 { font-size: 15px; margin: 0 0 2px; font-weight: 600; }
.sub { color: var(--text-secondary); margin: 0; }
.note { color: var(--text-secondary); font-size: 12.5px; margin: 2px 0 12px; }
.card { background: var(--surface-1); border-radius: 10px; padding: 18px 20px; margin-bottom: 18px;
  box-shadow: 0 1px 2px rgba(0,0,0,.06); }
.kpis { display: grid; grid-template-columns: repeat(auto-fit, minmax(190px, 1fr)); gap: 14px; margin-bottom: 18px; }
.kpi { background: var(--surface-1); border-radius: 10px; padding: 14px 16px; box-shadow: 0 1px 2px rgba(0,0,0,.06); }
.kpi .label { color: var(--text-secondary); font-size: 12.5px; }
.kpi .value { font-size: 30px; font-weight: 600; margin: 2px 0; }
.kpi .value small { font-size: 15px; color: var(--text-secondary); font-weight: 500; }
.kpi .delta { font-size: 12.5px; color: var(--text-secondary); }
.up-good { color: var(--good-text); } .down-bad { color: var(--critical-text); }
.legend { display: flex; flex-wrap: wrap; gap: 14px; font-size: 12.5px; color: var(--text-secondary); margin: 4px 0 8px; }
.legend span { display: inline-flex; align-items: center; gap: 6px; }
.sw { width: 12px; height: 12px; border-radius: 3px; display: inline-block; }
.lk { width: 14px; height: 2px; display: inline-block; border-radius: 1px; }
svg { display: block; overflow: visible; }
svg text { fill: var(--text-secondary); font-size: 11px; font-family: inherit; }
.grid-line { stroke: var(--grid); stroke-width: 1; }
.axis-line { stroke: var(--axis); stroke-width: 1; }
.two { display: grid; grid-template-columns: minmax(0, 1fr) minmax(0, 1.3fr); gap: 18px; }
@media (max-width: 900px) { .two { grid-template-columns: 1fr; } }
table { width: 100%; border-collapse: collapse; font-size: 13px; }
th { text-align: left; color: var(--text-secondary); font-weight: 500; padding: 6px 8px; border-bottom: 1px solid var(--grid);
  cursor: default; white-space: nowrap; }
th.sortable { cursor: pointer; } th.sortable:hover { color: var(--text-primary); }
td { padding: 6px 8px; border-bottom: 1px solid var(--grid); vertical-align: top; }
td.num, th.num { text-align: right; font-variant-numeric: tabular-nums; white-space: nowrap; }
tr:hover td { background: var(--surface-2); }
.chip { display: inline-flex; align-items: center; gap: 6px; white-space: nowrap; }
.mono { font-family: ui-monospace, SFMono-Regular, Menlo, monospace; font-size: 12px; }
.muted { color: var(--text-tertiary); }
.multiples { display: grid; grid-template-columns: repeat(auto-fill, minmax(220px, 1fr)); gap: 12px; }
.mult { border: 1px solid var(--grid); border-radius: 8px; padding: 10px 12px; }
.mult .name { font-weight: 600; font-size: 13px; word-break: break-all; }
.mult .row { display: flex; justify-content: space-between; align-items: baseline; font-size: 12.5px; color: var(--text-secondary); }
.mult .big { font-size: 20px; font-weight: 600; color: var(--text-primary); }
.tabs { display: flex; gap: 6px; margin: 6px 0 12px; }
.tabs button, .theme { background: var(--surface-2); color: var(--text-primary); border: 0; border-radius: 6px; padding: 5px 10px;
  font: inherit; font-size: 12.5px; cursor: pointer; }
.tabs button[aria-pressed="true"] { background: var(--accent); color: #fff; }
#tip { position: fixed; pointer-events: none; z-index: 10; background: var(--surface-1); color: var(--text-primary);
  border-radius: 8px; box-shadow: 0 4px 16px rgba(0,0,0,.18); padding: 8px 10px; font-size: 12.5px; max-width: 360px; display: none; }
#tip .t { font-weight: 600; margin-bottom: 4px; } #tip .r { display: flex; align-items: center; gap: 8px; }
#tip .v { font-weight: 600; } #tip .s { color: var(--text-secondary); }
.scroll { overflow-x: auto; }
.chg { font-size: 12.5px; color: var(--text-secondary); }
.chg b { color: var(--text-primary); font-weight: 600; }
.reg { color: var(--critical-text); font-weight: 600; }
</style>
</head>
<body>
<main>
  <header>
    <div>
      <h1>Quelvo eval results</h1>
      <p class="sub" id="subtitle"></p>
    </div>
    <button class="theme" id="theme" type="button">Theme</button>
  </header>
  <div class="kpis" id="kpis"></div>

  <section class="card">
    <h2>Entries by stage reached, per baseline version</h2>
    <p class="note">How far each corpus app gets: the build goes setup → restore → compile → clean build → tests pass. Taller dark blue is better. Hover a column for that version.</p>
    <div class="legend" id="stage-legend"></div>
    <div id="stages-chart"></div>
  </section>

  <section class="card">
    <h2>Stage per entry, per baseline version</h2>
    <p class="note">One row per entry, one column per version (oldest left). Hover a cell for its errors.</p>
    <div class="scroll" id="heatmap"></div>
  </section>

  <section class="card">
    <h2>All compile errors, per baseline version</h2>
    <p class="note">The errors <code>dotnet build</code> shows plus those in the projects behind a failed one, which it never compiles (ADR 0199). Fixing a blocker moves errors from hidden to shown and leaves this total alone, so the line falls only when something is fixed. It covers the versions that measured the hidden errors; the hover still gives the build's own count.</p>
    <div class="legend" id="errors-legend"></div>
    <div id="errors-chart"></div>
  </section>

  <section class="card">
    <h2>Entries now</h2>
    <p class="note">Distinct build errors per version, each entry on its own scale; the stage reached now; and the change since the entry was added.</p>
    <div class="tabs"><button type="button" id="tab-cards" aria-pressed="true">Cards</button><button type="button" id="tab-table" aria-pressed="false">Table</button></div>
    <div id="multiples" class="multiples"></div>
    <div id="entries-table" class="scroll" hidden></div>
  </section>

  <div class="two">
    <section class="card">
      <h2>Build errors now, by code</h2>
      <p class="note">Distinct errors in the latest version, all entries together.</p>
      <div id="codes"></div>
    </section>
    <section class="card">
      <h2>Errors shared by more than one entry</h2>
      <p class="note">The same code and message in several entries: one fix may move them all.</p>
      <div id="groups" class="scroll"></div>
    </section>
  </div>

  <section class="card">
    <h2>Baseline versions</h2>
    <p class="note">Newest first. Each row is a commit that changed <span class="mono">evals/baselines/corpus.json</span>, with what moved.</p>
    <div id="versions" class="scroll"></div>
  </section>
</main>
<div id="tip" role="tooltip"></div>
<script type="application/json" id="data">/*DATA*/null</script>
<script>
(function () {
  "use strict";
  const D = JSON.parse(document.getElementById("data").textContent);
  const V = D.versions, E = D.entries, C = D.cells, S = D.stages, N = V.length;
  const SVGNS = "http://www.w3.org/2000/svg";
  const stageVar = i => "var(--stage-" + i + ")";
  const fmt = n => n.toLocaleString("en-US");

  function el(tag, attrs, text) {
    const e = document.createElement(tag);
    for (const k in (attrs || {})) { if (k === "class") e.className = attrs[k]; else e.setAttribute(k, attrs[k]); }
    if (text !== undefined && text !== null) e.textContent = String(text);
    return e;
  }
  function sv(tag, attrs) {
    const e = document.createElementNS(SVGNS, tag);
    for (const k in (attrs || {})) e.setAttribute(k, attrs[k]);
    return e;
  }
  function svText(x, y, text, attrs) {
    const t = sv("text", Object.assign({ x: x, y: y }, attrs || {}));
    t.textContent = String(text);
    return t;
  }

  // One tooltip for the page. Rows are [key color or null, value, label].
  const tip = document.getElementById("tip");
  function showTip(evt, title, rows) {
    tip.replaceChildren();
    tip.appendChild(el("div", { class: "t" }, title));
    for (const [color, value, label] of rows) {
      const r = el("div", { class: "r" });
      if (color) { const k = el("span", { class: "lk" }); k.style.background = color; r.appendChild(k); }
      r.appendChild(el("span", { class: "v" }, value));
      if (label) r.appendChild(el("span", { class: "s" }, label));
      tip.appendChild(r);
    }
    tip.style.display = "block";
    const pad = 14, w = tip.offsetWidth, h = tip.offsetHeight;
    let x = evt.clientX + pad, y = evt.clientY + pad;
    if (x + w > window.innerWidth - 8) x = evt.clientX - w - pad;
    if (y + h > window.innerHeight - 8) y = evt.clientY - h - pad;
    tip.style.left = x + "px"; tip.style.top = y + "px";
  }
  function hideTip() { tip.style.display = "none"; }

  const vLabel = i => (V[i].working ? "Working tree" : V[i].commit) + " · " + V[i].date;
  const cell = (name, i) => (C[name] || [])[i] || null;
  const latestIndex = N - 1;

  // Per version: entries per stage, met, built, errors split by kind.
  const perVersion = V.map((_, i) => {
    const stages = [0, 0, 0, 0, 0]; let met = 0, built = 0, tests = 0, real = 0, synthetic = 0, entries = 0, realPast = 0, realCount = 0;
    // All errors: the build's plus those behind failed projects (ADR 0199). Null until a version measured the hidden ones,
    // so the line does not jump where measuring began.
    let realAll = 0, syntheticAll = 0, measured = false;
    for (const e of E) {
      const c = cell(e.name, i); if (!c) continue;
      entries++; stages[c.s]++; if (c.m) met++; if (c.b) built++; if (c.t) tests++;
      if (e.kind === "real") { real += c.e; realCount++; if (c.s >= 2) realPast++; } else synthetic += c.e;
      if (c.h != null) measured = true;
      if (e.kind === "real") realAll += c.e + (c.h || 0); else syntheticAll += c.e + (c.h || 0);
    }
    return { stages, met, built, tests, real, synthetic, total: real + synthetic, entries, realPast, realCount,
      realAll: measured ? realAll : null, syntheticAll: measured ? syntheticAll : null };
  });

  // Subtitle and theme.
  const firstDate = N ? V[0].date.slice(0, 10) : "";
  document.getElementById("subtitle").textContent = N
    ? N + " versions of the baseline, " + firstDate + " to " + V[latestIndex].date.slice(0, 10) + " · latest " + vLabel(latestIndex) + " · page generated " + D.generated
    : "No baseline history found.";
  document.getElementById("theme").addEventListener("click", () => {
    const root = document.documentElement;
    const dark = root.dataset.theme ? root.dataset.theme === "dark" : matchMedia("(prefers-color-scheme: dark)").matches;
    root.dataset.theme = dark ? "light" : "dark";
  });
  if (!N) return;

  // KPI tiles: value now, change since the previous version and since the first, and a sparkline.
  function kpi(label, series, now, of, goodWhenUp, note) {
    const box = el("div", { class: "kpi" });
    box.appendChild(el("div", { class: "label" }, label));
    const value = el("div", { class: "value" }, fmt(now));
    if (of !== undefined) value.appendChild(el("small", null, " / " + of));
    box.appendChild(value);
    const prev = series.length > 1 ? series[series.length - 2] : now, first = series[0];
    const d = el("div", { class: "delta" });
    const part = (diff, label) => {
      const s = el("span", { class: diff === 0 ? "" : ((diff > 0) === goodWhenUp ? "up-good" : "down-bad") },
        (diff > 0 ? "+" : diff < 0 ? "−" : "±") + fmt(Math.abs(diff)));
      d.appendChild(s); d.appendChild(document.createTextNode(" " + label));
    };
    part(now - prev, "since last version, "); part(now - first, "since " + firstDate);
    box.appendChild(d);
    if (note) box.appendChild(el("div", { class: "delta" }, note));
    const w = 160, h = 28, max = Math.max(...series, 1), min = Math.min(...series, 0);
    const s = sv("svg", { width: w, height: h, viewBox: "0 0 " + w + " " + h, "aria-hidden": "true" });
    const x = i => series.length === 1 ? w / 2 : i * (w - 6) / (series.length - 1) + 3;
    const y = v => h - 4 - (v - min) / (max - min || 1) * (h - 8);
    s.appendChild(sv("polyline", { points: series.map((v, i) => x(i) + "," + y(v)).join(" "), fill: "none",
      stroke: "var(--muted-line)", "stroke-width": 2, "stroke-linejoin": "round", "stroke-linecap": "round" }));
    s.appendChild(sv("circle", { cx: x(series.length - 1), cy: y(now), r: 4, fill: "var(--accent)", stroke: "var(--surface-1)", "stroke-width": 2 }));
    box.appendChild(s);
    return box;
  }
  const L = perVersion[latestIndex];
  const kpis = document.getElementById("kpis");
  kpis.appendChild(kpi("Entries meeting expectations", perVersion.map(p => p.met), L.met, L.entries, true,
    "Replay isn't run yet, so entries expecting a clean replay can't pass."));
  kpis.appendChild(kpi("Entries that build", perVersion.map(p => p.built), L.built, L.entries, true));
  kpis.appendChild(kpi("Real apps past restore", perVersion.map(p => p.realPast), L.realPast, L.realCount, true,
    "Restored and compiling, or further."));
  kpis.appendChild(kpi("Entries with passing tests", perVersion.map(p => p.tests), L.tests, L.entries, true));
  kpis.appendChild(kpi("Distinct build errors", perVersion.map(p => p.total), L.total, undefined, false,
    "A lower bound: getting further shows hidden errors."));

  // Stage legend, shared by the two stage charts.
  const legend = document.getElementById("stage-legend");
  S.forEach((name, i) => { const s = el("span"); const sw = el("span", { class: "sw" }); sw.style.background = stageVar(i); s.appendChild(sw); s.appendChild(document.createTextNode(name)); legend.appendChild(s); });

  // X positions shared by the per-version charts.
  function xScale(width, left, right) {
    const plot = width - left - right;
    return { band: plot / N, at: i => left + (i + 0.5) * plot / N };
  }
  function dateTicks(svg, xs, y, from = 0) {
    // A tick at each new day from version `from` on. Labels need about 40px ("12-12"); where two would collide, the later
    // day wins, so the newest day is always labelled.
    const days = [];
    V.forEach((v, i) => {
      const day = v.date.slice(5, 10);
      if (i >= from && (days.length === 0 || days[days.length - 1].day !== day)) days.push({ day, x: xs.at(i) - xs.band / 2 });
    });
    let nextLabelX = Infinity;
    for (let k = days.length - 1; k >= 0; k--) {
      const { day, x } = days[k];
      svg.appendChild(sv("line", { x1: x, x2: x, y1: y, y2: y + 4, class: "axis-line" }));
      if (nextLabelX - x >= 40) { svg.appendChild(svText(x + 2, y + 15, day)); nextLabelX = x; }
    }
  }

  // Chart 1: stacked columns of entries per stage.
  (function () {
    const host = document.getElementById("stages-chart");
    const width = Math.max(host.clientWidth, 600), height = 230, left = 34, right = 8, top = 8, bottom = 26;
    const svg = sv("svg", { width: width, height: height, role: "img", "aria-label": "Entries by stage reached per version" });
    const xs = xScale(width, left, right), maxY = Math.max(...perVersion.map(p => p.entries), 1);
    const y = v => top + (height - top - bottom) * (1 - v / maxY);
    for (let t = 0; t <= maxY; t += Math.max(1, Math.ceil(maxY / 4))) {
      svg.appendChild(sv("line", { x1: left, x2: width - right, y1: y(t), y2: y(t), class: "grid-line" }));
      svg.appendChild(svText(left - 6, y(t) + 4, t, { "text-anchor": "end" }));
    }
    const bw = Math.min(24, Math.max(3, xs.band - 2));
    perVersion.forEach((p, i) => {
      let acc = 0;
      // Best stage at the bottom, so progress reads as the dark band growing upward.
      for (let st = 4; st >= 0; st--) {
        const n = p.stages[st]; if (!n) continue;
        const y0 = y(acc), y1 = y(acc + n);
        svg.appendChild(sv("rect", { x: xs.at(i) - bw / 2, y: y1 + 1, width: bw, height: Math.max(0, y0 - y1 - 2), fill: stageVar(st), rx: 1.5 }));
        acc += n;
      }
      const hit = sv("rect", { x: xs.at(i) - xs.band / 2, y: top, width: xs.band, height: height - top - bottom, fill: "transparent", tabindex: 0 });
      const show = evt => showTip(evt, vLabel(i), [[null, V[i].subject, ""]].concat(
        [4, 3, 2, 1, 0].filter(st => p.stages[st]).map(st => [stageVar(st), p.stages[st], S[st]])));
      hit.addEventListener("pointermove", show); hit.addEventListener("pointerleave", hideTip);
      hit.addEventListener("focus", e => show({ clientX: e.target.getBoundingClientRect().right, clientY: e.target.getBoundingClientRect().top }));
      hit.addEventListener("blur", hideTip);
      svg.appendChild(hit);
    });
    svg.appendChild(sv("line", { x1: left, x2: width - right, y1: y(0), y2: y(0), class: "axis-line" }));
    dateTicks(svg, xs, height - bottom);
    host.appendChild(svg);
  })();

  // Chart 2: heatmap of stage per entry and version.
  (function () {
    const host = document.getElementById("heatmap");
    const label = 190, right = 64, cellH = 16, gap = 2, top = 4;
    const width = Math.max(host.clientWidth, 600), plot = width - label - right, cw = Math.max(4, plot / N);
    const rows = [];
    let lastKind = null;
    for (const e of E.filter(x => x.current)) { if (e.kind !== lastKind) { rows.push({ header: e.kind === "real" ? "Real apps" : "Synthetic apps" }); lastKind = e.kind; } rows.push({ entry: e }); }
    const height = top + rows.length * (cellH + gap) + 24;
    const svg = sv("svg", { width: label + cw * N + right, height: height, role: "img", "aria-label": "Stage per entry and version" });
    rows.forEach((r, ri) => {
      const y = top + ri * (cellH + gap);
      if (r.header) { svg.appendChild(svText(0, y + 12, r.header, { "font-weight": 600, style: "fill: var(--text-primary)" })); return; }
      const name = r.entry.name;
      svg.appendChild(svText(8, y + 12, name));
      for (let i = 0; i < N; i++) {
        const c = cell(name, i); if (!c) continue;
        const rect = sv("rect", { x: label + i * cw + 1, y: y, width: Math.max(1, cw - 2), height: cellH, rx: 2, fill: stageVar(c.s), tabindex: -1 });
        const prev = i > 0 ? cell(name, i - 1) : null;
        const show = evt => showTip(evt, name, [
          [null, S[c.s], vLabel(i)],
          [null, fmt(c.e) + " errors", prev ? "was " + fmt(prev.e) + " (" + S[prev.s] + ")" : "first version with this entry"],
          [null, c.m ? "✓ meets expectations" : "does not meet expectations", ""],
          [null, V[i].subject, ""]]);
        rect.addEventListener("pointermove", show); rect.addEventListener("pointerleave", hideTip);
        svg.appendChild(rect);
      }
      const now = cell(name, latestIndex);
      if (now) svg.appendChild(svText(label + cw * N + 8, y + 12, (now.m ? "✓ " : "") + fmt(now.e), { style: "fill: var(--text-primary)" }));
    });
    dateTicks(svg, { band: cw, at: i => label + (i + 0.5) * cw }, top + rows.length * (cellH + gap));
    host.appendChild(svg);
  })();

  // Chart 3: errors per version, real apps and synthetic apps, with a crosshair.
  (function () {
    const host = document.getElementById("errors-chart");
    const series = [{ key: "realAll", name: "Real apps", color: "var(--series-1)" }, { key: "syntheticAll", name: "Synthetic apps", color: "var(--series-2)" }];
    const lg = document.getElementById("errors-legend");
    const has = v => v !== null && v !== undefined;
    // A history with no hidden measurement at all charts the build's own counts.
    if (!perVersion.some(p => has(p.realAll))) perVersion.forEach(p => { p.realAll = p.real; p.syntheticAll = p.synthetic; });
    const first = Math.max(0, perVersion.findIndex(p => has(p.realAll)));
    series.forEach(s => { const sp = el("span"); const k = el("span", { class: "lk" }); k.style.background = s.color; sp.appendChild(k); sp.appendChild(document.createTextNode(s.name)); lg.appendChild(sp); });
    const width = Math.max(host.clientWidth, 600), height = 240, left = 44, right = 110, top = 10, bottom = 26;
    const svg = sv("svg", { width: width, height: height, role: "img", "aria-label": "All compile errors per version" });
    // Only the versions that measured hidden errors get room on the x axis.
    const plot = width - left - right, n = N - first;
    const xs = { band: plot / n, at: i => left + (i - first + 0.5) * plot / n };
    const max = Math.max(...perVersion.filter(p => has(p.realAll)).map(p => Math.max(p.realAll, p.syntheticAll)), 1);
    const step = Math.pow(10, Math.floor(Math.log10(max))) * (max / Math.pow(10, Math.floor(Math.log10(max))) > 5 ? 2 : 1);
    const top0 = Math.ceil(max / step) * step;
    const y = v => top + (height - top - bottom) * (1 - v / top0);
    for (let t = 0; t <= top0; t += step) {
      svg.appendChild(sv("line", { x1: left, x2: width - right, y1: y(t), y2: y(t), class: "grid-line" }));
      svg.appendChild(svText(left - 6, y(t) + 4, t >= 10000 ? (t / 1000) + "K" : fmt(t), { "text-anchor": "end" }));
    }
    series.forEach(s => {
      svg.appendChild(sv("polyline", { points: perVersion.map((p, i) => [i, p[s.key]]).filter(([i, v]) => i >= first && has(v)).map(([i, v]) => xs.at(i) + "," + y(v)).join(" "), fill: "none",
        stroke: s.color, "stroke-width": 2, "stroke-linejoin": "round", "stroke-linecap": "round" }));
      const last = perVersion[latestIndex][s.key];
      svg.appendChild(sv("circle", { cx: xs.at(latestIndex), cy: y(last), r: 4, fill: s.color, stroke: "var(--surface-1)", "stroke-width": 2 }));
    });
    // End labels, nudged apart only if they would overlap.
    const ends = series.map(s => ({ s, v: perVersion[latestIndex][s.key], y: y(perVersion[latestIndex][s.key]) })).sort((a, b) => a.y - b.y);
    if (ends.length === 2 && ends[1].y - ends[0].y < 14) ends[1].y = ends[0].y + 14;
    ends.forEach(e => svg.appendChild(svText(xs.at(latestIndex) + 10, e.y + 4, fmt(e.v) + " " + e.s.name.toLowerCase(), { style: "fill: var(--text-primary)" })));
    svg.appendChild(sv("line", { x1: left, x2: width - right, y1: y(0), y2: y(0), class: "axis-line" }));
    dateTicks(svg, xs, height - bottom, first);
    const hair = sv("line", { y1: top, y2: height - bottom, class: "axis-line", visibility: "hidden" });
    svg.appendChild(hair);
    const hit = sv("rect", { x: left, y: top, width: width - left - right, height: height - top - bottom, fill: "transparent" });
    hit.addEventListener("pointermove", evt => {
      const box = svg.getBoundingClientRect();
      const i = Math.max(first, Math.min(N - 1, first + Math.floor((evt.clientX - box.left - left) / xs.band)));
      hair.setAttribute("x1", xs.at(i)); hair.setAttribute("x2", xs.at(i)); hair.setAttribute("visibility", "visible");
      const p = perVersion[i], q = i > first ? perVersion[i - 1] : null;
      const d = (a, b) => !has(b) ? "" : (a - b > 0 ? "+" : a - b < 0 ? "−" : "±") + fmt(Math.abs(a - b)) + " vs previous";
      const line = (all, shown, prev, label) => has(all)
        ? [fmt(all), label + " " + d(all, prev) + " (" + fmt(shown) + " shown by the build)"]
        : [fmt(shown), label + ", shown by the build (hidden errors not measured yet)"];
      showTip(evt, vLabel(i), [
        ["var(--series-1)", ...line(p.realAll, p.real, q && q.realAll, "real apps")],
        ["var(--series-2)", ...line(p.syntheticAll, p.synthetic, q && q.syntheticAll, "synthetic apps")],
        [null, V[i].subject, ""]]);
    });
    hit.addEventListener("pointerleave", () => { hair.setAttribute("visibility", "hidden"); hideTip(); });
    svg.appendChild(hit);
    host.appendChild(svg);
  })();

  // Entries now: small multiples and a sortable table with the same facts.
  function entryFacts(e) {
    const cs = (C[e.name] || []).map((c, i) => c ? { i, c } : null).filter(Boolean);
    const now = cs.length ? cs[cs.length - 1].c : null, first = cs.length ? cs[0] : null, prev = cs.length > 1 ? cs[cs.length - 2].c : null;
    const best = cs.reduce((b, x) => !b || x.c.s > b.c.s || (x.c.s === b.c.s && x.c.e < b.c.e) ? x : b, null);
    return { e, cs, now, first, prev, best };
  }
  const facts = E.filter(e => e.current).map(entryFacts).filter(f => f.now);
  (function () {
    const host = document.getElementById("multiples");
    for (const f of facts) {
      const box = el("div", { class: "mult" });
      box.appendChild(el("div", { class: "name" }, f.e.name));
      const r1 = el("div", { class: "row" });
      const chip = el("span", { class: "chip" }); const sw = el("span", { class: "sw" }); sw.style.background = stageVar(f.now.s);
      chip.appendChild(sw); chip.appendChild(document.createTextNode(S[f.now.s] + (f.now.m ? " · ✓ meets" : "")));
      r1.appendChild(chip); r1.appendChild(el("span", { class: "big" }, fmt(f.now.e)));
      box.appendChild(r1);
      // Each card spans the entry's own versions, so an entry added late isn't squeezed into the right edge.
      const w = 196, h = 40, vals = f.cs.map(x => x.c.e), max = Math.max(...vals, 1), n = f.cs.length;
      const pos = new Map(f.cs.map((p, k) => [p.i, k]));
      const s = sv("svg", { width: w, height: h, viewBox: "0 0 " + w + " " + h, role: "img", "aria-label": f.e.name + " errors per version" });
      const x = i => (n === 1 ? 0.5 : pos.get(i) / (n - 1)) * (w - 8) + 4, y = v => h - 4 - v / max * (h - 8);
      s.appendChild(sv("line", { x1: 0, x2: w, y1: h - 4, y2: h - 4, class: "grid-line" }));
      s.appendChild(sv("polyline", { points: f.cs.map(p => x(p.i) + "," + y(p.c.e)).join(" "), fill: "none", stroke: "var(--series-1)", "stroke-width": 2, "stroke-linejoin": "round" }));
      const lastP = f.cs[f.cs.length - 1];
      s.appendChild(sv("circle", { cx: x(lastP.i), cy: y(lastP.c.e), r: 4, fill: "var(--series-1)", stroke: "var(--surface-1)", "stroke-width": 2 }));
      const hit = sv("rect", { x: 0, y: 0, width: w, height: h, fill: "transparent" });
      hit.addEventListener("pointermove", evt => {
        const b = s.getBoundingClientRect(); const k = Math.max(0, Math.min(n - 1, Math.round((evt.clientX - b.left - 4) / ((w - 8) / Math.max(1, n - 1)))));
        const p = f.cs[k];
        showTip(evt, f.e.name, [[null, fmt(p.c.e) + " errors", S[p.c.s] + " · " + vLabel(p.i)], [null, V[p.i].subject, ""]]);
      });
      hit.addEventListener("pointerleave", hideTip);
      s.appendChild(hit);
      box.appendChild(s);
      const r2 = el("div", { class: "row" });
      r2.appendChild(el("span", null, "added " + V[f.first.i].date.slice(0, 10) + " at " + fmt(f.first.c.e) + " (" + S[f.first.c.s] + ") · max " + fmt(max)));
      box.appendChild(r2);
      const codes = Object.entries(f.now.c).map(([k, v]) => k + " ×" + v).join(", ");
      if (codes) box.appendChild(el("div", { class: "row mono" }, codes));
      host.appendChild(box);
    }
  })();

  (function () {
    const host = document.getElementById("entries-table");
    const cols = [
      { k: "name", t: "Entry", v: f => f.e.name },
      { k: "kind", t: "Kind", v: f => f.e.kind },
      { k: "stage", t: "Stage", v: f => f.now.s, show: f => S[f.now.s] },
      { k: "errors", t: "Errors", v: f => f.now.e, num: true },
      { k: "dprev", t: "Δ last", v: f => f.prev ? f.now.e - f.prev.e : 0, num: true, sign: true },
      { k: "dfirst", t: "Δ since added", v: f => f.now.e - f.first.c.e, num: true, sign: true },
      { k: "tests", t: "Tests", v: f => f.now.x || 0, show: f => f.now.x ? (f.now.t ? "pass" : "fail") + " (" + f.now.x + ")" : "—" },
      { k: "met", t: "Meets", v: f => f.now.m ? 1 : 0, show: f => f.now.m ? "✓" : "" },
      { k: "expect", t: "Expects", v: f => [f.e.expectBuilds && "build", f.e.expectTests && "tests", f.e.expectReplay && "replay"].filter(Boolean).join(", ") },
      { k: "codes", t: "Top codes", v: f => Object.keys(f.now.c).join(" "), show: f => Object.entries(f.now.c).map(([k, v]) => k + " ×" + v).join(", ") },
    ];
    let sortKey = "stage", asc = false;
    function draw() {
      const col = cols.find(c => c.k === sortKey);
      const rows = facts.slice().sort((a, b) => { const x = col.v(a), y = col.v(b); return (x < y ? -1 : x > y ? 1 : 0) * (asc ? 1 : -1); });
      const t = el("table"); const hr = el("tr");
      for (const c of cols) {
        const th = el("th", { class: "sortable" + (c.num ? " num" : "") }, c.t + (c.k === sortKey ? (asc ? " ▲" : " ▼") : ""));
        th.addEventListener("click", () => { if (sortKey === c.k) asc = !asc; else { sortKey = c.k; asc = !!c.num === false; } draw(); });
        hr.appendChild(th);
      }
      t.appendChild(hr);
      for (const f of rows) {
        const tr = el("tr");
        for (const c of cols) {
          const v = c.show ? c.show(f) : c.v(f);
          const td = el("td", { class: (c.num ? "num" : "") + (c.k === "codes" ? " mono" : "") });
          if (c.k === "stage") { const sw = el("span", { class: "sw" }); sw.style.background = stageVar(f.now.s); const ch = el("span", { class: "chip" }); ch.appendChild(sw); ch.appendChild(document.createTextNode(v)); td.appendChild(ch); }
          else if (c.sign) { td.textContent = v > 0 ? "+" + fmt(v) : v < 0 ? "−" + fmt(-v) : "±0"; }
          else td.textContent = typeof v === "number" ? fmt(v) : v;
          tr.appendChild(td);
        }
        const d = D.details[f.e.name];
        if (d && d.messages.length) tr.title = d.messages.join("\n");
        t.appendChild(tr);
      }
      host.replaceChildren(t);
    }
    draw();
    const cards = document.getElementById("tab-cards"), table = document.getElementById("tab-table");
    cards.addEventListener("click", () => { cards.setAttribute("aria-pressed", "true"); table.setAttribute("aria-pressed", "false"); document.getElementById("multiples").hidden = false; host.hidden = true; });
    table.addEventListener("click", () => { table.setAttribute("aria-pressed", "true"); cards.setAttribute("aria-pressed", "false"); document.getElementById("multiples").hidden = true; host.hidden = false; });
  })();

  // Codes now: ranked horizontal bars, one hue.
  (function () {
    const host = document.getElementById("codes");
    const list = D.codes.slice(0, 14);
    if (!list.length) { host.appendChild(el("p", { class: "note" }, "No build errors.")); return; }
    const width = Math.max(host.clientWidth, 300), label = 64, right = 44, row = 22, top = 2;
    const svg = sv("svg", { width: width, height: top + list.length * row, role: "img", "aria-label": "Build errors by code" });
    const max = Math.max(...list.map(c => c.count));
    list.forEach((c, i) => {
      const y = top + i * row, w = Math.max(2, (width - label - right) * c.count / max);
      svg.appendChild(svText(0, y + 14, c.code, { class: "mono" }));
      // A 4px rounded data end, square at the baseline; a bar too short for the rounding is a plain block.
      svg.appendChild(w >= 8
        ? sv("path", { d: "M" + label + "," + (y + 4) + " h" + (w - 4) + " a4,4 0 0 1 4,4 v6 a4,4 0 0 1 -4,4 h-" + (w - 4) + " z", fill: "var(--series-1)" })
        : sv("rect", { x: label, y: y + 4, width: Math.max(2, w), height: 14, fill: "var(--series-1)" }));
      svg.appendChild(svText(label + w + 6, y + 14, fmt(c.count), { style: "fill: var(--text-primary)" }));
      const hit = sv("rect", { x: 0, y: y, width: width, height: row, fill: "transparent" });
      hit.addEventListener("pointermove", evt => showTip(evt, c.code, [[null, fmt(c.count) + " distinct errors", ""], [null, c.entries.length + " entries", c.entries.join(", ")]]));
      hit.addEventListener("pointerleave", hideTip);
      svg.appendChild(hit);
    });
    host.appendChild(svg);
    if (D.codes.length > list.length) host.appendChild(el("p", { class: "note" }, (D.codes.length - list.length) + " more codes with fewer errors."));
  })();

  // Shared failure groups.
  (function () {
    const host = document.getElementById("groups");
    if (!D.groups.length) { host.appendChild(el("p", { class: "note" }, "None.")); return; }
    const t = el("table"); const hr = el("tr");
    ["Entries", "Code", "Message", "Where"].forEach((h, i) => hr.appendChild(el("th", { class: i === 0 ? "num" : "" }, h)));
    t.appendChild(hr);
    for (const g of D.groups) {
      const tr = el("tr");
      tr.appendChild(el("td", { class: "num" }, g.entries.length));
      tr.appendChild(el("td", { class: "mono" }, g.code));
      tr.appendChild(el("td", null, g.message));
      tr.appendChild(el("td", { class: "muted" }, g.entries.join(", ")));
      t.appendChild(tr);
    }
    host.appendChild(t);
  })();

  // Version log, newest first: what moved for each entry.
  (function () {
    const host = document.getElementById("versions");
    const t = el("table"); const hr = el("tr");
    ["Version", "Date", "Change", "What moved", "Meets", "Errors"].forEach((h, i) => hr.appendChild(el("th", { class: i >= 4 ? "num" : "" }, h)));
    t.appendChild(hr);
    for (let i = N - 1; i >= 0; i--) {
      const tr = el("tr"), v = V[i], p = perVersion[i];
      tr.appendChild(el("td", { class: "mono" }, v.working ? "working tree" : v.commit));
      tr.appendChild(el("td", { class: "num" }, v.date));
      tr.appendChild(el("td", null, v.subject));
      const moved = el("td", { class: "chg" });
      if (i === 0) moved.textContent = "first baseline: " + p.entries + " entries";
      else {
        const parts = [];
        for (const e of E.filter(x => x.current)) {
          const a = cell(e.name, i - 1), b = cell(e.name, i);
          if (!a && b) parts.push({ text: e.name + " added (" + S[b.s] + ", " + fmt(b.e) + ")" });
          else if (a && !b) parts.push({ text: e.name + " removed" });
          else if (a && b && (a.s !== b.s || a.e !== b.e)) {
            const stage = a.s !== b.s ? S[a.s] + " → " + S[b.s] + ", " : "";
            parts.push({ text: e.name + " " + stage + fmt(a.e) + " → " + fmt(b.e), reg: b.s < a.s });
          }
        }
        if (!parts.length) moved.textContent = "no change in stages or error counts";
        parts.forEach((q, k) => { if (k) moved.appendChild(document.createTextNode(" · ")); const s = el("span", { class: q.reg ? "reg" : "" }, (q.reg ? "regression: " : "") + q.text); moved.appendChild(s); });
      }
      tr.appendChild(moved);
      tr.appendChild(el("td", { class: "num" }, p.met + " / " + p.entries));
      tr.appendChild(el("td", { class: "num" }, fmt(p.total)));
      t.appendChild(tr);
    }
    host.appendChild(t);
  })();
})();
</script>
</body>
</html>
""";
}

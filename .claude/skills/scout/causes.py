"""Compare a tuning entry's root causes with the bar (scout skill, step 5, ADR 0201).

Usage: python3 -I causes.py <quelvo repo> <results.json> <entry>

Keys errors by root cause with the same rules as evals/Quelvo.Evals/RootCauses.cs (Of): keep the two in step when
RootCauses.cs changes. Reports the bar's causes the entry shares, the causes in other entries but under the bar, and
the causes new to the eval, each with error counts. Refuses entries in evals/manifests/holdout.json: for those it
prints totals only (ADR 0215).
"""
import collections, json, os, re, sys

repo, results, entry = sys.argv[1:4]


def simple(n):
    n = n.split("<")[0]
    return n[n.rfind(".") + 1:]


PATTERNS = {
    "CS7069": r"^Reference to type '([^']+)' claims",
    "CS0234": r"^The type or namespace name '([^']+)' does not exist in the namespace '([^']+)'",
    "type": r"^The (?:type or namespace name|type|non-generic type or method) '([^']+)'",
    "CS0103": r"^The name '([^']+)' does not exist",
    "CS1503": r"cannot convert from '[^']+' to '([^']+)'",
    "CS1929": r"requires a receiver of type '([^']+)'",
    "member": r"^'([^']+)' does not contain a definition for '([^']+)'",
}


def cause(code, message):
    k = {"CS0246": "type", "CS0012": "type", "CS0308": "type", "CS1061": "member", "CS0117": "member"}.get(code, code)
    m = re.search(PATTERNS[k], message) if k in PATTERNS else None
    if not m: return f"{code}: {message}"
    if code in ("CS7069", "CS0012"): return f"{simple(m[1])} (in a compiled reference)"
    if code == "CS0234": return f"{m[2]}.{simple(m[1])}"
    if k == "member": return f"{simple(m[1])}.{m[2]}"
    return simple(m[1])


def causes(summary, names):
    c = collections.defaultdict(lambda: [set(), 0])
    for s in summary["scores"]:
        if s["name"] not in names: continue
        r = s["result"]
        for e in r.get("buildErrors") or []:
            x = c[cause(e["code"], e["message"])]; x[0].add(s["name"]); x[1] += 1
        for g in (r.get("hidden") or {}).get("groups") or []:
            x = c[cause(g["code"], g["message"])]; x[0].add(s["name"]); x[1] += g["count"]
    return c


run = json.load(open(results, encoding="utf-8"))
score = next(s for s in run["scores"] if s["name"] == entry)
holdout = json.load(open(os.path.join(repo, "evals/manifests/holdout.json"), encoding="utf-8"))
if any(e["name"] == entry for e in holdout["entries"]):
    r = score["result"]
    print(f"{entry} (holdout, totals only): builds {r['built']}; build errors {len(r.get('buildErrors') or [])}; "
          f"hidden {(r.get('hidden') or {}).get('total', 0)}")
    sys.exit(0)
manifest = json.load(open(os.path.join(repo, "evals/manifests/corpus.json"), encoding="utf-8"))
common = {e["name"] for e in manifest["entries"] if e.get("commonShapes")}
baseline = json.load(open(os.path.join(repo, "evals/baselines/corpus.json"), encoding="utf-8"))
bar = {k: v for k, v in causes(baseline, common).items() if len(v[0]) >= 3}
everywhere = causes(baseline, {s["name"] for s in baseline["scores"]})
mine = causes(run, {entry})
shared = sorted(((v[1], k, len(bar[k][0])) for k, v in mine.items() if k in bar), reverse=True)
under = sorted(((v[1], k, sorted(everywhere[k][0])) for k, v in mine.items() if k in everywhere and k not in bar), reverse=True)
new = sorted(((v[1], k) for k, v in mine.items() if k not in everywhere), reverse=True)
print(f"{entry}: {len(mine)} causes, {sum(v[1] for v in mine.values())} errors; the bar has {len(bar)} causes")
print(f"shares {len(shared)} bar causes, {sum(x[0] for x in shared)} errors:")
for n, k, e in shared[:25]: print(f"  {n:5}  {k}  (bar: {e} of {len(common)})")
print(f"in other entries, under the bar: {len(under)} causes, {sum(x[0] for x in under)} errors:")
for n, k, e in under[:15]: print(f"  {n:5}  {k[:110]}  ({', '.join(e)})")
print(f"new to the eval: {len(new)} causes, {sum(x[0] for x in new)} errors (cluster them before filing: many share one root):")
for n, k in new[:40]: print(f"  {n:5}  {k[:110]}")

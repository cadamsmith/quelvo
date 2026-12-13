"""Find candidate apps on GitHub (scout skill, step 1).

Usage: python3 -I find.py <quelvo repo> <out.json>

Runs GitHub code and repo searches through `gh`, fetches each repo's metadata in bulk, and keeps repos with at least
5 stars, a licence on the skill's list, not a fork, and a push after 2016. Skips repos in seen.txt and flags repos
whose name docs/corpus.md mentions. Writes all kept repos, most stars first, for the agent to read and choose from:
the filter can't tell a real app from a sample, a library or a template. Code-search hits (real evidence of MVC 5 or
Web Forms) come first; repos whose description mentions .NET Core are flagged and listed after the rest.
Only GitHub metadata is read: nothing is downloaded.
"""
import json, os, re, subprocess, sys, time

ALLOWED = {"MIT", "Apache-2.0", "BSD-2-Clause", "BSD-3-Clause", "MS-PL", "MS-RL", "GPL-2.0", "GPL-3.0", "AGPL-3.0",
           "NOASSERTION"}  # NOASSERTION: GitHub couldn't classify it; read the licence file in vetting
CODE_QUERIES = [
    'Microsoft.AspNet.Mvc version="5 filename:packages.config',
    'EntityFramework version="6 Microsoft.AspNet.Mvc filename:packages.config',
    'Microsoft.AspNet.WebApi version="5 Microsoft.AspNet.Mvc filename:packages.config',
    'System.Web.UI.Page language:C# extension:cs',
    '<%@ Page CodeBehind extension:aspx',
    'Microsoft.AspNet.Web.Optimization.WebForms filename:packages.config',
    'Microsoft.AspNet.FriendlyUrls filename:packages.config',
]
REPO_QUERIES = [
    "asp.net mvc 5", "aspnet mvc entity framework", "asp.net webforms", "web forms cms", "asp.net mvc cms",
    "asp.net mvc ecommerce", "asp.net mvc forum", "asp.net mvc wiki", "asp.net mvc blog", "asp.net mvc helpdesk",
    "asp.net mvc issue tracker", "asp.net mvc inventory", "topic:aspnet-mvc", "topic:asp-net-mvc", "topic:webforms",
    "topic:aspnet-webforms", "topic:asp-net-mvc-5",
]


def gh(*args):
    r = subprocess.run(["gh", *args], capture_output=True, text=True)
    return r.stdout


repo_dir, out = sys.argv[1], sys.argv[2]
seen = set()
with open(os.path.join(os.path.dirname(os.path.abspath(__file__)), "seen.txt"), encoding="utf-8") as f:
    for line in f:
        if line.strip() and not line.startswith("#"):
            seen.add(line.split()[0].lower())
with open(os.path.join(repo_dir, "docs", "corpus.md"), encoding="utf-8") as f:
    corpus_words = {re.sub(r"[^a-z0-9]", "", w) for w in re.split(r"[\s/()`,;:|\[\]]+", f.read().lower())}

names, code_hits = set(), set()
for q in CODE_QUERIES:
    for page in (1, 2, 3):
        o = gh("api", "-X", "GET", "search/code", "-f", f"q={q}", "-f", "per_page=100", "-f", f"page={page}",
               "--jq", ".items[].repository.full_name")
        names |= set(o.split()); code_hits |= set(o.split())
        time.sleep(7)  # code search allows about 10 requests a minute
for q in REPO_QUERIES:
    for window in ("pushed:2016-01-01..2019-12-31", "pushed:>=2020-01-01"):
        o = gh("search", "repos", q, window, "--language=C#", "--stars=>=5", "--limit", "100", "--json", "fullName",
               "--jq", ".[].fullName")
        names |= set(o.split())
print(f"{len(names)} repos from search", file=sys.stderr)

meta = []
names = sorted(names)
for i in range(0, len(names), 50):
    parts = []
    for j, n in enumerate(names[i:i + 50]):
        owner, name = n.split("/", 1)
        parts.append(f"r{j}: repository(owner:{json.dumps(owner)}, name:{json.dumps(name)}) {{ nameWithOwner "
                     "stargazerCount forkCount isFork isArchived pushedAt licenseInfo{spdxId} description "
                     "defaultBranchRef{name target{oid}} }")
    o = gh("api", "graphql", "-f", "query={" + "\n".join(parts) + "}")
    meta += [v for v in ((json.loads(o) if o else {}).get("data") or {}).values() if v]

kept, counts = [], {"total": len(meta), "seen": 0, "fewStars": 0, "licence": 0, "fork": 0, "old": 0}
for r in meta:
    lic = (r["licenseInfo"] or {}).get("spdxId")
    if r["nameWithOwner"].lower() in seen: counts["seen"] += 1; continue
    if r["stargazerCount"] < 5: counts["fewStars"] += 1; continue
    if lic not in ALLOWED: counts["licence"] += 1; continue
    if r["isFork"]: counts["fork"] += 1; continue
    if r["pushedAt"] < "2016": counts["old"] += 1; continue
    short = re.sub(r"[^a-z0-9]", "", r["nameWithOwner"].split("/")[1].lower())
    kept.append({"repo": r["nameWithOwner"], "stars": r["stargazerCount"], "forks": r["forkCount"], "licence": lic,
                 "pushed": r["pushedAt"][:10], "archived": r["isArchived"],
                 "head": ((r["defaultBranchRef"] or {}).get("target") or {}).get("oid"),
                 "evidence": "code" if r["nameWithOwner"] in code_hits else "repo search",
                 "mentionsCore": bool(re.search(r"\.net ?core|asp\.net ?core|\.net ?[5-9]\b|\.net ?1[0-9]\b|blazor", r["description"] or "", re.I)),
                 "mentionedInCorpusDoc": len(short) >= 8 and short in corpus_words,
                 "description": (r["description"] or "")[:120]})
kept.sort(key=lambda r: (r["evidence"] != "code", r["mentionsCore"], -r["stars"]))
json.dump({"funnel": counts | {"kept": len(kept)}, "candidates": kept}, open(out, "w", encoding="utf-8"), indent=1)
print(json.dumps(counts | {"kept": len(kept)}))
for r in kept:
    flag = (" [named in docs/corpus.md]" if r["mentionedInCorpusDoc"] else "") + (" [mentions .NET Core]" if r["mentionsCore"] else "")
    print(f'{r["stars"]:5} {r["evidence"][:4]} {r["repo"]} {r["licence"]} {r["pushed"]}{flag} | {r["description"][:70]}')

"""Vet downloaded candidates (scout skill, step 2, ADR 0205). Reads files only; prints no secret values.

Usage: python3 -I vet.py <downloads dir> <out.json>

<downloads dir> holds one folder per candidate, each the tarball of the pinned commit. For each it records:
- licence files at the root and the README's licence lines;
- every package (packages.config and PackageReference, either attribute order);
- every committed .dll/.exe outside a packages/ folder, and whether a project references it (HintPath). A referenced
  binary must be traced or the candidate stops; an unreferenced one may be left out on import;
- committed packages/ folders, databases, publish profiles and keys;
- secret and personal-data leads in code, config, JSON, views and SQL, as counts by kind and file, with a value's kind
  and length but never the value;
- C# lines, MVC versions, target frameworks, .aspx/.vbproj/.svc counts.
"""
import json, os, re, sys

TEXT = (".cs", ".csproj", ".vbproj", ".cshtml", ".aspx", ".ascx", ".master", ".config", ".json", ".xml", ".sql", ".js", ".ps1", ".cmd",
        ".bat", ".txt", ".md", ".settings", ".pubxml")
RISKY = (".mdf", ".ldf", ".bak", ".sqlite", ".db", ".sdf", ".pfx", ".p12", ".snk", ".key", ".pem", ".pubxml",
         ".publishsettings")
LEADS = {
    "connection-password": r"(?:Password|Pwd)\s*=\s*([^;\"'<\s]{3,})",
    "secret-assignment": r"(?:secret|apikey|api_key|appsecret|accesskey|AccountKey|EncodingAESKey|token)\w*\s*[=:]\s*\"([^\"]{8,})\"",
    "config-secret": r"key=\"[^\"]*(?:password|secret|apikey|token)[^\"]*\"\s+value=\"([^\"]+)\"",
    "aws-key": r"\b(AKIA[0-9A-Z]{16})\b",
    "aliyun-key": r"\b(LTAI[0-9A-Za-z]{12,20})\b",
    "wechat-appid": r"\b(wx[0-9a-f]{16})\b",
    "instrumentation-key": r"(?i:instrumentationKey)\W{0,4}([0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12})",
    "private-key":r"(-----BEGIN [A-Z ]*PRIVATE KEY-----)",
    "phone-cn": r"(?<![\d.])(1[3-9]\d{9})(?![\d.])",
    # anchored and bounded: an unanchored [\w.+-]+@ goes quadratic on long runs without an @ (a 1.3 MB SQL dump took minutes)
    "email": r"(?<![\w.+-])[\w.+-]{1,64}@((?!example\.)[\w-]+\.(?:com|net|org|cn|io|co\.uk|de|fr|nl|be|it))\b",
}


def kind(value):
    if re.match(r"^[\[{$<*]|^x+$|your|example|change|placeholder", value, re.I): return "placeholder"
    if re.search(r"[().+{}]", value) or re.fullmatch(r"[A-Za-z_]\w*", value): return "code"
    return f"literal({len(value)})"


root, out = sys.argv[1], sys.argv[2]
report = {}
for app in sorted(os.listdir(root)):
    base = os.path.join(root, app)
    if not os.path.isdir(base): continue
    r = {"licenceFiles": [], "readmeLicenceLines": [], "packages": set(), "binaries": [], "packagesFolders": [],
         "risky": [], "leads": {}, "csLines": 0, "mvc": set(), "frameworks": set(), "aspx": 0, "vbproj": 0, "svc": 0}
    hints = set()
    for dp, dirs, fns in os.walk(base):
        rel = os.path.relpath(dp, base)
        if os.path.basename(dp).lower() == "packages" and any(d.count(".") >= 2 for d in dirs):
            r["packagesFolders"].append(rel); dirs[:] = []; continue
        for f in fns:
            p, fl, relf = os.path.join(dp, f), f.lower(), os.path.normpath(os.path.join(rel, f))
            if rel == "." and fl.startswith(("licen", "copying")): r["licenceFiles"].append(f)
            if fl.endswith((".dll", ".exe")): r["binaries"].append(relf)
            if fl.endswith(RISKY) or fl == "thumbs.db": r["risky"].append(relf)
            if fl.endswith((".aspx", ".ascx")): r["aspx"] += 1
            if fl.endswith(".vbproj"): r["vbproj"] += 1
            if fl.endswith(".svc"): r["svc"] += 1
            if not fl.endswith(TEXT) or fl.endswith(".min.js") or os.path.getsize(p) > 3_000_000: continue
            t = open(p, encoding="utf-8", errors="ignore").read()
            if rel == "." and fl.startswith("readme"):
                r["readmeLicenceLines"] += [l.strip()[:200] for l in t.splitlines() if re.search(r"licen[cs]e|MIT|GPL|Apache|商用|授权", l, re.I)][:5]
            if fl == "packages.config":
                for m in re.finditer(r"<package\b[^>]*>", t):
                    i, v = re.search(r'id="([^"]+)"', m[0]), re.search(r'version="([^"]+)"', m[0])
                    if i and v: r["packages"].add((i[1], v[1]))
            if fl.endswith(".csproj"):
                for m in re.finditer(r"<PackageReference\b[^>]*?(?:/>|>.*?</PackageReference>)", t, re.S):
                    i = re.search(r'Include="([^"]+)"', m[0]); v = re.search(r'Version="([^"]+)"|<Version>([^<]+)', m[0])
                    if i and v: r["packages"].add((i[1], v[1] or v[2]))
                hints |= {h.replace("\\", "/").split("/")[-1].lower() for h in re.findall(r"<HintPath>([^<]+)", t)}
                r["frameworks"] |= set(re.findall(r"<TargetFrameworks?(?:Version)?>([^<]+)", t))
            if fl.endswith(".cs"): r["csLines"] += t.count("\n")
            for k, pat in LEADS.items():
                for m in re.finditer(pat, t, re.I if k in ("connection-password", "secret-assignment", "config-secret") else 0):
                    if k == "secret-assignment" and re.fullmatch(r"[0-9a-f]{16}", m[1]): continue  # publicKeyToken
                    label = m[1] if k == "email" else kind(m[1]) if k in ("connection-password", "secret-assignment", "config-secret") else "match"
                    key = f"{k} {label} in {relf}"
                    r["leads"][key] = r["leads"].get(key, 0) + 1
    r["mvc"] = sorted({v for i, v in r["packages"] if i == "Microsoft.AspNet.Mvc"})
    r["binaries"] = [{"path": b, "referenced": os.path.basename(b).lower() in hints} for b in sorted(r["binaries"])]
    r["packages"] = sorted(r["packages"]); r["frameworks"] = sorted(r["frameworks"])
    # leads worth a look: drop placeholders and code
    r["leads"] = {k: v for k, v in sorted(r["leads"].items()) if " placeholder " not in k and " code " not in k}
    report[app] = r
    refd = sum(b["referenced"] for b in r["binaries"])
    print(f"== {app}: {r['csLines']} C# lines; MVC {r['mvc'] or 'none'}; {r['frameworks']}; packages {len(r['packages'])}; "
          f"binaries {len(r['binaries'])} ({refd} referenced); packages/ folders {len(r['packagesFolders'])}; risky {len(r['risky'])}; "
          f"aspx {r['aspx']} vbproj {r['vbproj']} svc {r['svc']}; licence {r['licenceFiles']}; leads {len(r['leads'])}")
json.dump(report, open(out, "w", encoding="utf-8"), indent=1, ensure_ascii=False)

"""Check every package's licence on nuget.org (scout skill, step 2, ADR 0205).

Usage: python3 -I nuget_licences.py <vet.json> [app ...]

For each app in vet.json (all by default), looks up each package id and version on nuget.org, trying the version as
written and then normalised (1.0 -> 1.0.0, 1.0.0.0 -> 1.0.0), and groups the packages by licence:
- ok: an OSS expression or a known OSS licence URL;
- microsoft-eula: Microsoft's .NET Library, ASP.NET or similar EULA, accepted by ADR 0205's imports;
- licence-link: a link to a project's own licence file (LICENSE, license.html); open it once to confirm;
- review: anything else, including no licence metadata and not found. Trace each to its project's licence by hand;
  a noncommercial, proprietary or unknown licence stops the candidate.
"""
import json, re, sys, urllib.request, concurrent.futures as cf

OSS = re.compile(r"MIT|Apache|BSD|MS-PL|MS-RL|ms-pl|ms-rl|GPL|Unlicense|ISC|Zlib|PostgreSQL|opensource\.org|"
                 r"licenses\.nuget\.org|mit-license|apache\.org/licenses|jquery\.org/license|LICENSE-MIT", re.I)
MICROSOFT = re.compile(r"microsoft\.com/.*eula|NET_Library_EULA|go\.microsoft\.com/fwlink|aka\.ms/deprecateLicenseUrl|"
                       r"dotnet_library_license|github\.com/(dotnet|aspnet|Azure|microsoft)/", re.I)


LINK = re.compile(r"/licen[cs]e(\.(md|txt|html?))?$|/LICENSE[^/]*$", re.I)


def norm(v):
    core, _, pre = v.partition("-")
    parts = core.split(".")
    while len(parts) < 3: parts.append("0")
    if len(parts) == 4 and parts[3] == "0": parts = parts[:3]
    return ".".join(str(int(x)) for x in parts) + (f"-{pre}" if pre else "")


def lookup(pair):
    pid, ver = pair
    for v in dict.fromkeys((ver.lower(), norm(ver).lower())):
        try:
            x = urllib.request.urlopen(f"https://api.nuget.org/v3-flatcontainer/{pid.lower()}/{v}/{pid.lower()}.nuspec",
                                       timeout=30).read().decode("utf-8", "ignore")
        except Exception:
            continue
        lic = re.search(r"<license[^>]*>([^<]+)</license>", x); url = re.search(r"<licenseUrl>([^<]+)</licenseUrl>", x)
        project = re.search(r"<projectUrl>([^<]+)</projectUrl>", x)
        text = " ".join(m[1] for m in (lic, url) if m)
        return text or f"none (project: {project[1] if project else 'unknown'})"
    return "not found on nuget.org"


vet = json.load(open(sys.argv[1], encoding="utf-8"))
apps = sys.argv[2:] or list(vet)
pairs = sorted({tuple(p) for a in apps for p in vet[a]["packages"]})
licences = dict(zip(pairs, cf.ThreadPoolExecutor(16).map(lookup, pairs)))
for app in apps:
    groups = {"ok": {}, "microsoft-eula": {}, "licence-link": {}, "review": {}}
    for pid, ver in vet[app]["packages"]:
        l = licences[(pid, ver)]
        g = ("review" if l.startswith(("none", "not found"))
             else "microsoft-eula" if MICROSOFT.search(l) and not re.search(r"MIT|Apache", l)
             else "ok" if OSS.search(l)
             else "licence-link" if LINK.search(l) else "review")
        groups[g].setdefault(l, []).append(f"{pid}@{ver}")
    print(f"== {app}: " + ", ".join(f"{g} {sum(map(len, v.values()))}" for g, v in groups.items()))
    for g in ("review", "licence-link", "microsoft-eula", "ok"):
        for l, ps in sorted(groups[g].items()):
            print(f"  [{g}] {l} <= {', '.join(ps)}")

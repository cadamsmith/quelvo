"""Check an imported folder against upstream, byte for byte (scout skill, step 5).

Usage: python3 -I verify_import.py <imported folder> <owner/repo> <commit>

Hashes every file in <imported folder> as a git blob and compares it with upstream's tree at <commit> (GitHub API).
Prints mismatches, files that aren't upstream, and what upstream has that wasn't taken, grouped, for UPSTREAM.md's
"Not taken" list. Exits 1 on any mismatch or extra file. UPSTREAM.md itself is expected to be extra.
"""
import collections, hashlib, json, os, subprocess, sys

folder, repo, commit = sys.argv[1:4]
tree = json.loads(subprocess.run(["gh", "api", f"repos/{repo}/git/trees/{commit}?recursive=1"],
                                 capture_output=True, text=True, check=True).stdout)
if tree.get("truncated"):
    sys.exit("upstream tree is truncated by the API: compare against a blobless clone instead (pin.py's)")
upstream = {i["path"]: i["sha"] for i in tree["tree"] if i["type"] == "blob"}
local = {}
for dp, _, fns in os.walk(folder):
    for f in fns:
        p = os.path.join(dp, f); data = open(p, "rb").read()
        local[os.path.relpath(p, folder).replace(os.sep, "/")] = hashlib.sha1(b"blob %d\0" % len(data) + data).hexdigest()
bad = [p for p in local if p in upstream and upstream[p] != local[p]]
extra = [p for p in local if p not in upstream and p != "UPSTREAM.md"]
missing = sorted(set(upstream) - set(local))
print(f"{folder}: {len(local)} files; upstream {len(upstream)}; mismatched {len(bad)}; extra {len(extra)}; not taken {len(missing)}")
for p in bad: print("  MISMATCH", p)
for p in extra: print("  EXTRA", p)
groups = collections.Counter(p.split("/")[0] + "/" if "/" in p and p.split("/")[0].lower() == "packages"
                             else os.path.basename(p) if os.path.basename(p).startswith(".git") else p for p in missing)
for k, n in groups.most_common(): print(f"  not taken: {k} ({n})")
sys.exit(1 if bad or extra else 0)

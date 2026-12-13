"""Choose the commit to pin for a candidate (scout skill, step 1).

Usage: python3 -I pin.py <scratch dir> <owner/repo> [branch]

Makes a blobless, no-checkout clone under <scratch dir>/history/<repo> (trees and commits only; nothing is checked
out, no hooks or filters run), then walks the first-parent history of the default branch:
- if the head still has a packages.config, the head is the pin;
- otherwise the pin is the parent of the newest first-parent commit that left the tree with no packages.config: the
  last commit before the move to PackageReference or ASP.NET Core.
Prints the pin, its date, the MVC and target-framework versions it names, and whether it has .aspx pages, .vbproj
files or .svc services. Reading a blob fetches it from GitHub; nothing in the repo is run.
"""
import os, re, subprocess, sys

scratch, repo = sys.argv[1], sys.argv[2]
dest = os.path.join(scratch, "history", repo.replace("/", "__"))


def git(*args):
    return subprocess.run(["git", "-C", dest, "-c", "core.hooksPath=/dev/null", *args],
                          capture_output=True, text=True).stdout


if not os.path.isdir(dest):
    os.makedirs(os.path.dirname(dest), exist_ok=True)
    subprocess.run(["git", "clone", "--quiet", "--filter=blob:none", "--no-checkout", "--single-branch",
                    *(["--branch", sys.argv[3]] if len(sys.argv) > 3 else []),
                    f"https://github.com/{repo}.git", dest], check=True,
                   env={**os.environ, "GIT_LFS_SKIP_SMUDGE": "1", "GIT_TERMINAL_PROMPT": "0"})


def files(commit):
    return git("ls-tree", "-r", "--name-only", commit).splitlines()


def has_pc(commit):
    return any(p.endswith("packages.config") for p in files(commit))


commits = git("rev-list", "--first-parent", "HEAD").split()
pin = None
if has_pc(commits[0]):
    pin = commits[0]
else:
    # newest first; find the first commit (going back) that has packages.config
    lo, hi = 0, len(commits) - 1
    if not has_pc(commits[hi]) and not any(has_pc(c) for c in commits[::max(1, len(commits) // 50)]):
        print(f"{repo}: no packages.config anywhere on the first-parent history ({len(commits)} commits)")
        sys.exit(1)
    # binary search assumes one switch on first-parent history; verified below by checking the pin's child
    while hi - lo > 1:
        mid = (lo + hi) // 2
        if has_pc(commits[mid]): hi = mid
        else: lo = mid
    pin = commits[hi]
    child = commits[hi - 1]
    print(f"next commit {child[:9]} has packages.config: {has_pc(child)} (should be False)")

paths = files(pin)
date = git("show", "-s", "--format=%cs %s", pin).strip()
mvc, tfm = set(), set()
for p in paths:
    if p.endswith("packages.config"):
        mvc |= set(re.findall(r'id="Microsoft\.AspNet\.Mvc"\s+version="([^"]+)"', git("show", f"{pin}:{p}")))
    if p.endswith(".csproj"):
        tfm |= set(re.findall(r"<TargetFrameworkVersion>([^<]+)", git("show", f"{pin}:{p}")))
count = lambda suffix: sum(1 for p in paths if p.lower().endswith(suffix))
print(f"{repo}: pin {pin} ({date[:10]}) {date[11:][:60]!r}")
print(f"  MVC {sorted(mvc) or 'none'}; frameworks {sorted(tfm) or 'none'}; packages.config {count('packages.config')}; "
      f".csproj {count('.csproj')}; .aspx {count('.aspx')}; .vbproj {count('.vbproj')}; .svc {count('.svc')}")

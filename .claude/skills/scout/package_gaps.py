"""Aggregate quelvo scan --json results across scouted apps (ADR 0215).

Usage: python3 -I package_gaps.py <quelvo repo> <scan1.json> [scan2.json ...]

Prints, across the apps scanned, how many apps restore each package that no file in src/Quelvo.Codemods or
src/Quelvo.Analysis names (a package Quelvo knows nothing about), and how many apps hit each scan rule. Only package
ids, rule ids and counts: nothing from the apps' code.
"""
import json
import os
import sys
from collections import defaultdict

repo, scans = sys.argv[1], sys.argv[2:]
known_text = []
for folder in ("src/Quelvo.Codemods", "src/Quelvo.Analysis"):
    for dirpath, _, files in os.walk(os.path.join(repo, folder)):
        for name in files:
            if name.endswith(".cs"):
                with open(os.path.join(dirpath, name), encoding="utf-8") as f:
                    known_text.append(f.read())
known = "\n".join(known_text)

packages = defaultdict(set)
rules = defaultdict(set)
for path in scans:
    with open(path, encoding="utf-8") as f:
        scan = json.load(f)
    app = os.path.splitext(os.path.basename(path))[0]
    for project in scan["inventory"]["projects"]:
        for package in project.get("packages", []):
            packages[package["id"]].add(app)
    for finding in scan.get("findings", []):
        rules[f'{finding["ruleId"]} {finding["title"]}'].add(app)

print(f"{len(scans)} app(s) scanned\n")
print("Packages no codemod or scan rule names, by apps restoring them:")
unknown = sorted(((len(a), p) for p, a in packages.items() if f'"{p}"' not in known), key=lambda x: (-x[0], x[1]))
for count, package in unknown[:40]:
    print(f"  {count:3}  {package}")
print("\nScan rules hit, by apps:")
for count, rule in sorted(((len(a), r) for r, a in rules.items()), key=lambda x: (-x[0], x[1])):
    print(f"  {count:3}  {rule}")

import re
import sys
from pathlib import Path

import yaml

root = Path(r"C:\Users\CHX\Documents\deepseek-harness\default-workspace\padscreen")

for rel in (".github/workflows/build-ios.yml", ".github/workflows/build-windows.yml", "clients/ios/project.yml"):
    try:
        doc = yaml.safe_load((root / rel).read_text(encoding="utf-8"))
        print(f"[parse ok] {rel} -> {type(doc).__name__}")
    except Exception as exc:  # noqa: BLE001
        print(f"[parse FAIL] {rel}: {exc}")
        sys.exit(1)

wf = yaml.safe_load((root / ".github/workflows/build-ios.yml").read_text(encoding="utf-8"))
print("top-level keys:", list(wf.keys()))
job = wf["jobs"]["build"]
print("runs-on:", job["runs-on"])
for i, step in enumerate(job["steps"]):
    wd = step.get("working-directory")
    run = step.get("run") or ""
    paths = re.findall(r"(?:clients/ios|ipad)[^\s\"'`)]*", run)
    with_opts = step.get("with") or {}
    if with_opts.get("path"):
        paths.append(with_opts["path"])
    print(f"{i}: {step.get('name')!r} wd={wd!r} paths={paths}")
    if wd is not None and not (root / wd).is_dir():
        print("   !! working-directory does not exist:", wd)
    for p in paths:
        if "*" in p or p.endswith((".log", ".ipa")):
            continue
        if not (root / p).exists():
            print("   [note] not present in working tree:", p)

print("\nrelative path references in workflow not under clients/ios:")
text = (root / ".github/workflows/build-ios.yml").read_text(encoding="utf-8")
for m in re.finditer(r"^\s*(?:path:|working-directory:)\s*(\S+)", text, re.M):
    value = m.group(1)
    if not value.startswith("clients/ios"):
        print("  ", value)
print("done")

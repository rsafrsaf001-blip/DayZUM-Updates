from __future__ import annotations
import hashlib
import json
import re
import os
import subprocess
from pathlib import Path
from datetime import datetime, timezone

ROOT = Path(__file__).resolve().parents[1]
MANIFEST = ROOT / "SOURCE_MANIFEST.json"
TRACKED_ROOTS = ("src/DayZUM.V5", "Tests", "Scripts", "Docs", ".github")
TRACKED_ROOT_FILES = ("README.md", "RUN_V5.bat", "OPEN_V5.bat")
EXCLUDED_PARTS = {"bin", "obj", "__pycache__", ".git"}

def sha256(path: Path) -> str:
    digest = hashlib.sha256()
    with path.open("rb") as stream:
        for block in iter(lambda: stream.read(1024 * 1024), b""):
            digest.update(block)
    return digest.hexdigest()

files: list[str] = []
hashes: list[dict[str, object]] = []
seen: set[str] = set()
for relative_root in TRACKED_ROOTS:
    folder = ROOT / relative_root
    if not folder.exists():
        continue
    for path in sorted(folder.rglob("*")):
        if not path.is_file() or any(part in EXCLUDED_PARTS for part in path.parts):
            continue
        relative = path.relative_to(ROOT).as_posix()
        if relative == "SOURCE_MANIFEST.json" or relative in seen:
            continue
        seen.add(relative)
        files.append(relative)
        hashes.append({"path": relative, "bytes": path.stat().st_size, "sha256": sha256(path)})
for name in TRACKED_ROOT_FILES:
    path = ROOT / name
    if path.is_file() and name not in seen:
        seen.add(name)
        files.append(name)
        hashes.append({"path": name, "bytes": path.stat().st_size, "sha256": sha256(path)})

existing: dict[str, object] = {}
if MANIFEST.exists():
    try:
        previous = json.loads(MANIFEST.read_text(encoding="utf-8"))
        if isinstance(previous, dict):
            existing = {k: v for k, v in previous.items() if k not in {"files", "hashes", "schemaVersion", "projectVersion", "generatedUtc", "fileCount", "sourceFileCount", "staticCheckCount"}}
    except (OSError, json.JSONDecodeError):
        existing = {}

verify_script = ROOT / "Tests" / "verify_source.py"
static_check_count = 0
if verify_script.exists():
    env = os.environ.copy()
    env["DAYZUM_COUNT_ONLY"] = "1"
    result = subprocess.run([os.sys.executable, str(verify_script)], cwd=ROOT, env=env,
                            capture_output=True, text=True, timeout=120)
    match = re.search(r"STATIC_CHECK_COUNT=(\d+)", result.stdout)
    if result.returncode != 0 or not match:
        raise SystemExit("Could not calculate the executed static assertion count from verify_source.py\n" + result.stdout + result.stderr)
    static_check_count = int(match.group(1))
manifest = {
    **existing,
    "schemaVersion": 1,
    "projectVersion": "5.1.1.1",
    "generatedUtc": datetime.now(timezone.utc).isoformat(),
    "fileCount": len(files),
    "sourceFileCount": len(files),
    "staticCheckCount": static_check_count,
    "files": files,
    "hashes": hashes,
}
MANIFEST.write_text(json.dumps(manifest, ensure_ascii=False, indent=2) + "\n", encoding="utf-8")
print(f"Source manifest updated: {len(files)} files, {static_check_count} static checks")

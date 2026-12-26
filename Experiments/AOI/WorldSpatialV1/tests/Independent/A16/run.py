#!/usr/bin/env python3
"""A16 independent acceptance runner: real Release product run + removable fault arms + evidence/hash/receipt."""
from __future__ import annotations
import hashlib
import json
import os
from pathlib import Path
import subprocess
import sys
from datetime import datetime, timezone

HERE = Path(__file__).resolve().parent
ROOT = HERE.parents[5]
PROJECT = HERE / "Independent.csproj"
EVIDENCE = HERE / "evidence"
FAULTS = {
    "height-ignore": "o03.ySensitive.outside",
    "ignore-incomplete-coverage": "o03.incomplete.decision",
    "build-on-proof": "o03.proof.inside.noBodyBuild",
    "stale-view-cache": "o03.turn.result",
    "stale-static-cache": "o03.static.geometryInvalidates",
}
PRODUCT_FILES = [
    "Experiments/AOI/WorldSpatialV1/Precision/WorldSpatial.A16.csproj",
    "Experiments/AOI/WorldSpatialV1/Precision/PrecisionTypes.cs",
    "Experiments/AOI/WorldSpatialV1/Precision/BoxPrecisionView.cs",
    "Experiments/AOI/WorldSpatialV1/Precision/LocalPrecisionEvaluator.cs",
    "Experiments/AOI/WorldSpatialV1/Precision/SelfTest/NuGet.Config",
    "Experiments/AOI/WorldSpatialV1/Precision/SelfTest/SelfTest.csproj",
    "Experiments/AOI/WorldSpatialV1/Precision/SelfTest/Program.cs",
]
SUITE_FILES = [
    "Experiments/AOI/WorldSpatialV1/tests/Independent/A16/Independent.csproj",
    "Experiments/AOI/WorldSpatialV1/tests/Independent/A16/NuGet.Config",
    "Experiments/AOI/WorldSpatialV1/tests/Independent/A16/Program.cs",
    "Experiments/AOI/WorldSpatialV1/tests/Independent/A16/ReferenceOracle.cs",
    "Experiments/AOI/WorldSpatialV1/tests/Independent/A16/CASES.md",
    "Experiments/AOI/WorldSpatialV1/tests/Independent/A16/run.py",
]

def sha256(path: Path) -> str:
    return hashlib.sha256(path.read_bytes()).hexdigest()

def parse_jsonl(text: str):
    rows = []
    for line in text.splitlines():
        line = line.strip()
        if line:
            rows.append(json.loads(line))
    return rows

def run_arm(fault: str, build: bool):
    cmd = ["dotnet", "run", "--project", str(PROJECT), "-c", "Release"]
    if not build:
        cmd += ["--no-build", "--"]
        cmd.append(fault)
    env = os.environ.copy()
    env["DOTNET_NOLOGO"] = "1"
    proc = subprocess.run(cmd, cwd=str(ROOT), text=True, capture_output=True, env=env, timeout=180)
    return proc.returncode, proc.stdout, proc.stderr

def main() -> int:
    EVIDENCE.mkdir(exist_ok=True)
    started = datetime.now(timezone.utc).isoformat()
    runs = []
    clean_code, clean_out, clean_err = run_arm("none", True)
    clean_rows = parse_jsonl(clean_out)
    clean_result = next((r for r in clean_rows if r.get("kind") == "result"), None)
    clean_failed = [r["id"] for r in clean_rows if r.get("kind") == "assert" and not r.get("ok")]
    clean_ok = (clean_code == 0 and clean_result is not None and clean_result.get("fault") == "none"
                and clean_result.get("errors") == 0 and len(clean_failed) == 0
                and all(r.get("ok") for r in clean_rows if r.get("kind") == "assert"))
    (EVIDENCE / "none.jsonl").write_text(clean_out, encoding="utf-8")
    (EVIDENCE / "none.stderr.txt").write_text(clean_err, encoding="utf-8")
    runs.append({
        "fault": "none", "expectedRed": None, "actualRed": clean_failed,
        "checks": clean_result.get("checks") if clean_result else len(clean_rows),
        "exit": clean_code, "log": "none.jsonl", "sha": sha256(EVIDENCE / "none.jsonl"), "ok": clean_ok,
    })
    for fault, expected_red in FAULTS.items():
        code, out, err = run_arm(fault, False)
        rows = parse_jsonl(out)
        result = next((r for r in rows if r.get("kind") == "result"), None)
        asserts = {r.get("id"): r for r in rows if r.get("kind") == "assert"}
        failed = [i for i, r in asserts.items() if not r.get("ok")]
        red_row = asserts.get(expected_red)
        triggered = asserts.get("negativeControl." + fault + ".triggered")
        ok = (code == 3 and result is not None and result.get("fault") == fault
              and result.get("errors", 0) > 0 and red_row is not None and red_row.get("ok") is False
              and triggered is not None and triggered.get("ok") is True and expected_red in failed)
        (EVIDENCE / f"{fault}.jsonl").write_text(out, encoding="utf-8")
        (EVIDENCE / f"{fault}.stderr.txt").write_text(err, encoding="utf-8")
        runs.append({
            "fault": fault, "expectedRed": expected_red, "actualRed": failed,
            "checks": result.get("checks") if result else len(rows),
            "exit": code, "log": f"{fault}.jsonl", "sha": sha256(EVIDENCE / f"{fault}.jsonl"), "ok": ok,
        })
    finished = datetime.now(timezone.utc).isoformat()
    source_lines = []
    product_hashes = {}
    suite_hashes = {}
    for name in PRODUCT_FILES + SUITE_FILES:
        digest = sha256(ROOT / name)
        source_lines.append(f"{digest}  {name}")
        if name in PRODUCT_FILES:
            product_hashes[name] = digest
        else:
            suite_hashes[name] = digest
    (EVIDENCE / "source.sha256").write_text("\n".join(source_lines) + "\n", encoding="utf-8")
    log_lines = [f"{r['fault']} exit={r['exit']}" for r in runs]
    (EVIDENCE / "run.log").write_text("\n".join(log_lines) + "\n", encoding="utf-8")
    product_sha = hashlib.sha256("\n".join(f"{product_hashes[n]}  {n}" for n in PRODUCT_FILES).encode()).hexdigest()
    suite_sha = hashlib.sha256("\n".join(f"{suite_hashes[n]}  {n}" for n in SUITE_FILES).encode()).hexdigest()
    overall = all(r["ok"] for r in runs)
    receipt = {
        "suite": "A16",
        "task": "O03真精判与缓存｜观察执行席",
        "startedUtc": started,
        "finishedUtc": finished,
        "productSha": product_sha,
        "suiteSha": suite_sha,
        "sdk": subprocess.check_output(["dotnet", "--version"], text=True).strip(),
        "status": "PASS" if overall else "FAIL",
        "runs": runs,
        "evidence": {f: sha256(p) for f, p in sorted((p.name, p) for p in EVIDENCE.iterdir()
                                                         if p.is_file() and p.name not in ("receipt.json", "source.sha256", "run.log"))},
    }
    (EVIDENCE / "receipt.json").write_text(json.dumps(receipt, indent=2, ensure_ascii=False) + "\n", encoding="utf-8")
    print(json.dumps({"suite": "A16", "status": receipt["status"], "checks": runs[0]["checks"],
                      "runs": len(runs), "faults": len(FAULTS), "productSha": product_sha, "suiteSha": suite_sha}, ensure_ascii=False))
    return 0 if overall else 1

if __name__ == "__main__":
    sys.exit(main())

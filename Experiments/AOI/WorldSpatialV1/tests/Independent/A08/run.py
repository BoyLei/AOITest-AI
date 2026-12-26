#!/usr/bin/env python3
"""A08 independent black-box replay: lock product/dependency/suite hashes, run normal + withdrawable faults, record raw receipts."""
import argparse
import gzip
import hashlib
import json
import os
import subprocess
import sys
from datetime import datetime, timezone
from pathlib import Path

HERE = Path(__file__).resolve().parent
FAULTS = {
    "none": None,
    "hole-bbox": "M05.hole.fullBoxRejected",
    "expand-through-gap": "M02.rightBlocked.cell2NotMember",
    "stale-reservation": "reservation.oldInvalid",
    "predict-second-bucket": "M05.onlyActualThird.cell1Empty",
    "early-stop-migrate": "M04.earlyStop.cell1Empty",
    "register-half-write": "failure.invalidShape.membershipEmpty",
}
SUITE_NAMES = ["CASES.md", "Independent.csproj", "NuGet.Config", "Program.cs", "binding.json", "run.py"]


def digest(data):
    return hashlib.sha256(data).hexdigest()


def note(blob):
    return json.dumps(blob, ensure_ascii=False, sort_keys=True, indent=2) + "\n"


def manifest(names, root):
    return "".join(digest((root / name).read_bytes()) + "  " + name + "\n" for name in sorted(names))


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("--world-root", required=True, type=Path)
    parser.add_argument("--out", required=True, type=Path)
    parser.add_argument("--dotnet", default="dotnet")
    args = parser.parse_args()
    world = args.world_root.resolve()
    ws = world / "Experiments/AOI/WorldSpatialV1"
    if (ws / "tests/Independent/A08").resolve() != HERE:
        raise SystemExit("run.py must be run inside the matching world checkout")
    out = args.out.resolve()
    if out.exists():
        raise SystemExit("output directory must be new")
    out.mkdir(parents=True)
    guard = json.loads((HERE / "binding.json").read_text(encoding="utf-8"))
    if guard["suite"] != "A08":
        raise SystemExit("wrong suite")
    for names_key, sha_key in [("contractNames", "contractSha"), ("geometryNames", "geometrySha"), ("membershipNames", "membershipSha"), ("sources", "productSha")]:
        if digest(manifest(guard[names_key], ws).encode()) != guard[sha_key]:
            raise SystemExit("hash mismatch: " + sha_key)
    lock = (HERE / "SUITE.sha256").read_bytes()
    if lock != manifest(SUITE_NAMES[:-1], HERE).encode():
        raise SystemExit("suite leaves changed")
    suite_sha = digest(lock)
    env = {
        **os.environ,
        "DOTNET_NOLOGO": "1",
        "DOTNET_CLI_TELEMETRY_OPTOUT": "1",
        "DOTNET_GENERATE_ASPNET_CERTIFICATE": "false",
    }

    def proc(command):
        return subprocess.run(command, capture_output=True, env=env)

    sdk = proc([args.dotnet, "--version"])
    if sdk.returncode or not sdk.stdout.decode().strip().startswith("10."):
        raise SystemExit("wrong SDK or unavailable")
    receipt = {
        "suite": "A08",
        "status": "RUNNING",
        "sdk": sdk.stdout.decode().strip(),
        "contractSha": guard["contractSha"],
        "geometrySha": guard["geometrySha"],
        "membershipSha": guard["membershipSha"],
        "productSha": guard["productSha"],
        "suiteSha": suite_sha,
        "startedUtc": datetime.now(timezone.utc).isoformat(),
        "runs": [],
    }
    (out / "receipt.json").write_text(note(receipt), encoding="utf-8")
    build = proc([
        args.dotnet, "build", str(HERE / "Independent.csproj"), "-c", "Release",
        "--nologo", "-m:1", "-nr:false", "-p:UseSharedCompilation=false", "--verbosity", "minimal",
    ])
    build_text = (build.stdout + build.stderr).decode("utf-8", "replace")
    build_text = build_text.replace(str(world), "$WORLD").replace(str(Path.home()), "$HOME")
    (out / "build.log").write_text(build_text, encoding="utf-8")
    if build.returncode:
        receipt["status"] = "BUILD_FAIL"
        (out / "receipt.json").write_text(note(receipt), encoding="utf-8")
        raise SystemExit("build failed")
    dll = HERE / "bin/Release/net10.0/Independent.dll"
    if not dll.is_file():
        raise SystemExit("missing built test dll")
    normal_bytes = None
    for fault, target in FAULTS.items():
        got = proc([args.dotnet, str(dll), fault])
        raw = got.stdout
        name = fault + ".jsonl.gz"
        packed = gzip.compress(raw, compresslevel=9, mtime=0)
        (out / name).write_bytes(packed)
        if fault == "none":
            normal_bytes = packed
            (out / "assertions.jsonl.gz").write_bytes(packed)
        try:
            lines = [json.loads(line) for line in raw.decode("utf-8").splitlines()]
            asserts, fin = lines[:-1], lines[-1]
            red = [row["id"] for row in asserts if not row["ok"]]
            valid = (
                fin["kind"] == "result" and fin["suite"] == "A08" and fin["fault"] == fault
                and fin["checks"] == len(asserts) and fin["errors"] == sum(not row["ok"] for row in asserts)
            )
            if fault == "none":
                valid = valid and got.returncode == 0 and not red and len(asserts) >= 500 and fin["targetHit"] is False
            else:
                valid = valid and got.returncode == 3 and target in red and fin["target"] == target and fin["targetHit"] is True
        except Exception:
            valid, red, asserts, fin = False, [], [], {}
        receipt["runs"].append({
            "fault": fault, "checks": len(asserts), "expectedRed": target, "actualRed": red,
            "exit": got.returncode, "log": name, "sha": digest(raw), "ok": bool(valid),
        })
        (out / "receipt.json").write_text(note(receipt), encoding="utf-8")
        if not valid:
            receipt["status"] = "FAIL"
            (out / "receipt.json").write_text(note(receipt), encoding="utf-8")
            raise SystemExit("gate failed for " + fault)
    receipt["status"] = "PASS"
    receipt["finishedUtc"] = datetime.now(timezone.utc).isoformat()
    (out / "receipt.json").write_text(note(receipt), encoding="utf-8")
    (out / "negative.json").write_text(note({"suite": "A08", "runs": receipt["runs"]}), encoding="utf-8")
    all_sources = sorted(guard["contractNames"] + guard["geometryNames"] + guard["membershipNames"] + guard["sources"])
    source_lines = []
    for name in all_sources:
        source_lines.append(digest((ws / name).read_bytes()) + "  Experiments/AOI/WorldSpatialV1/" + name)
    (out / "source.sha256").write_text("\n".join(source_lines) + "\n", encoding="utf-8")
    print(note({
        "suite": "A08", "status": "PASS", "checks": receipt["runs"][0]["checks"],
        "negative": len(FAULTS) - 1, "productSha": guard["productSha"], "suiteSha": suite_sha,
    }))
    return 0


if __name__ == "__main__":
    sys.exit(main())

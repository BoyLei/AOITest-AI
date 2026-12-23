#!/usr/bin/env python3
"""A02 独立功能验收重放：锁定产品/契约/套件版本，实跑正常档与全部负控。"""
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
    out = args.out.resolve()
    if out.exists():
        raise SystemExit("output directory must be new")
    out.mkdir(parents=True)

    guard = json.loads((HERE / "binding.json").read_text(encoding="utf-8"))
    if guard["suite"] != HERE.name:
        raise SystemExit("wrong suite folder")
    actual_contract = manifest(guard["contractNames"], world / "Experiments/AOI/WorldSpatialV1")
    if digest(actual_contract.encode()) != guard["contractSha"]:
        raise SystemExit("wrong public contracts")
    source_root = world / "Experiments/AOI/WorldSpatialV1"
    actual_sources = sorted(
        p.relative_to(source_root).as_posix()
        for p in (source_root / "Storage/Rows").rglob("*")
        if p.is_file() and p.suffix in (".cs", ".csproj")
        and not set(p.relative_to(source_root / "Storage/Rows").parts) & {"bin", "obj"}
    )
    if actual_sources != sorted(guard["sources"]):
        raise SystemExit("wrong subject source files")
    if digest(manifest(actual_sources, source_root).encode()) != guard["productSha"]:
        raise SystemExit("wrong subject source hash")
    suite_names = ["Program.cs", "Independent.csproj", "run.py", "binding.json", "CASES.md", "SUITE.sha256"]
    suite_lock = (HERE / "SUITE.sha256").read_bytes()
    if suite_lock != manifest(suite_names[:-1], HERE).encode():
        raise SystemExit("suite leaves changed")
    suite_sha = digest(suite_lock)
    subject = (world / guard["productProject"]).resolve()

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
        "suite": "A02",
        "status": "RUNNING",
        "sdk": sdk.stdout.decode().strip(),
        "contractSha": guard["contractSha"],
        "productSha": guard["productSha"],
        "suiteSha": suite_sha,
        "startedUtc": datetime.now(timezone.utc).isoformat(),
        "runs": [],
    }
    (out / "receipt.json").write_text(note(receipt), encoding="utf-8")
    build = proc([
        args.dotnet, "build", str(HERE / "Independent.csproj"), "-c", "Release",
        "--nologo", "-m:1", "-nr:false", "-p:UseSharedCompilation=false",
        "--verbosity", "minimal", "-p:ProductProject=" + str(subject),
    ])
    (out / "build.log").write_text(build.stdout.decode("utf-8", "replace") + build.stderr.decode("utf-8", "replace"), encoding="utf-8")
    if build.returncode:
        receipt["status"] = "BUILD_FAIL"
        (out / "receipt.json").write_text(note(receipt), encoding="utf-8")
        raise SystemExit("build failed")
    dll = list((HERE / "bin/Release/net10.0").glob("Independent.dll"))
    if len(dll) != 1:
        raise SystemExit("missing executable")

    for fault, target in {"none": None, **guard["negative"]}.items():
        got = proc([args.dotnet, str(dll[0]), *([fault] if fault != "none" else [])])
        raw = got.stdout
        name = fault + ".jsonl.gz"
        with gzip.open(out / name, "wb") as stream:
            stream.write(raw)
        try:
            lines = [json.loads(line) for line in raw.decode("utf-8").splitlines()]
            asserts, fin = lines[:-1], lines[-1]
            valid = (
                fin["kind"] == "result" and fin["suite"] == "A02" and fin["fault"] == fault
                and fin["checks"] == len(asserts)
                and fin["errors"] == sum(not row["ok"] for row in asserts)
            )
            red = [row["id"] for row in asserts if not row["ok"]]
            if fault == "none":
                valid = valid and got.returncode == 0 and not red and len(asserts) >= guard["minChecks"]
            else:
                valid = valid and got.returncode == 3 and target in red
        except Exception:
            valid, red, asserts = False, [], []
        receipt["runs"].append({
            "fault": fault, "checks": len(asserts), "expectedRed": target,
            "actualRed": red, "exit": got.returncode, "log": name,
            "sha": digest(raw), "ok": bool(valid),
        })
        (out / "receipt.json").write_text(note(receipt), encoding="utf-8")
        if not valid:
            receipt["status"] = "FAIL"
            (out / "receipt.json").write_text(note(receipt), encoding="utf-8")
            raise SystemExit("gate failed for " + fault)
    receipt["status"] = "PASS"
    receipt["finishedUtc"] = datetime.now(timezone.utc).isoformat()
    (out / "receipt.json").write_text(note(receipt), encoding="utf-8")
    print(note({"suite": "A02", "status": "PASS", "checks": receipt["runs"][0]["checks"],
                "negative": len(receipt["runs"]) - 1, "suiteSha": suite_sha, "productSha": guard["productSha"]}))
    return 0


if __name__ == "__main__":
    raise SystemExit(main())

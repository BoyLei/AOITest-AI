#!/usr/bin/env python3
"""A11 独立验收重放（binding schema 2）：锁定真实 FishMMO 编译闭包，区分历史证据，实跑正常档与全部负控。"""
import argparse
import gzip
import hashlib
import json
import os
import subprocess
from datetime import datetime, timezone
from pathlib import Path

SCHEMA = 2
HERE = Path(__file__).resolve().parent
SUITE = "A11"
LEAVES = ["CASES.md", "Independent.csproj", "Program.cs", "binding.json", "run.py"]
NEGATIVE_EXIT = 3
REQUIRED = {"schema", "suite", "card", "baselineCommit", "productProject", "compileClosure", "productSha",
            "minChecks", "negative", "history"}


def digest(data):
    return hashlib.sha256(data).hexdigest()


def file_digest(path):
    return digest(Path(path).read_bytes())


def note(blob):
    return json.dumps(blob, ensure_ascii=False, sort_keys=True, indent=2) + "\n"


def manifest(hashes):
    return "".join(hashes[name] + "  " + name + "\n" for name in sorted(hashes))


def load_binding():
    guard = json.loads((HERE / "binding.json").read_text(encoding="utf-8"))
    if guard.get("schema") != SCHEMA or guard.get("suite") != SUITE or HERE.name != SUITE:
        raise SystemExit("unsupported binding schema or wrong suite folder")
    if set(guard) != REQUIRED:
        raise SystemExit("binding keys do not match schema " + str(SCHEMA))
    if len(guard["negative"]) != 7:
        raise SystemExit("binding must pin all 7 negative controls")
    return guard


def verify_compile_closure(world, guard):
    closure = {}
    for name, sha in sorted(guard["compileClosure"].items()):
        path = world / name
        if not path.is_file() or file_digest(path) != sha:
            raise SystemExit("compile closure changed: " + name)
        closure[name] = sha
    if digest(manifest(closure).encode()) != guard["productSha"]:
        raise SystemExit("product source hash mismatch")
    return closure


def verify_history(world, guard):
    """历史文件只核对未被改动；它们不参与编译，也不代表现行活动后端。"""
    history = guard["history"]
    verified = 0
    for name, sha in sorted(history["sources"].items()):
        path = world / name
        if not path.is_file() or file_digest(path) != sha:
            raise SystemExit("historical source changed: " + name)
        verified += 1
    for name, sha in sorted(history["evidence"].items()):
        path = HERE / name
        if not path.is_file() or file_digest(path) != sha:
            raise SystemExit("historical evidence changed: " + name)
        verified += 1
    return verified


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
    if HERE in out.parents:
        raise SystemExit("output must stay outside the suite folder so historical evidence is never replaced")
    guard = load_binding()
    closure = verify_compile_closure(world, guard)
    history_files = verify_history(world, guard)
    suite_lock = (HERE / "SUITE.sha256").read_bytes()
    if suite_lock != manifest({name: file_digest(HERE / name) for name in LEAVES}).encode():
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
    out.mkdir(parents=True)
    receipt = {
        "schema": SCHEMA,
        "suite": SUITE,
        "status": "RUNNING",
        "sdk": sdk.stdout.decode().strip(),
        "baselineCommit": guard["baselineCommit"],
        "productSha": guard["productSha"],
        "compileClosure": closure,
        "suiteSha": suite_sha,
        "historyCommit": guard["history"]["commit"],
        "historyFilesVerified": history_files,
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
    binary_dir = HERE / "bin/Release/net10.0"
    dll = list(binary_dir.glob("Independent.dll"))
    if len(dll) != 1:
        raise SystemExit("missing executable")
    receipt["binaries"] = {name: file_digest(binary_dir / name) for name in ("Independent.dll", "WorldSpatial.A11.dll")}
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
                fin["kind"] == "result" and fin["suite"] == SUITE and fin["fault"] == fault
                and fin["checks"] == len(asserts) and all(row["kind"] == "assert" for row in asserts)
                and fin["errors"] == sum(not row["ok"] for row in asserts)
            )
            red = [row["id"] for row in asserts if not row["ok"]]
            if fault == "none":
                valid = valid and got.returncode == 0 and not red and len(asserts) >= guard["minChecks"]
            else:
                valid = valid and got.returncode == NEGATIVE_EXIT and red == [target]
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
    print(note({"suite": SUITE, "schema": SCHEMA, "status": "PASS", "checks": receipt["runs"][0]["checks"],
                "negative": len(receipt["runs"]) - 1, "suiteSha": suite_sha, "productSha": guard["productSha"]}))
    return 0


if __name__ == "__main__":
    raise SystemExit(main())

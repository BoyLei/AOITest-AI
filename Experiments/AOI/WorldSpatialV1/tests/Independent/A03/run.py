#!/usr/bin/env python3
"""A03 独立功能验收执行器：外部真值断言、可撤故障负控与证据落盘。"""
import hashlib
import json
import os
import subprocess
import sys
from datetime import datetime, timezone
from pathlib import Path

HERE = Path(__file__).resolve().parent
WORLD = HERE.parents[2]
PRODUCT = WORLD / "MovementInput"
PROJECT = HERE / "Independent.csproj"
EVIDENCE = HERE / "evidence"

PRODUCT_FILES = [
    "WorldSpatial.A03.csproj",
    "MaintenanceReason.cs",
    "MovementInputStore.cs",
    "PendingMaintenance.cs",
    "EntitySnapshot.cs",
    "SelfTest/SelfTest.csproj",
    "SelfTest/Program.cs",
]

NEGATIVE = {
    "raw-sequence": "merge.three.one",
    "position-clears-plan": "distinct.position.keeps.plan",
    "motion-writes-pose": "distinct.motion.keeps.pose",
    "ignore-invalidate": "forced.plan.cleared",
    "latest-reason": "priority.forced.final",
    "merge-generations": "gen.old.pending.reason",
    "swallow-roundtrip": "roundtrip.published.version",
    "swallow-cross-boundary": "boundary.first.published.version",
    "abort-commits": "abort.restored.position",
    "publish-staged-early": "merge.published.unchanged.state",
}

MIN_CHECKS = 300


def digest(data):
    return hashlib.sha256(data).hexdigest()


def manifest(files, root):
    return "".join(digest((root / name).read_bytes()) + "  " + name + "\n" for name in sorted(files))


def main():
    EVIDENCE.mkdir(exist_ok=True)
    product_sha = digest(manifest(PRODUCT_FILES, PRODUCT).encode())
    suite_sha = digest(manifest(["Independent.csproj", "Program.cs", "run.py", "CASES.md"], HERE).encode())
    env = {
        **os.environ,
        "DOTNET_NOLOGO": "1",
        "DOTNET_CLI_TELEMETRY_OPTOUT": "1",
        "DOTNET_GENERATE_ASPNET_CERTIFICATE": "false",
    }
    receipt = {
        "suite": "A03",
        "task": "M01坐标合并＋F05失效｜运动执行席",
        "startedUtc": datetime.now(timezone.utc).isoformat(),
        "productSha": product_sha,
        "suiteSha": suite_sha,
        "sdk": subprocess.run(["dotnet", "--version"], capture_output=True, text=True, env=env).stdout.strip(),
        "minChecks": MIN_CHECKS,
        "runs": [],
        "status": "RUNNING",
    }

    def save(name, text):
        (EVIDENCE / name).write_text(
            text.replace(str(WORLD), "$WORLD").replace(str(HERE), "$SUITE"),
            encoding="utf-8",
        )

    build = subprocess.run(
        ["dotnet", "build", str(PROJECT), "-c", "Release", "--nologo", "--verbosity", "quiet"],
        capture_output=True,
        text=True,
        env=env,
    )
    if build.returncode != 0:
        save("build.stderr.txt", build.stdout + build.stderr)
        print("BUILD_FAIL")
        return 1
    dlls = list((HERE / "bin/Release/net10.0").glob("Independent.dll"))
    if len(dlls) != 1:
        print("BUILD_FAIL missing executable")
        return 1
    dll = dlls[0]

    for fault, target in [("none", None), *NEGATIVE.items()]:
        if fault == "none":
            command = ["dotnet", "run", "--project", str(PROJECT), "-c", "Release"]
        else:
            command = ["dotnet", str(dll), fault]
        proc = subprocess.run(command, capture_output=True, text=True, env=env)
        name = fault + ".stdout.jsonl"
        save(name, proc.stdout)
        save(fault + ".stderr.txt", proc.stderr)
        try:
            lines = [json.loads(line) for line in proc.stdout.splitlines()]
            asserts = lines[:-1]
            result = lines[-1]
            valid = (
                result["kind"] == "result"
                and result["suite"] == "A03"
                and result["fault"] == fault
                and result["checks"] == len(asserts)
                and result["errors"] == sum(not row["ok"] for row in asserts)
                and all(
                    row["kind"] == "assert"
                    and isinstance(row["ok"], bool)
                    and ("expected" in row and "actual" in row)
                    and (row["expected"] == row["actual"]) == row["ok"]
                    for row in asserts
                )
            )
            red = [row["id"] for row in asserts if not row["ok"]]
            if fault == "none":
                valid = valid and proc.returncode == 0 and not red and len(asserts) >= MIN_CHECKS
                valid = valid and len({row["id"] for row in asserts}) == len(asserts)
            else:
                valid = valid and proc.returncode == 3 and target in red
        except Exception:
            valid = False
            red = []
            asserts = []
        receipt["runs"].append(
            dict(
                fault=fault,
                expectedRed=target,
                actualRed=red,
                checks=len(asserts),
                exit=proc.returncode,
                log=name,
                sha=digest((EVIDENCE / name).read_bytes()),
                ok=bool(valid),
            )
        )
        (EVIDENCE / "receipt.json").write_text(json.dumps(receipt, ensure_ascii=False, indent=2) + "\n", encoding="utf-8")
        if not valid:
            receipt["status"] = "FAIL"
            (EVIDENCE / "receipt.json").write_text(json.dumps(receipt, ensure_ascii=False, indent=2) + "\n", encoding="utf-8")
            print("FAIL " + fault + " exit=" + str(proc.returncode) + " red=" + str(red[:6]))
            return 1

    receipt["status"] = "PASS"
    receipt["finishedUtc"] = datetime.now(timezone.utc).isoformat()
    save("receipt.json", json.dumps(receipt, ensure_ascii=False, indent=2) + "\n")
    print(json.dumps({
        "suite": "A03",
        "status": "PASS",
        "cleanChecks": receipt["runs"][0]["checks"],
        "negativeControls": len(receipt["runs"]) - 1,
        "productSha": product_sha,
        "suiteSha": suite_sha,
    }, ensure_ascii=False, indent=2))
    return 0


if __name__ == "__main__":
    sys.exit(main())

#!/usr/bin/env python3
"""A12 独立功能验收执行器：真实 EntityDueBook 双后端黑盒对照、可撤故障负控与脱敏证据落盘。"""
import hashlib
import json
import os
import subprocess
import sys
from datetime import datetime, timezone
from pathlib import Path

HERE = Path(__file__).resolve().parent
WORLD = HERE.parents[2]
PRODUCT = WORLD / "Deadline" / "EntityDue"
PROJECT = HERE / "Independent.csproj"
EVIDENCE = HERE / "evidence"

PRODUCT_FILES = [
    "WorldSpatial.A12.csproj",
    "DueCollectResult.cs",
    "DueCollectStatus.cs",
    "DueFallbackResult.cs",
    "DueUpdateResult.cs",
    "DueUpdateStatus.cs",
    "EntityAppointment.cs",
    "EntityDue.cs",
    "EntityDueBook.cs",
    "FallbackStatus.cs",
    "SelfTest/NuGet.Config",
    "SelfTest/Program.cs",
    "SelfTest/SelfTest.csproj",
]

SUITE_FILES = ["Independent.csproj", "Program.cs", "Harness.cs", "Subject.cs", "run.py", "CASES.md"]

NEGATIVE = {
    "drop-due": "m06t.a80.onlyA",
    "drop-same-tick-200": "m06t.sameTick.bothArrive",
    "ignore-cancel": "cancel.removesAppointment",
    "delay-same-motion": "sameMotion.laterUnchanged",
    "drop-immediate": "immediate.drainedNow",
    "accept-foreign": "crossSession.rejected",
    "rebirth-ignores-generation": "rebirth.oldCancelLeavesNew",
    "park-keeps-due": "park.noAppointment",
    "drain-truncates": "capacity.insufficientAtomic",
    "fallback-delays-due": "fallback.futureDueUnchanged",
    "fallback-drops-overdue": "fallback.overdueDeliveredAtNow",
    "fallback-wrong-provider": "fallback.replacesTickets",
}

MIN_CHECKS = 280


def digest(data):
    return hashlib.sha256(data).hexdigest()


def manifest(files, root):
    return "".join(digest((root / name).read_bytes()) + "  " + name + "\n" for name in sorted(files))


def main():
    EVIDENCE.mkdir(exist_ok=True)
    product_sha = digest(manifest(PRODUCT_FILES, PRODUCT).encode())
    suite_sha = digest(manifest(SUITE_FILES, HERE).encode())
    env = {
        **os.environ,
        "DOTNET_NOLOGO": "1",
        "DOTNET_CLI_TELEMETRY_OPTOUT": "1",
        "DOTNET_GENERATE_ASPNET_CERTIFICATE": "false",
    }
    receipt = {
        "suite": "A12",
        "task": "M06-T逐实体到期/撤签/漂移回退非作者独测",
        "startedUtc": datetime.now(timezone.utc).isoformat(),
        "productSha": product_sha,
        "suiteSha": suite_sha,
        "sdk": subprocess.run(["dotnet", "--version"], capture_output=True, text=True, env=env).stdout.strip(),
        "minChecks": MIN_CHECKS,
        "runs": [],
        "status": "RUNNING",
    }

    def save(name, text):
        sanitized = (
            text.replace(str(WORLD), "$WORLD")
            .replace(str(HERE), "$SUITE")
            .replace(str(HERE.parents[3]), "$ROOT")
        )
        (EVIDENCE / name).write_text(sanitized, encoding="utf-8")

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

    arms = [("none", None)] + list(NEGATIVE.items())
    for fault, target in arms:
        if fault == "none":
            command = ["dotnet", "run", "--project", str(PROJECT), "-c", "Release", "--no-build"]
            targets = []
        else:
            command = ["dotnet", str(dll), fault]
            targets = ["ref." + target, "fish." + target]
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
                and result["suite"] == "A12"
                and result["fault"] == fault
                and result["checks"] == len(asserts)
                and result["errors"] == sum(not row["ok"] for row in asserts)
                and all(
                    row["kind"] == "assert"
                    and isinstance(row["expected"], str)
                    and isinstance(row["actual"], str)
                    and (row["expected"] == row["actual"]) == row["ok"]
                    for row in asserts
                )
            )
            red = [row["id"] for row in asserts if not row["ok"]]
            if fault == "none":
                valid = valid and proc.returncode == 0 and not red and len(asserts) >= MIN_CHECKS
                valid = valid and len({row["id"] for row in asserts}) == len(asserts)
            else:
                valid = valid and proc.returncode == 3 and all(t in red for t in targets)
        except Exception:
            valid = False
            red = []
            asserts = []
        receipt["runs"].append(
            dict(
                fault=fault,
                expectedRed=targets,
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
            print("FAIL " + fault + " exit=" + str(proc.returncode) + " red=" + str(red[:8]) + " targets=" + str(targets))
            return 1

    receipt["status"] = "PASS"
    receipt["finishedUtc"] = datetime.now(timezone.utc).isoformat()
    save("receipt.json", json.dumps(receipt, ensure_ascii=False, indent=2) + "\n")
    print(json.dumps({
        "suite": "A12",
        "status": "PASS",
        "cleanChecks": receipt["runs"][0]["checks"],
        "negativeControls": len(receipt["runs"]) - 1,
        "productSha": product_sha,
        "suiteSha": suite_sha,
    }, ensure_ascii=False, indent=2))
    return 0


if __name__ == "__main__":
    sys.exit(main())

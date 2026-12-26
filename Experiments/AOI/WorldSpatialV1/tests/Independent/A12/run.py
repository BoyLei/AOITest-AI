#!/usr/bin/env python3
"""A12 Fish 独立功能检查。用 --output-dir 指定全新目录，历史证据只读，详见相邻 CASES.md。"""
import argparse
import hashlib
import json
import os
import subprocess
import sys
from datetime import datetime, timezone
from pathlib import Path

HERE = Path(__file__).resolve().parent
WORLD = HERE.parents[2]
AOI = WORLD.parent
PROJECT = HERE / "Independent.csproj"
A12 = WORLD / "Deadline/EntityDue/WorldSpatial.A12.csproj"
A11 = WORLD / "Deadline/Providers/WorldSpatial.A11.csproj"
A09 = WORLD / "Prediction/Boundaries/WorldSpatial.A09.csproj"
CONTRACTS = WORLD / "Contracts/WorldSpatial.Contracts.csproj"
HISTORY = HERE / "evidence"

# Require exactly these evaluated edges and sources, including linked files and wildcard matches.
REFERENCES = {PROJECT: [A12], A12: [CONTRACTS, A09, A11], A11: [], A09: [CONTRACTS], CONTRACTS: []}
SOURCES = {
    PROJECT: "Program.cs Subject.cs Harness.cs",
    A12: "DueCollectResult.cs DueCollectStatus.cs DueUpdateResult.cs DueUpdateStatus.cs "
         "EntityAppointment.cs EntityDue.cs EntityDueBook.cs",
    A11: "DeadlineProviderKind.cs DeadlineProviders.cs FishMMODeadlineScheduler.cs "
         "../../../GenericDeadlines-M1/Runtime/DeadlineContract.cs "
         "../../../OpenSourceDeadlineWheels/upstream/FishMMO/TimerWheel.cs",
    A09: "SweepBounds.cs RegionLimits.cs BoundaryOutcome.cs BoundaryFailure.cs BoundaryRequest.cs "
         "BoundaryResult.cs BoundaryPredictor.cs",
    CONTRACTS: "Public/IAoiStaticQueries.cs Public/IAoiWorld.cs Public/StaticKey.cs Public/StaticZoneChange.cs "
               "Public/Values.cs Ports/SpatialPrimitives.cs",
}

# Only these old Fish expectations are superseded. Keep every other ID and expected string verbatim.
CHANGES = {
    "schedulerCapacity.thirdConflict": "schedulerCapacity.thirdScheduled",
    "schedulerCapacity.thirdNotHeld": "schedulerCapacity.allHeld",
    "schedulerCapacity.retry": "schedulerCapacity.retryUnchanged",
    "fallback.futureSummary": "growth.pendingState",
    "fallback.providerKind": "growth.sameProvider",
    "fallback.replacesTickets": "growth.originalTicket",
    "fallback.overdueSummary": "rearm.atDue",
    "fallback.overdueProvider": "rearm.sameProvider",
    "fallback.overdueNotDelayed": "rearm.originalDueRevision",
}
ADDED = {
    "m06t.fishOnly": "1|1",
    "rebirth.growBeforeRetire": "true|2|1|true",
    "schedulerCapacity.full": "2|2|2",
    "schedulerCapacity.thirdScheduled": "Scheduled|22/1|m3|d100|ticket",
    "schedulerCapacity.grown": "2|4|3|3|0|true",
    "schedulerCapacity.nativeSlots": "true",
    "schedulerCapacity.distinctTickets": "true",
    "schedulerCapacity.allHeld": "true|true|true",
    "schedulerCapacity.onlyXRemoved": "2|2|false|true|true",
    "schedulerCapacity.retryUnchanged": "Unchanged|22/1|m3|d100|ticket",
    "schedulerCapacity.retrySameTicket": "true",
    "schedulerCapacity.yReceipt": "Complete|1|1|0|90|0|true",
    "schedulerCapacity.zStillHeld": "1|true",
    "schedulerCapacity.zReceipt": "Complete|1|1|0|100|0|true",
    "schedulerCapacity.empty": "Complete|0|0|0|100|0|0|0|true",
    "growth.futureTickets": "true|true|true",
    "growth.pendingState": "100|1|4|1|Unchanged",
    "growth.sameProvider": "true",
    "growth.originalTicket": "true",
    "rearm.atDue": "150|2|Canceled|Scheduled|true",
    "rearm.sameProvider": "true",
    "rearm.originalDueRevision": "150|true",
    "rearm.vReceipt": "Complete|1|1|0|250|0|true",
}
TARGETS = {
    "drop-due": "m06t.a80.onlyA",
    "drop-same-tick-200": "m06t.sameTick.bothArrive",
    "ignore-cancel": "cancel.removesAppointment",
    "delay-same-motion": "sameMotion.laterUnchanged",
    "drop-immediate": "immediate.drainedNow",
    "accept-foreign": "crossSession.rejected",
    "rebirth-ignores-generation": "rebirth.oldCancelLeavesNew",
    "park-keeps-due": "park.noAppointment",
    "drain-truncates": "capacity.insufficientAtomic",
    "growth-delays-due": "fallback.futureDueUnchanged",
    "rearm-drops-overdue": "fallback.overdueDeliveredAtNow",
    "growth-reissues-ticket": "growth.originalTicket",
}
FAULT_CHANGES = {
    "fallback-delays-due": "growth-delays-due",
    "fallback-drops-overdue": "rearm-drops-overdue",
    "fallback-wrong-provider": "growth-reissues-ticket",
}


def require(condition, reason):
    if not condition:
        raise ValueError(reason)


def sha(path):
    return hashlib.sha256(path.read_bytes()).hexdigest()


def fish(names):
    return {"fish." + name for name in names}


def oracle():
    # This receipt pins the original clean JSONL and all historical red sets, never the new executable's output.
    receipt = HISTORY / "receipt.json"
    require(sha(receipt) == "ab67ed1526b4de065d17cf1a41d313a7f34c768e1fdd90db492cd249f25ab9de",
            "historical receipt changed")
    runs = {r["fault"]: r for r in json.loads(receipt.read_bytes())["runs"]}
    clean = HISTORY / "none.stdout.jsonl"
    require(sha(clean) == runs["none"]["sha"], "historical clean log changed")
    rows = [json.loads(line) for line in clean.read_bytes().splitlines()]
    result = rows.pop()
    original = {row["id"]: row["expected"] for row in rows if row["id"].startswith("fish.")}
    require(result["checks"] == len(rows) == len({r["id"] for r in rows}) == 290
            and len(original) == 145 and len(runs) == 13, "bad historical inventory")
    kept = {key: value for key, value in original.items() if key not in fish(CHANGES)}
    expected = {**kept, **{"fish." + k: v for k, v in ADDED.items()}}
    require(len(kept) == 136 and len(expected) == 159 and set(CHANGES.values()) <= ADDED.keys(),
            "invalid migration inventory")

    reds = {}
    for old, run in runs.items():
        fault = FAULT_CHANGES.get(old, old)
        reds[fault] = set(run["actualRed"]) & kept.keys()
        if fault != "none" and old not in FAULT_CHANGES:
            require("fish." + TARGETS[fault] in run["expectedRed"], "changed target " + fault)

    # Exact collateral failures follow the new cancellation, receipt and rearm timelines.
    reds["drop-due"] |= fish(["schedulerCapacity.yReceipt", "schedulerCapacity.zReceipt",
                              "rearm.originalDueRevision", "rearm.vReceipt"])
    # Z was already scheduled before the ignored cancellation of X.
    reds["ignore-cancel"].remove("fish.schedulerCapacity.zFires")
    reds["ignore-cancel"] |= fish(["schedulerCapacity.onlyXRemoved", "rearm.atDue", "fallback.overdueFutureTicket"])
    reds["rebirth-ignores-generation"] |= fish(["rearm.atDue", "fallback.overdueFutureIntact",
                                               "fallback.overdueFutureTicket", "fallback.overdue.vFires",
                                               "rearm.vReceipt"])
    reds["growth-delays-due"] |= fish(["growth.pendingState", "growth.originalTicket"])
    reds["rearm-drops-overdue"] |= fish(["rearm.atDue", "rearm.originalDueRevision"])
    reds["growth-reissues-ticket"] = fish(["growth.pendingState", "growth.originalTicket"])
    require(set(reds) == {"none", *TARGETS} and len(TARGETS) == 12 and not reds["none"], "wrong arm set")
    for fault, target in TARGETS.items():
        require("fish." + target in reds[fault] and reds[fault] <= expected.keys(), "bad targets " + fault)
    return expected, reds, {
        "priorChecks": len(rows), "priorFish": len(original), "preserved": sorted(kept),
        "changed": {"fish." + k: "fish." + v for k, v in CHANGES.items()},
        "faultChanges": FAULT_CHANGES,
        "notes": [
            "Hint 2 grows on third issue. Cancel X, retry Z unchanged, deliver Y/Z once.",
            "Pending P/Q and due U survive. R keeps its ticket. Only explicit cancel/rearm replaces V.",
            "No provider switch. Old provider and rebuild API retired (D01 ad2be79, D02 e136f47).",
        ],
    }


def unique_object(pairs):
    obj = dict(pairs)
    require(len(obj) == len(pairs), "duplicate JSON field")
    return obj


def validate(raw, run, expected, reds):
    fault = run["fault"]
    require(fault in reds, "unknown fault " + fault)
    rows = [json.loads(line, object_pairs_hook=unique_object) for line in raw.decode("utf-8").splitlines()]
    require(rows, "empty output")
    result = rows.pop()
    red = [r["id"] for r in rows if r["ok"] is False]
    run.update(checks=len(rows), actualRed=red, result=result)
    require(type(result) is dict and type(result.get("checks")) is int and type(result.get("errors")) is int
            and result == dict(kind="result", suite="A12", fault=fault, checks=len(expected), errors=len(red))
            and len(rows) == len(expected), "result shape/count mismatch")
    seen = set()
    for row in rows:
        key = row["id"]
        require(set(row) == {"kind", "id", "expected", "actual", "ok"} and row["kind"] == "assert"
                and key in expected and key not in seen and row["expected"] == expected[key]
                and isinstance(row["actual"], str) and row["ok"] is (row["actual"] == row["expected"]),
                f"invalid or duplicate assertion {key}")
        seen.add(key)
    require(seen == expected.keys() and set(red) == reds[fault], f"wrong IDs or red set for {fault}: {red}")
    require(run["exit"] == (0 if fault == "none" else 3), "wrong exit code for " + fault)
    run["ok"] = True


def hashes(paths, root):
    return {str(p.relative_to(root)): sha(p) for p in sorted(paths)}


def source_closure(execute, artifacts):
    product = []
    suite = [HERE / "run.py", HERE / "CASES.md", HISTORY / "receipt.json", HISTORY / "none.stdout.jsonl"]
    targets = {}
    for project, refs in REFERENCES.items():
        raw = execute("evaluate-" + project.stem, [
            "dotnet", "msbuild", project, "-nologo", "-p:Configuration=Release", f"-p:ArtifactsPath={artifacts}",
            "-getItem:Compile,ProjectReference", "-getProperty:TargetPath",
        ])
        evaluation = json.loads(raw)
        sources = [(project.parent / name).resolve(strict=True) for name in SOURCES[project].split()]
        for kind, wanted in (("Compile", sources), ("ProjectReference", refs)):
            actual = [Path(item["FullPath"]).resolve(strict=True) for item in evaluation["Items"][kind]]
            require(sorted(actual) == sorted(wanted), f"{project.name}: unexpected {kind} {actual}")
        (suite if project == PROJECT else product).extend([project, *sources])
        target = Path(evaluation["Properties"]["TargetPath"]).resolve()
        require(artifacts in target.parents and target.name == project.stem + ".dll", f"bad output {target}")
        targets[project] = target
    return product, suite, targets


def now():
    return datetime.now(timezone.utc).isoformat()


def main():
    parser = argparse.ArgumentParser(description=__doc__, allow_abbrev=False)
    parser.add_argument("--output-dir", required=True, type=Path, help="new evidence directory outside this suite")
    output = parser.parse_args().output_dir.expanduser().resolve()
    if HERE in output.parents or output == HERE:
        parser.error("refusing to write inside the suite or its evidence")
    try:
        output.mkdir(parents=True, exist_ok=False)
    except OSError as error:
        parser.error(str(error))
    print(f"A12 {PROJECT} -> {output}", flush=True)
    receipt = dict(suite="A12", provider="FishMMO", status="RUNNING", startedUtc=now(),
                   argv=sys.orig_argv, cwd=os.getcwd(), sourceRoot=str(AOI), output=str(output),
                   commands=[], runs=[])
    env = {**os.environ, "DOTNET_NOLOGO": "1", "DOTNET_CLI_TELEMETRY_OPTOUT": "1",
           "DOTNET_GENERATE_ASPNET_CERTIFICATE": "false"}

    def execute(name, command, run=None):
        entry = run if run is not None else {}
        entry.update(name=name, argv=[str(a) for a in command], exit=None)
        if run is None:
            receipt["commands"].append(entry)
        proc = subprocess.run(entry["argv"], capture_output=True, env=env)
        entry["exit"] = proc.returncode
        for stream, data in (("stdout", proc.stdout), ("stderr", proc.stderr)):
            suffix = "jsonl" if stream == "stdout" and run is not None else "txt"
            path = output / f"{name}.{stream}.{suffix}"
            with path.open("xb") as log:
                log.write(data)
            entry[stream] = dict(file=path.name, sha256=sha(path))
        if run is None:
            require(proc.returncode == 0, f"{name} failed, exit {proc.returncode}")
        return proc.stdout

    try:
        expected, reds, receipt["migration"] = oracle()
        receipt["sdk"] = execute("sdk", ["dotnet", "--version"]).decode().strip()
        artifacts = output / "build"
        product, suite, targets = source_closure(execute, artifacts)
        for label, paths in (("product", product), ("suite", suite)):
            files = hashes(paths, AOI)
            receipt[label + "Files"] = files
            receipt[label + "Sha"] = hashlib.sha256(json.dumps(files, sort_keys=True).encode()).hexdigest()

        execute("build", ["dotnet", "build", PROJECT, "-c", "Release", "--nologo", "--artifacts-path", artifacts,
                          "-m:1", "-p:BuildInParallel=false", "-p:NuGetAudit=false", "-p:UseSharedCompilation=false"])
        dll = targets[PROJECT]
        runtime = sorted(dll.parent.glob("*.dll"))
        require(sorted(p.name for p in runtime) == sorted(p.name for p in targets.values()),
                "unexpected runtime assembly set")
        receipt["builtDlls"] = hashes(targets.values(), output)
        receipt["runtimeDlls"] = hashes(runtime, output)
        for target in targets.values():
            require(sha(target) == sha(dll.parent / target.name), "runtime copy mismatch: " + target.name)
        receipt["executable"] = dict(path=str(dll), sha256=sha(dll))

        for fault in ["none", *TARGETS]:
            run = dict(fault=fault, expectedRed=sorted(reds[fault]), actualRed=None, ok=False)
            if fault != "none":
                run["target"] = "fish." + TARGETS[fault]
            receipt["runs"].append(run)
            raw = execute(fault, ["dotnet", dll, fault], run)
            validate(raw, run, expected, reds)
            print(f"{fault}: checks={run['checks']} exit={run['exit']} reds={len(run['actualRed'])}", flush=True)
        require(hashes(product, AOI) == receipt["productFiles"] and hashes(suite, AOI) == receipt["suiteFiles"]
                and hashes(runtime, output) == receipt["runtimeDlls"]
                and hashes(targets.values(), output) == receipt["builtDlls"], "inputs or assemblies changed")
        receipt.update(status="PASS", exit=0, cleanChecks=len(expected), negativeControls=len(TARGETS))
    except Exception as error:
        receipt.update(status="FAIL", exit=1, error=f"{type(error).__name__}: {error}")
        print(receipt["error"], file=sys.stderr)
    receipt["finishedUtc"] = now()
    with (output / "receipt.json").open("x", encoding="utf-8") as file:
        json.dump(receipt, file, ensure_ascii=False, indent=2)
        file.write("\n")
    print(receipt["status"])
    return receipt["exit"]


if __name__ == "__main__":
    sys.exit(main())

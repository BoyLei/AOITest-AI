#!/usr/bin/env python3
"""Frozen C04 functional calibration or explicitly authorized serial Linux scale run."""
import argparse
import collections
import hashlib
import json
import platform
import shutil
import struct
import subprocess
from pathlib import Path

TOP = Path("Experiments/AOI/WorldSpatialV1")
SUITE = TOP / "tests/Independent/A11GrowthC04"
P = TOP / "Deadline/Providers"
PROVIDER_SRC = P / "FishMMODeadlineScheduler.cs"
P_PROJECT = P / "WorldSpatial.A11.csproj"
SPEC = TOP / "tests/Independent/A11Growth/scale-cases.json"
EXE = SUITE / "bin/Release/net10.0/WorldSpatial.A11Growth.C04.Independent.dll"
PRODUCT_DLL = P / "bin/Release/net10.0/WorldSpatial.A11.dll"
LOADED_DLL = SUITE / "bin/Release/net10.0/WorldSpatial.A11.dll"
PLAN_SHA = "b379d96889b0ba6bebde65b7db3645841f50a84b07d3f7cc72839cac1ab910c8"
SPEC_SHA = "dbd5ab5eb78073bf327c90e8bb583590f7341b90e9cd6c426d60fb5d02d3d556"
FISH_ID = "fishmmo-timerwheel-1155a0dee2f9"
SIZES = (17689, 50000, 100000, 200000)
MODES = ("same", "spread")
IDS = [f"P-C04.scale.{n}.{mode}" for n in SIZES for mode in MODES]
PRODUCT_PATHS = {
    P / "DeadlineProviderKind.cs", P / "DeadlineProviders.cs", PROVIDER_SRC, P_PROJECT,
    Path("Experiments/AOI/GenericDeadlines-M1/Runtime/DeadlineContract.cs"),
    Path("Experiments/AOI/OpenSourceDeadlineWheels/upstream/FishMMO/TimerWheel.cs"), SPEC,
}
SUITE_FILES = {"Program.cs", "Independent.csproj", "NuGet.Config", "VerifyC04.py", "CASES.md", "PRODUCT.sha256"}


def sha(path):
    return hashlib.sha256(path.read_bytes()).hexdigest()


def manifest(path, base, expected_sha, expected_paths):
    assert sha(path) == expected_sha, "N-C04.manifest.sha"
    leaves = {}
    for line in path.read_text().splitlines():
        digest, relative = line.split("  ", 1)
        relative = Path(relative)
        assert relative not in leaves and relative.resolve() != relative, "N-C04.manifest.path"
        assert not relative.is_absolute() and ".." not in relative.parts and len(digest) == 64, "N-C04.manifest.path"
        assert sha(base / relative) == digest, f"N-C04.manifest.leaf {relative}"
        leaves[relative] = digest
    assert set(leaves) == {Path(x) for x in expected_paths}, "N-C04.manifest.inventory"
    return leaves


def validate_ids(actual):
    assert len(actual) == len(set(actual)) == 8 and actual == IDS, "N-C04.scale.incomplete"


def expected_metrics(size, mode):
    q = size // 4
    expected = []
    for owner in range(q, size):
        due = 100 if mode == "same" else 100 + (owner * 31 + 20261224) % 997
        order = owner + 1
        if owner < 2 * q:
            due += 0 if mode == "same" else 13
            order = size + owner - q + 1
        expected.append((due, order, owner))
    expected.sort()
    digest = hashlib.sha256()
    counts = collections.Counter()
    for due, order, owner in expected:
        counts[due] += 1
        digest.update(struct.pack("<qqqq", owner, 1, due, order))
    return digest.hexdigest(), len(counts), sum((n - 1) // 17 for n in counts.values())


def verify_case(row, size, mode, calibration):
    q = size // 4
    digest, ticks, shorts = expected_metrics(size, mode)
    assert row["status"] == "PASS" and row["kind"] == "case" and row["calibration"] is calibration
    assert row["provider"] == FISH_ID and row["size"] == size and row["mode"] == mode
    assert row["initialCapacity"] == 2 and row["spokes"] == 256 and row["seed"] == 20261224
    assert row["initialIssued"] == size and row["cancellations"] == q and row["reschedules"] == q
    assert row["delivered"] == row["receiptEquals"] == size - q
    assert row["digest"] == digest and row["dueTicks"] == ticks and row["shortReads"] == shorts
    assert row["nativeIdentityStable"] and row["finalEmpty"] and row["growths"] > 1 and row["finalCapacity"] >= size
    assert row["assertions"] > size and row["performance"] is False


def read_jsonl(stdout):
    return [json.loads(line) for line in stdout.splitlines() if line.strip()]


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--root", type=Path, required=True)
    parser.add_argument("--plan-file", type=Path, required=True)
    parser.add_argument("--product-sha", required=True)
    parser.add_argument("--suite-sha", required=True)
    parser.add_argument("--evidence", type=Path, required=True)
    parser.add_argument("--mode", choices=("calibration", "formal"), required=True)
    parser.add_argument("--allow-large", default="")
    args = parser.parse_args()
    root, evidence, plan = (x.resolve() for x in (args.root, args.evidence, args.plan_file))
    assert root != evidence and root not in evidence.parents, "N-C04.report.scope"
    assert args.mode != "formal" or (platform.system() == "Linux" and args.allow_large == "cloud-functional"), "N-C04.large.not-authorized"
    assert sha(plan) == PLAN_SHA and sha(root / SPEC) == SPEC_SHA, "N-C04.approved-plan-or-spec"
    product = manifest(root / SUITE / "PRODUCT.sha256", root, args.product_sha, PRODUCT_PATHS)
    suite = manifest(root / SUITE / "SUITE.sha256", root / SUITE, args.suite_sha, SUITE_FILES)
    assert {p.name for p in (root / SUITE).iterdir() if p.is_file()} == SUITE_FILES | {"SUITE.sha256"}
    spec_rows = json.loads((root / SPEC).read_text())["cases"]
    validate_ids([row["id"] for row in spec_rows])
    evidence.mkdir()
    commands = []
    head = subprocess.check_output(["git", "-C", str(root), "rev-parse", "HEAD"], text=True).strip()

    def run(label, argv, cwd, expected):
        argv = [str(x) for x in argv]
        r = subprocess.run(argv, cwd=cwd, capture_output=True, text=True, timeout=1200)
        for key, text in (("stdout", r.stdout), ("stderr", r.stderr), ("exit", str(r.returncode) + "\n")):
            (evidence / f"{label}.{key}").write_text(text)
        commands.append({"id": label, "argv": argv, "cwd": str(cwd), "exit": r.returncode})
        (evidence / "commands.jsonl").write_text("".join(json.dumps(x) + "\n" for x in commands))
        assert r.returncode == expected, (label, r.returncode, r.stdout, r.stderr)
        return r

    compile_items = run("actual-compile", ["dotnet", "msbuild", root / P_PROJECT, "-getItem:Compile"], root, 0)
    files = json.loads(compile_items.stdout)["Items"]["Compile"]
    expected_sources = {x for x in PRODUCT_PATHS if x.suffix == ".cs"}
    actual_sources = {Path(item["FullPath"]).resolve().relative_to(root) for item in files}
    assert actual_sources == expected_sources, "N-C04.compile.sources"
    build_flags = ["-c", "Release", "-m:1", "-nr:false", "-p:BuildInParallel=false", "-p:DefineConstants=AOI_GROWTH_TEST"]
    run("normal-build", ["dotnet", "build", root / SUITE / "Independent.csproj", *build_flags], root, 0)
    normal_dll = sha(root / PRODUCT_DLL)
    assert normal_dll == sha(root / LOADED_DLL)
    rows = []
    mutants = []
    prefix = ["dotnet", root / EXE, "--provider", "fish", "--spec", root / SPEC]
    if args.mode == "calibration":
        result = run("calibration", [*prefix, "--mode", "calibration"], root, 0)
        data = read_jsonl(result.stdout)
        assert len(data) == 5 and data[-1]["status"] == "CALIBRATION_ONLY" and data[-1]["formalCases"] == 0
        for row, mode in zip(data[:2], MODES):
            assert row["id"] == f"CAL-C04.cal-{mode}"
            verify_case(row, 65, mode, True)
        for row, label, count in zip(data[2:4], ("CAL-C04.wrap-far-half", "CAL-C04.ready-growth"), (7, 12)):
            assert row["id"] == label and row["status"] == "PASS" and row["delivered"] == count
            assert row["calibration"] and row["provider"] == FISH_ID and row["nativeIdentityStable"] and row["finalEmpty"] and not row["performance"]
        rows = data[:4]
        for name, argv, label in (
            ("wrong-provider", ["dotnet", root / EXE, "--provider", "Reference", "--spec", root / SPEC, "--mode", "calibration"], "N-C04.provider"),
            ("no-large-authorization", [*prefix, "--mode", "scale", "--case", IDS[0]], "N-C04.large.not-authorized"),
            ("bad-calibration-case", [*prefix, "--mode", "calibration", "--case", IDS[0]], "N-C04.calibration.case"),
        ):
            r = run(name, argv, root, 1)
            assert read_jsonl(r.stdout)[-1]["label"] == label
        # Missing or repeated required identifiers must never become a formal success; no fake formal receipt created.
        for bad_ids in (IDS[:-1], IDS[:-1] + [IDS[0]], [x["id"] for x in rows]):
            try:
                validate_ids(bad_ids)
            except AssertionError as error:
                assert str(error) == "N-C04.scale.incomplete"
            else:
                raise AssertionError("N-C04.scale.incomplete.not-rejected")
        (evidence / "missing-group-control.txt").write_text("PASS: missing, duplicate, calibration IDs rejected; no formal receipt fabricated.\n")
        original = (root / PROVIDER_SRC).read_text()
        variants = (
            ("drop-native-booking", "cal-same", "                wheel.Schedule(slot, unchecked((uint)entries[slot].Due));",
             "                // mutant: native timer not booked.", "N-C04.native-chain"),
            ("drop-far-equality", "cal-wrap", "entries[farHeap[0]].Due <= now", "entries[farHeap[0]].Due < now",
             "N-C04.delivery.count"),
            ("false-moreDue", "cal-same", "            moreDue = readyCount > 0;", "            moreDue = false;",
             "N-C04.short-drain.more"),
            ("reverse-tie", "cal-same", "entries[left].Revision < entries[right].Revision",
             "entries[left].Revision > entries[right].Revision", "N-C04.order.owner"),
        )
        for name, case, old, new, label in variants:
            scratch = evidence / ("isolated-" + name)
            scratch.mkdir()
            all_leaves = dict(product)
            all_leaves.update({SUITE / p: digest for p, digest in suite.items()})
            all_leaves[SUITE / "SUITE.sha256"] = sha(root / SUITE / "SUITE.sha256")
            for p in all_leaves:
                target = scratch / p
                target.parent.mkdir(parents=True, exist_ok=True)
                shutil.copy2(root / p, target)
            assert original.count(old) == 1
            (scratch / PROVIDER_SRC).write_text(original.replace(old, new, 1))
            assert [p for p, digest in all_leaves.items() if sha(scratch / p) != digest] == [PROVIDER_SRC]
            (evidence / f"{name}.mutation.txt").write_text(
                f"sourceSHA={product[PROVIDER_SRC]}\nmutantSHA={sha(scratch / PROVIDER_SRC)}\n{old}\n=>\n{new}\n")
            run(name + "-build", ["dotnet", "build", scratch / SUITE / "Independent.csproj", *build_flags], scratch, 0)
            mutant_dll = sha(scratch / PRODUCT_DLL)
            assert mutant_dll == sha(scratch / LOADED_DLL) and mutant_dll != normal_dll
            r = run(name, ["dotnet", scratch / EXE, "--provider", "fish", "--spec", scratch / SPEC,
                           "--mode", "calibration", "--case", case], scratch, 1)
            data = read_jsonl(r.stdout)
            assert data[-1]["label"] == label and data[-1]["status"] == "FAIL" and not any(x.get("status") == "PASS" for x in data)
            assert all(sha(scratch / p) == digest for p, digest in all_leaves.items() if p != PROVIDER_SRC)
            mutants.append({"name": name, "firstFailure": label, "exit": 1, "actualProductDllSha": mutant_dll})
    else:
        # This path runs only on explicitly authorized Linux. Eight independent processes, serial, no timer instrumentation.
        for row in spec_rows:
            result = run(row["id"], [*prefix, "--mode", "scale", "--case", row["id"],
                                     "--allow-large", "cloud-functional"], root, 0)
            data = read_jsonl(result.stdout)
            assert len(data) == 1 and data[0]["id"] == row["id"], "N-C04.scale.receipt"
            verify_case(data[0], row["size"], row["mode"], False)
            rows.append(data[0])
        validate_ids([row["id"] for row in rows])
    assert all(sha(root / path) == digest for path, digest in product.items())
    assert all(sha(root / SUITE / path) == digest for path, digest in suite.items())
    result = {"status": "CALIBRATION_ONLY" if args.mode == "calibration" else "FORMAL_FUNCTIONAL_PASS",
              "mode": args.mode, "head": head, "planSha": PLAN_SHA, "productSha": args.product_sha,
              "suiteSha": args.suite_sha, "specSha": SPEC_SHA, "actualProductDllSha": normal_dll,
              "formalCases": 0 if args.mode == "calibration" else len(rows), "cases": rows,
              "calibrationMutants": mutants, "provider": FISH_ID, "performance": False}
    (evidence / "result.json").write_text(json.dumps(result, indent=2) + "\n")
    print(json.dumps(result))


if __name__ == "__main__":
    main()

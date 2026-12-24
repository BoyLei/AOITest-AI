#!/usr/bin/env python3
"""独立 G01 实际消费者及受控单 guard 变异，绝不构造 World。"""
import argparse
import hashlib
import json
import os
from pathlib import Path
import shutil
import subprocess
import sys

PLAN_SHA = "58961d4003a9bab70dc1204694da64075326a2487398fd51f7133063c26f2ecc"
PATCH_SHA = "0d071e5736e80d4edccff2c44f54efd78111ac82ed75fbc0c418fa28047d68c3"
PRODUCTION = {
    "StaticBakeManifest.cs": "6a93eff8d5e70395fe3c1d893e18635b6b5c4711cb717c6983d9cb242f903efb",
    "WorldSpatial.StaticIngress.csproj": "5aca28364640723c2a0dda81a005e6c1eab80a49c42ab7a4fc845a440c4eac47",
}
MUTATIONS = (
    ("Format", "FormatVersion == SupportedFormatVersion &&", "true &&", "N-G01.03_VERSION_0"),
    ("Finite", "double.IsFinite(CellWidth) &&", "true &&", "N-G01.01_WIDTH_POS_INF"),
    ("PositiveWidth", "CellWidth > 0 &&", "true &&", "N-G01.01_WIDTH_ZERO"),
    ("OriginX", "OriginX == 0 &&", "true &&", "N-G01.02_ORIGIN_X_POS_NONZERO"),
    ("OriginZ", "OriginZ == 0 &&", "true &&", "N-G01.02_ORIGIN_Z_POS_NONZERO"),
    ("Axis", "AxisConvention == StaticBakeAxisConvention.XzMetres &&", "true &&", "N-G01.04_AXIS_0"),
    ("Original", "OriginalGeometryConvention == StaticOriginalGeometryConvention.WorldMeshOrExactAnalytic;", "true;", "N-G01.05_ORIGINAL_0"),
)
SUITE = "tests/Independent/StaticV2/G01"
PRODUCT = "Integration/StaticIngress"
SUITE_FILES = ("CASES.md", "Consumer.csproj", "Program.cs", "VerifyG01.py")


def sha(path):
    return hashlib.sha256(path.read_bytes()).hexdigest()


def suite_sha(suite):
    text = "".join(f"{sha(suite / leaf)}  {leaf}\n" for leaf in SUITE_FILES)
    return hashlib.sha256(text.encode()).hexdigest(), text


def require(condition, label):
    if not condition:
        raise RuntimeError(label)


def run_command(logdir, label, cmd, cwd, env=None):
    proc = subprocess.run(cmd, cwd=cwd, env=env, capture_output=True, text=True)
    for suffix, data in ((".stdout", proc.stdout), (".stderr", proc.stderr)):
        with (logdir / (label + suffix)).open("x") as stream:
            stream.write(data)
    invocation = {"command": [str(item) for item in cmd], "cwd": str(cwd),
                  "expectedEnvironment": {k: env[k] for k in (
                      "C2_G01_CONSUMER_DLL_SHA256", "C2_G01_PRODUCT_DLL_SHA256")
                      if env and k in env}, "exit": proc.returncode}
    with (logdir / (label + ".command.json")).open("x") as stream:
        stream.write(json.dumps(invocation, indent=2) + "\n")
    return proc.returncode


def build(world, logs, name):
    rc = run_command(logs, name, ["dotnet", "build", str(world / SUITE / "Consumer.csproj"),
                                 "-c", "Release", "-p:DefineConstants=C2_STATIC_TEST", "--nologo"], world)
    require(rc == 0, "BUILD_" + name)
    dll_dir = world / SUITE / "bin/Release/net10.0"
    consumer = dll_dir / "WorldSpatial.StaticV2.G01.Independent.dll"
    product = dll_dir / "WorldSpatial.StaticIngress.dll"
    product_built = world / PRODUCT / "bin/Release/net10.0/WorldSpatial.StaticIngress.dll"
    require(sha(product) == sha(product_built), "N-G01.GATE_PROJECT_REFERENCE")
    env = os.environ.copy()
    env["C2_G01_CONSUMER_DLL_SHA256"] = sha(consumer)
    env["C2_G01_PRODUCT_DLL_SHA256"] = sha(product)
    return consumer, env


def execute(world, logs, label, dll, env, mode, expected_exit, expected_first=None,
            card="ST-G01", provider="N/A"):
    report = logs / (label + ".jsonl")
    rc = run_command(logs, label, ["dotnet", str(dll), "--card", card, "--provider", provider,
                                  "--mode", mode, "--report", str(report)], world, env)
    require(rc == expected_exit, label + " exit mismatch " + str(rc))
    if expected_exit == 2:
        require(not report.exists(), label + " false report")
        return {"case": label, "exit": rc, "status": "REJECT", "assertions": 0}
    rows = [json.loads(line) for line in report.read_text().splitlines()]
    bind, final = rows[0], rows[-1]
    checks = rows[1:-1]
    bad = [row for row in checks if row["result"] == "FAIL"]
    require(bind["kind"] == "binding" and bind["card"] == "ST-G01" and bind["provider"] == "N/A"
            and bind["worldCreated"] is False and bind["actualProviderIds"] == []
            and bind["productDllSha256"] == env["C2_G01_PRODUCT_DLL_SHA256"]
            and bind["consumerDllSha256"] == env["C2_G01_CONSUMER_DLL_SHA256"], label + " invalid binding")
    require(all(row["kind"] == "assertion" for row in checks) and len(checks) > 1
            and len(set(row["label"] for row in checks)) == len(checks)
            and final["assertions"] == len(checks) and final["failures"] == len(bad), label + " assertion mismatch")
    require(final["firstFailure"] == expected_first and (not bad if expected_exit == 0 else
            bad[0]["label"] == expected_first and "actual=True" in bad[0]["detail"]),
            label + " first real product fault mismatch")
    return {"case": label, "exit": rc, "status": final["status"], "assertions": len(checks),
            "failures": len(bad), "firstFailure": final["firstFailure"],
            "productDllSha256": bind["productDllSha256"], "consumerDllSha256": bind["consumerDllSha256"]}


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("--world", type=Path, required=True)
    parser.add_argument("--plan", type=Path, required=True)
    parser.add_argument("--candidate-patch", type=Path, required=True)
    parser.add_argument("--suite-sha", required=True)
    parser.add_argument("--evidence", type=Path, required=True)
    args = parser.parse_args()
    world = args.world.resolve()
    evidence = args.evidence.resolve()
    require(not evidence.exists() and world not in evidence.parents, "N-G01.GATE_EVIDENCE")
    evidence.mkdir(parents=True)
    require(sha(args.plan) == PLAN_SHA, "N-G01.GATE_PLAN_SHA")
    require(sha(args.candidate_patch) == PATCH_SHA, "N-G01.GATE_PRODUCT_PATCH_SHA")
    suite = world / SUITE
    product = world / PRODUCT
    for leaf, expected in PRODUCTION.items():
        require(sha(product / leaf) == expected, "N-G01.GATE_PRODUCT_SHA " + leaf)
    digest, manifest = suite_sha(suite)
    require(digest == args.suite_sha, "N-G01.GATE_SUITE_SHA")
    (evidence / "suite.sha256").write_text(manifest)
    (evidence / "product.sha256").write_text("".join(f"{digest}  {leaf}\n" for leaf,digest in PRODUCTION.items()))
    (evidence / "head.txt").write_bytes(subprocess.check_output(["git", "-C", str(world), "rev-parse", "HEAD"]))
    (evidence / "spec-receipt.json").write_text(json.dumps({
        "planSha256": PLAN_SHA, "productPatchSha256": PATCH_SHA, "suiteSha256": digest,
        "scope": "ST-G01 pure value consumer only; provider N/A; no world or performance"
    }, indent=2) + "\n")
    dll, env = build(world, evidence, "original-build")
    rows = [
        execute(world, evidence, "positive", dll, env, "positive", 0),
        execute(world, evidence, "negative", dll, env, "negative", 0),
        execute(world, evidence, "unknown-card", dll, env, "positive", 2, card="ST-G06"),
        execute(world, evidence, "provider-mismatch", dll, env, "positive", 2, provider="FishMMO"),
    ]
    for key in ("C2_G01_PRODUCT_DLL_SHA256", "C2_G01_CONSUMER_DLL_SHA256"):
        wrong = dict(env)
        wrong[key] = "0" * 64
        rows.append(execute(world, evidence, "wrong-" + key.lower(), dll, wrong, "positive", 2))

    # 独立最小项目复制真实两叶及测试，不直接编辑获批候选；每轮仅移除一个明确 guard。
    original = (product / "StaticBakeManifest.cs").read_text()
    for name, old, new, expected in MUTATIONS:
        require(original.count(old) == 1, "N-G01.GATE_MUTATION_PATTERN " + name)
        scratch = evidence.parent / (evidence.name + "-scratch-" + name)
        require(not scratch.exists(), "N-G01.GATE_MUTANT_EXISTS " + name)
        (scratch / PRODUCT).mkdir(parents=True)
        (scratch / SUITE).mkdir(parents=True)
        for leaf in PRODUCTION:
            shutil.copy2(product / leaf, scratch / PRODUCT / leaf)
        for leaf in ("Consumer.csproj", "Program.cs"):
            shutil.copy2(suite / leaf, scratch / SUITE / leaf)
        mutated = original.replace(old, new, 1)
        target = scratch / PRODUCT / "StaticBakeManifest.cs"
        target.write_text(mutated)
        (evidence / (name + "-mutation.json")).write_text(json.dumps({
            "before": old, "after": new, "originalSourceSha256": PRODUCTION["StaticBakeManifest.cs"],
            "mutatedSourceSha256": sha(target), "expectedFirstFailure": expected,
            "target": str(target)
        }, indent=2) + "\n")
        mutated_dll, mutated_env = build(scratch, evidence, "mutant-" + name + "-build")
        rows.append(execute(scratch, evidence, "mutant-" + name + "-negative", mutated_dll, mutated_env,
                            "negative", 1, expected))
        shutil.rmtree(scratch)

    require(all(sha(product / leaf) == digest for leaf,digest in PRODUCTION.items()),
            "N-G01.GATE_PRODUCT_CHANGED_DURING_RUN")
    require(suite_sha(suite)[0] == args.suite_sha, "N-G01.GATE_SUITE_CHANGED_DURING_RUN")
    (evidence / "receipt.json").write_text(json.dumps(rows, indent=2) + "\n")
    print(json.dumps(rows, indent=2))
    return 0


if __name__ == "__main__":
    try:
        sys.exit(main())
    except Exception as error:
        print("REJECT " + str(error), file=sys.stderr)
        sys.exit(2)

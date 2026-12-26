#!/usr/bin/env python3
"""Black-box replay: actual Release CLI, exact guard labels/exit codes, never an AOI world."""
import argparse
import copy
import json
import os
from pathlib import Path
import subprocess
import sys

sys.dont_write_bytecode = True
from FreezeBinding import create_binding, digest, tree_digest, SUITE

def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("--root", required=True, type=Path)
    parser.add_argument("--plan", required=True, type=Path)
    parser.add_argument("--evidence", required=True, type=Path)
    args = parser.parse_args()
    root = args.root.resolve()
    plan = args.plan.resolve()
    e = args.evidence.resolve()
    e.mkdir()
    suite = root / SUITE
    world = root / "Experiments/AOI/WorldSpatialV1"
    project = str(suite / "Independent.csproj")
    executable = suite / "bin/Release/net10.0/WorldSpatial.StaticV2.Independent.dll"
    build = ["dotnet", "build", project, "-c", "Release", "-p:DefineConstants=C2_STATIC_TEST", "--nologo"]
    def capture(label, command, env=None):
        with (e / (label + ".stdout")).open("xb") as out, (e / (label + ".stderr")).open("xb") as err:
            process = subprocess.run(command, cwd=world, stdout=out, stderr=err, env=env, check=False)
        (e / (label + ".exit")).write_text(str(process.returncode) + "\n")
        with (e / "commands.jsonl").open("a") as f:
            tracked = {} if env is None else {key: env[key] for key in sorted(env) if key.startswith("C2_STATIC_")}
            f.write(json.dumps({"case": label, "argv": command, "environment": tracked, "exit": process.returncode}) + "\n")
        return process.returncode

    if capture("build", build) != 0:
        raise SystemExit("build failed")
    binding = e / "binding.json"
    create_binding(root, plan, binding)
    actual = binding.read_bytes()
    binding_doc = json.loads(actual)
    base_env = dict(os.environ, C2_STATIC_PLAN=str(plan), C2_STATIC_BINDING=str(binding),
        C2_STATIC_BINDING_SHA256=digest(actual), C2_STATIC_EVIDENCE_ROOT=str(e))
    results = []
    def run(label, expected_code, expected_label=None, card="ST-C00", mode="positive", env=None, probe=None, report_override=None):
        report = e / (label + ".jsonl") if report_override is None else report_override
        command = ["dotnet", str(executable), "--card", card, "--provider", "both", "--mode", mode, "--report", str(report)]
        if probe:
            command += ["--guard-probe", probe]
        ec = capture(label, command, env or base_env)
        stderr = (e / (label + ".stderr")).read_text()
        if ec != expected_code:
            raise AssertionError(f"{label}: expected exit {expected_code}; actual {ec}")
        if expected_label is not None and not stderr.startswith("REJECT " + expected_label):
            raise AssertionError(f"{label}: wrong refusal: {stderr}")
        if expected_code == 0:
            data = [json.loads(line) for line in report.read_text().splitlines()]
            summary = data[-1]
            assert summary["status"] == "PASS" and summary["scope"] == "C00_GATE_ONLY"
            assert summary["assertions"] == (6 if mode == "positive" else 10)
            assert summary["actualProviderIds"] == []
            assert data[0]["runnerAssemblySha256"] == binding_doc["runnerAssemblySha256"]
            assert data[0]["bindingSha256"] == base_env["C2_STATIC_BINDING_SHA256"]
        elif report_override is None:
            data = [json.loads(line) for line in report.read_text().splitlines()]
            assert data[-1]["status"] == "REJECT" and data[-1]["label"] == expected_label
            assert not any(row.get("status") == "PASS" for row in data)
        results.append({"case": label, "exit": ec, "label": expected_label or "PASS"})

    def corrupt_binding(label, change, reject):
        corrupted = copy.deepcopy(binding_doc)
        change(corrupted)
        out = e / (label + ".binding.json")
        out.write_text(json.dumps(corrupted, indent=2) + "\n")
        env = dict(base_env, C2_STATIC_BINDING=str(out), C2_STATIC_BINDING_SHA256=digest(out.read_bytes()))
        run(label, 2, reject, env=env)

    run("positive", 0)
    run("negative-guards", 0, mode="negative")
    run("unknown-id", 2, "N-C00.UNKNOWN_CARD", card="ST-NOT-IN-PLAN")
    run("known-unimplemented", 2, "N-C00.UNIMPLEMENTED_CARD", card="ST-G02")
    run("wrong-binding", 2, "N-C00.BINDING_SHA", env=dict(base_env, C2_STATIC_BINDING_SHA256="0" * 64))
    wrong_plan = e / "altered-plan.md"
    wrong_plan.write_bytes(plan.read_bytes() + b"\nunauthorized plan change\n")
    run("wrong-plan", 2, "N-C00.PLAN_SHA", env=dict(base_env, C2_STATIC_PLAN=str(wrong_plan)))
    def wrong_leaf(doc, field):
        doc[field][0]["sha256"] = "0" * 64
        doc[field + "Sha256"] = tree_digest(doc[field])
    corrupt_binding("wrong-product-leaf", lambda doc: wrong_leaf(doc, "product"), "N-C00.LEAF_SHA")
    corrupt_binding("wrong-suite-leaf", lambda doc: wrong_leaf(doc, "suite"), "N-C00.LEAF_SHA")
    def omit_leaf(doc):
        doc["product"].pop()
        doc["productSha256"] = tree_digest(doc["product"])
    corrupt_binding("omitted-product-leaf", omit_leaf, "N-C00.MANIFEST_PATHS")
    corrupt_binding("wrong-head", lambda doc: doc.update(head="0" * 40), "N-C00.HEAD")
    corrupt_binding("wrong-fixture", lambda doc: doc.update(fixtureSha256="0" * 64), "N-C00.FIXTURE_SHA")
    corrupt_binding("wrong-catalog", lambda doc: doc.update(catalogSha256="0" * 64), "N-C00.CATALOG_SHA")
    corrupt_binding("wrong-binary", lambda doc: doc.update(runnerAssemblySha256="0" * 64), "N-C00.RUNNER_BINARY_SHA")
    for probe, expected in (
        ("missing-marker", "N-C00.FAULT_NOT_INJECTED"),
        ("zero-assertions", "N-C00.ZERO_ASSERTIONS"),
        ("wrong-failure", "N-C00.WRONG_NEGATIVE"),
        ("wrong-provider", "N-C00.PROVIDER_ID")
    ):
        run(probe, 2, expected, mode="negative", probe=probe)

    prior = e / "positive.jsonl"
    prior_hash = digest(prior.read_bytes())
    run("overwrite-denied", 2, "N-C00.REPORT_EXISTS", report_override=prior)
    assert digest(prior.read_bytes()) == prior_hash
    forbidden = suite / "not-created.jsonl"
    run("repo-write-denied", 2, "N-C00.REPORT_ROOT", report_override=forbidden)
    assert not forbidden.exists()
    with (e / "results.json").open("x") as f:
        json.dump({"status": "PASS", "scope": "ST-C00_GATE_ONLY", "cases": len(results), "results": results,
            "bindingSha256": base_env["C2_STATIC_BINDING_SHA256"]}, f, indent=2)
    print(f"ST-C00 BLACKBOX PASS cases={len(results)}; no AOI world; no provider runs")
if __name__ == "__main__":
    main()

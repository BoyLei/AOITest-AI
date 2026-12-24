#!/usr/bin/env python3
"""Create the immutable C00 source/suite binding; no engine, provider or fixture execution."""
import argparse
import hashlib
import json
from pathlib import Path
import subprocess

PLAN_SHA = "58961d4003a9bab70dc1204694da64075326a2487398fd51f7133063c26f2ecc"
SUITE = "Experiments/AOI/WorldSpatialV1/tests/Independent/StaticV2"
def digest(data):
    return hashlib.sha256(data).hexdigest()

def git(root, *arguments):
    return subprocess.check_output(["git", "-C", str(root), *arguments])

def product_path(path):
    parts = Path(path).parts
    linked_sources = {
        "Experiments/AOI/GenericDeadlines-M1/Runtime/DeadlineContract.cs",
        "Experiments/AOI/GenericDeadlines-M1/Reference/ReferenceDeadlineScheduler.cs",
        "Experiments/AOI/OpenSourceDeadlineWheels/upstream/FishMMO/TimerWheel.cs"
    }
    build_config = Path(path).name in {
        "global.json", "NuGet.Config", "nuget.config", "Directory.Build.props",
        "Directory.Build.targets", "Directory.Packages.props"
    } and str(Path(path).parent) in {".", "Experiments", "Experiments/AOI"}
    relevant = path.startswith("Experiments/AOI/WorldSpatialV1/") or path in linked_sources or build_config
    excluded = {"tests", "SelfTest", "DevSelfTest", "Probe", "CampaignRunner", "Benchmarks",
        "evidence", "bin", "obj"}
    return relevant and not excluded.intersection(parts) and (
        Path(path).suffix.lower() in {".cs", ".csproj", ".props", ".targets"}
        or Path(path).name.lower() in {"global.json", "nuget.config"}
    )

def tracked_and_new(root):
    data = git(root, "ls-files", "-z", "--cached", "--others", "--exclude-standard")
    return sorted(set(data.decode("utf-8").split("\0")) - {""})

def leaf(root, path):
    actual = root / path
    if not actual.is_file() or actual.is_symlink() or root not in actual.resolve().parents:
        raise ValueError(f"invalid frozen leaf: {path}")
    return {"path": path, "sha256": digest(actual.read_bytes())}

def tree_digest(leaves):
    return digest("".join(f"{item['sha256']}  {item['path']}\n" for item in leaves).encode())

def create_binding(root, plan, output):
    root = root.resolve()
    if digest(plan.read_bytes()) != PLAN_SHA:
        raise ValueError("wrong approved plan hash")
    all_paths = tracked_and_new(root)
    products = [leaf(root, path) for path in all_paths if product_path(path)]
    suite_dir = root / SUITE
    suite_paths = sorted(str(p.relative_to(root)) for p in suite_dir.rglob("*")
        if p.is_file() and not {"bin", "obj", "__pycache__"}.intersection(p.relative_to(suite_dir).parts)
        and p.suffix.lower() in {".cs", ".csproj", ".py", ".txt", ".json", ".md"})
    suites = [leaf(root, path) for path in suite_paths]
    if not products or not suites:
        raise ValueError("empty product or suite binding")
    fixture = leaf(root, SUITE + "/gate-fixture.json")
    catalog = leaf(root, SUITE + "/cards.txt")
    assembly = suite_dir / "bin/Release/net10.0/WorldSpatial.StaticV2.Independent.dll"
    if not assembly.is_file():
        raise ValueError("build the actual gate Release assembly before freezing")
    payload = {
        "schema": 1,
        "head": git(root, "rev-parse", "HEAD").decode().strip(),
        "planSha256": PLAN_SHA,
        "product": products,
        "productSha256": tree_digest(products),
        "suite": suites,
        "suiteSha256": tree_digest(suites),
        "fixtureSha256": fixture["sha256"],
        "catalogSha256": catalog["sha256"],
        "runnerAssemblySha256": digest(assembly.read_bytes())
    }
    content = (json.dumps(payload, indent=2) + "\n").encode()
    with output.open("xb") as stream:
        stream.write(content)
    print("bindingSha256=" + digest(content))
    print("productSha256=" + payload["productSha256"] + " leaves=" + str(len(products)))
    print("suiteSha256=" + payload["suiteSha256"] + " leaves=" + str(len(suites)))

def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("--root", required=True, type=Path)
    parser.add_argument("--plan", required=True, type=Path)
    parser.add_argument("--out", required=True, type=Path)
    args = parser.parse_args()
    create_binding(args.root, args.plan, args.out)

if __name__ == "__main__":
    main()

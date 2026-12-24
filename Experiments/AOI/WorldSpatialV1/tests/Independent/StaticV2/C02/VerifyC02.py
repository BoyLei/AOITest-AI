#!/usr/bin/env python3
"""Verify ST-C02 frozen contract using one detached candidate, no world or runtime provider."""
import argparse
import hashlib
import json
import re
import subprocess
from pathlib import Path

BASE = "ad2be79b2f54f3c35113658b5e0d34de615f4fcd"
PATCH_SHA = "a4717990703bf81ceb3738d28a718082217d60620a87fc6dddba6624b0dc30f2"
TOP = Path("Experiments/AOI/WorldSpatialV1")
SUITE = TOP / "tests/Independent/StaticV2/C02"
CONTRACT = TOP / "Contracts"
NEW = {
    CONTRACT / "Public/IAoiStaticQueries.cs",
    CONTRACT / "Public/StaticZoneChange.cs",
}
CASES = {
    "BAD_FIND_HANDLE": ("CS1503", "TryFindStatic(7L, 8L, out EntityHandle"),
    "BAD_STATE_HANDLE": ("CS1503", "GetStaticState(observer, dynamicEntity)"),
    "BAD_VISIBLE_SPAN": ("CS1503", "GetStaticVisible(observer, dynamicDestination)"),
    "BAD_PRELOAD_SPAN": ("CS1503", "GetStaticPreload(observer, dynamicDestination)"),
    "BAD_NO_VERSION": ("CS0123", "StaticChanged += MissingVersion"),
    "BAD_CHANGE_KEY": ("CS0200", "change.Key = default"),
    "BAD_CHANGE_OLD": ("CS0200", "change.Old = Zone.Visible"),
    "BAD_CHANGE_NEW": ("CS0200", "change.New = Zone.Preload"),
}


def sha(path):
    return hashlib.sha256(path.read_bytes()).hexdigest()


def inventory(root):
    items = [CONTRACT / "WorldSpatial.Contracts.csproj"]
    for sub in ("Public", "Ports"):
        items.extend(p.relative_to(root) for p in (root / CONTRACT / sub).glob("*.cs"))
    return {str(p): sha(root / p) for p in sorted(items)}


def save_hashes(evidence, filename, hashes):
    (evidence / filename).write_text("".join(f"{h}  {p}\n" for p, h in hashes.items()))


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--root", type=Path, required=True)
    parser.add_argument("--product-patch", type=Path, required=True)
    parser.add_argument("--evidence", type=Path, required=True)
    args = parser.parse_args()
    root, patch, evidence = (p.resolve() for p in (args.root, args.product_patch, args.evidence))
    assert root != evidence and root not in evidence.parents
    assert (root / ".git").is_file(), "Not an isolated git worktree"
    assert subprocess.check_output(["git", "-C", str(root), "rev-parse", "HEAD"], text=True).strip() == BASE
    assert subprocess.run(["git", "-C", str(root), "symbolic-ref", "-q", "HEAD"], capture_output=True).returncode == 1
    assert sha(patch) == PATCH_SHA
    assert all(not (root / item).exists() for item in NEW), "Use a fresh baseline"
    evidence.mkdir()
    commands = []
    def run(label, command, expected):
        argv = [str(x) for x in command]
        result = subprocess.run(argv, cwd=root, capture_output=True, text=True)
        for suffix, content in (("stdout", result.stdout), ("stderr", result.stderr), ("exit", str(result.returncode) + "\n")):
            (evidence / f"{label}.{suffix}").write_text(content)
        commands.append({"label": label, "argv": argv, "exit": result.returncode})
        (evidence / "commands.jsonl").write_text("".join(json.dumps(row) + "\n" for row in commands))
        assert result.returncode == expected, (label, result.returncode, result.stdout, result.stderr)
        return result
    before = inventory(root)
    save_hashes(evidence, "baseline-contract.sha256", before)
    suite_names = ("Independent.csproj", "LegacyDynamic.cs", "Program.cs", "Negative.cs", "README.md", "VerifyC02.py")
    suite_hashes = {str(SUITE / f): sha(root / SUITE / f) for f in suite_names}
    save_hashes(evidence, "tests.sha256", suite_hashes)
    project = root / SUITE / "Independent.csproj"
    build = ["dotnet", "build", project, "-c", "Release", "-m:1", "-nr:false", "-p:BuildInParallel=false",
             "--configfile", root / TOP / "tests/Independent/A23/R0/NuGet.Config"]
    run("legacy-baseline", [*build, "-p:LegacyOnly=true"], 0)
    stats = run("patch-scope", ["git", "apply", "--numstat", patch], 0)
    assert {Path(line.split("\t")[2]) for line in stats.stdout.splitlines()} == NEW
    run("strict-apply-check", ["git", "apply", "--check", "--whitespace=error-all", patch], 0)
    run("apply-candidate", ["git", "apply", "--whitespace=error-all", patch], 0)
    after = inventory(root)
    assert all(after.get(p) == h for p, h in before.items())
    assert set(after) - set(before) == {str(p) for p in NEW}
    save_hashes(evidence, "candidate-contract.sha256", after)
    run("legacy-candidate", [*build, "-p:LegacyOnly=true"], 0)
    run("positive-build", build, 0)
    exe = root / SUITE / "bin/Release/net10.0/Independent.dll"
    produced = root / CONTRACT / "bin/Release/net10.0/WorldSpatial.Contracts.dll"
    loaded = exe.parent / "WorldSpatial.Contracts.dll"
    contract_sha = sha(produced)
    assert contract_sha == sha(loaded)
    positive = run("positive", ["dotnet", exe], 0)
    proof = re.search(r"ST-C02 CONTRACT PASS assertions=(\d+); worldInstances=0; providers=N/A", positive.stdout)
    assert proof and int(proof[1]) == 12 and len(re.findall(r"(?m)^ASSERT ", positive.stdout)) == 12
    lines = (root / SUITE / "Negative.cs").read_text().splitlines()
    negatives = []
    for case, (expected, needle) in CASES.items():
        line = next(i for i, value in enumerate(lines, start=1) if needle in value)
        result = run(case, [*build, f"-p:ProbeCase={case}"], 1)
        errors = set(re.findall(r"Negative\.cs\((\d+),\d+\): error (CS\d+):", result.stdout + result.stderr))
        all_codes = set(re.findall(r"\berror (CS\d+):", result.stdout + result.stderr))
        assert errors == {(str(line), expected)} and all_codes == {expected}, (case, errors, all_codes)
        negatives.append({"case": case, "line": line, "diagnostic": expected, "exit": 1})
    assert inventory(root) == after and all(sha(root / p) == h for p, h in suite_hashes.items())
    assert sha(produced) == contract_sha
    report = {"status": "PASS", "base": BASE, "productPatchSha": PATCH_SHA, "assertions": 12,
              "legacyBaselineCompile": 0, "legacyCandidateCompile": 0, "negativeCompile": negatives,
              "actualContractDllSha": contract_sha, "worldInstances": 0, "actualProviderIds": []}
    (evidence / "result.json").write_text(json.dumps(report, indent=2) + "\n")
    print(json.dumps(report))


if __name__ == "__main__":
    main()

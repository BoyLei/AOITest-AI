#!/usr/bin/env python3
"""Independent typed static exact-geometry validation and real path mutants."""
import argparse
import hashlib
import json
import re
import shutil
import subprocess
from pathlib import Path

BASE = "dd985f37135c8338ddbccd2fb7ee4af62a8c5142"
PATCH_SHA = "37e1b8c2d5460cbe63f529abcb49c24438bccf6c27cb280c1e7f691f16e48776"
TOP = Path("Experiments/AOI/WorldSpatialV1")
SUITE = Path("tests/Independent/StaticV2/E01")
SRC = Path("Precision/StaticPrecisionEvaluator.cs")
PROJECT = Path("Precision/WorldSpatial.A16.csproj")
PRODUCT = Path("Precision/bin/Release/net10.0/WorldSpatial.A16.dll")
LOADED = SUITE / "bin/Release/net10.0/WorldSpatial.A16.dll"
EXE = SUITE / "bin/Release/net10.0/Independent.dll"


def sha(path):
    return hashlib.sha256(path.read_bytes()).hexdigest()


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--root", type=Path, required=True)
    parser.add_argument("--product-patch", type=Path, required=True)
    parser.add_argument("--evidence", type=Path, required=True)
    args = parser.parse_args()
    root, patch, evidence = (p.resolve() for p in (args.root, args.product_patch, args.evidence))
    world = root / TOP
    assert root != evidence and root not in evidence.parents
    assert (root / ".git").is_file()
    assert subprocess.check_output(["git", "-C", str(root), "rev-parse", "HEAD"], text=True).strip() == BASE
    assert subprocess.run(["git", "-C", str(root), "symbolic-ref", "-q", "HEAD"], capture_output=True).returncode == 1
    assert sha(patch) == PATCH_SHA
    evidence.mkdir()
    commands = []
    def run(label, command, cwd, expected):
        argv = [str(x) for x in command]
        result = subprocess.run(argv, cwd=cwd, capture_output=True, text=True)
        for suffix, content in (("stdout", result.stdout), ("stderr", result.stderr), ("exit", str(result.returncode) + "\n")):
            (evidence / f"{label}.{suffix}").write_text(content)
        commands.append({"label": label, "argv": argv, "cwd": str(cwd), "exit": result.returncode})
        (evidence / "commands.jsonl").write_text("".join(json.dumps(row) + "\n" for row in commands))
        assert result.returncode == expected, (label, result.returncode, result.stdout, result.stderr)
        return result
    run("product-reverse-check", ["git", "apply", "--reverse", "--check", patch], root, 0)
    files = [PROJECT, Path("Geometry/WorldSpatial.A05.csproj"), Path("Contracts/WorldSpatial.Contracts.csproj")]
    for sub in ("Precision", "Geometry", "Contracts/Public", "Contracts/Ports"):
        files.extend(p.relative_to(world) for p in (world / sub).glob("*.cs"))
    files.extend(SUITE / f for f in ("Program.cs", "Legacy.cs", "NegativeDynamic.cs", "Independent.csproj", "VerifyE01.py", "README.md"))
    hashes = {p: sha(world / p) for p in sorted(files)}
    (evidence / "frozen.sha256").write_text("".join(f"{h}  {p}\n" for p, h in hashes.items()))
    build = ["-c", "Release", "-m:1", "-nr:false", "-p:BuildInParallel=false",
             "--configfile", world / "tests/Independent/A23/R0/NuGet.Config"]

    # Recreate only real baseline compiled leaves; old dynamic and legacy static API are checked before/after.
    baseline = evidence / "isolated-baseline"
    baseline.mkdir()
    for name in hashes:
        if name == SRC:
            continue
        dest = baseline / name
        dest.parent.mkdir(parents=True, exist_ok=True)
        if name.is_relative_to(SUITE):
            shutil.copy2(world / name, dest)
        else:
            original = subprocess.check_output(["git", "-C", str(root), "show", f"{BASE}:{TOP / name}"])
            dest.write_bytes(original)
            if name != PROJECT:
                assert sha(dest) == hashes[name], name
    run("legacy-baseline", ["dotnet", "build", baseline / SUITE / "Independent.csproj", *build, "-p:LegacyOnly=true"], baseline, 0)
    run("legacy-candidate", ["dotnet", "build", world / SUITE / "Independent.csproj", *build, "-p:LegacyOnly=true"], world, 0)
    run("positive-build", ["dotnet", "build", world / SUITE / "Independent.csproj", *build], world, 0)
    result = run("positive", ["dotnet", world / EXE], world, 0)
    proof = re.search(r"ST-E01 TYPED PASS assertions=(\d+); worldInstances=0; providers=N/A", result.stdout)
    assert proof and int(proof[1]) == 79 and len(re.findall(r"(?m)^ASSERT ", result.stdout)) == 79
    normal_dll = sha(world / PRODUCT)
    assert normal_dll == sha(world / LOADED)
    negative = run("negative-dynamic", ["dotnet", "build", world / SUITE / "Independent.csproj", *build, "-p:RejectDynamic=true"], world, 1)
    line = next(i for i, text in enumerate((world / SUITE / "NegativeDynamic.cs").read_text().splitlines(), 1)
                if "evaluator.EvaluateStatic(observer, entity" in text)
    assert set(re.findall(r"NegativeDynamic\.cs\((\d+),\d+\): error (CS\d+):", negative.stdout + negative.stderr)) == {(str(line), "CS1503")}
    assert set(re.findall(r"\berror (CS\d+):", negative.stdout + negative.stderr)) == {"CS1503"}
    original = (world / SRC).read_text()
    exact = ("PrecisionVerdict verdict = view.Intersects(geometry) ? PrecisionVerdict.Visible : PrecisionVerdict.Outside;\n"
             "            return new PrecisionResult(verdict, PrecisionDecision.ExactGeometry, false, false);")
    legacy = ("return legacy.EvaluateStatic(observer, new EntityHandle(Owner, checked((int)key.LocalId), key.SceneEpoch),\n"
              "                view, new PrecisionCoverage(WorldSpatial.V1.Ports.IndexLayer.Static, 0, false,\n"
              "                    ReadOnlySpan<WorldSpatial.V1.Ports.CellKey>.Empty), geometry);")
    cases = (
        ("slot", [("key.LocalId != geometry.Entity.LocalId)",
                   "key.LocalId < 0 || key.LocalId > int.MaxValue || key.LocalId != geometry.Entity.LocalId)")],
         "N-E01.NO_SLOT_NARROWING"),
        ("legacy-cache", [("public StaticPrecisionEvaluator(WorldSession owner)",
                           "private readonly LocalPrecisionEvaluator legacy;\n\n        public StaticPrecisionEvaluator(WorldSession owner)"),
                          ("Owner = owner;", "Owner = owner;\n            legacy = new LocalPrecisionEvaluator(owner, 8);"),
                          (exact, legacy)], "N-E01.NO_LEGACY_CACHE")
    )
    receipts = []
    for label, replacements, failure in cases:
        scratch = evidence / ("isolated-" + label)
        scratch.mkdir()
        for name in hashes:
            dest = scratch / name
            dest.parent.mkdir(parents=True, exist_ok=True)
            shutil.copy2(world / name, dest)
        modified = original
        for old, new in replacements:
            assert modified.count(old) == 1
            modified = modified.replace(old, new, 1)
        source = scratch / SRC
        source.write_text(modified)
        assert [name for name, h in hashes.items() if sha(scratch / name) != h] == [SRC]
        (evidence / f"{label}.mutation.json").write_text(json.dumps(
            {"originalSha": hashes[SRC], "mutatedSha": sha(source), "replacements": replacements}, indent=2) + "\n")
        run(label + "-build", ["dotnet", "build", scratch / SUITE / "Independent.csproj", *build], scratch, 0)
        mutant_dll = sha(scratch / PRODUCT)
        assert mutant_dll == sha(scratch / LOADED) and mutant_dll != normal_dll
        red = run(label + "-run", ["dotnet", scratch / EXE], scratch, 1)
        assert red.stderr.strip() == "ST-E01 FAIL " + failure and "TYPED PASS" not in red.stdout
        for name, h in hashes.items():
            if name != SRC:
                assert sha(scratch / name) == h
        receipts.append({"mutant": label, "assertion": failure, "exit": 1, "actualProductDllSha": mutant_dll,
                         "unchangedConsumerSource": sha(scratch / SUITE / "Program.cs")})
    assert all(sha(world / name) == h for name, h in hashes.items())
    report = {"status": "PASS", "base": BASE, "productPatchSha": PATCH_SHA, "assertions": 79,
              "legacyBaselineCompile": 0, "legacyCandidateCompile": 0, "negativeCompile": "CS1503",
              "mutants": receipts, "actualProductDllSha": normal_dll, "worldInstances": 0, "actualProviderIds": []}
    (evidence / "result.json").write_text(json.dumps(report, indent=2) + "\n")
    print(json.dumps(report))


if __name__ == "__main__":
    main()

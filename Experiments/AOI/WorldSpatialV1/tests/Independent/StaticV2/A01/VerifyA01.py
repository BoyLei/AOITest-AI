#!/usr/bin/env python3
"""Independent A17 A01 actual-product-only proof and isolated true mutations."""
import argparse
import hashlib
import json
import re
import shutil
import subprocess
from pathlib import Path

TOP = Path("Experiments/AOI/WorldSpatialV1")
SUITE = Path("tests/Independent/StaticV2/A01")
BASE = "475259dabfd39b34caa51ac9d4475326ae8b9f81"
PATCH_SHA = "a1679e8266db56101bfa79cb5378a99f8112b32e25cf16fd8a05a54dc967345d"
PROJECT = SUITE / "Independent.csproj"
EXE = SUITE / "bin/Release/net10.0/Independent.dll"
A17 = Path("PresentationBoundary/bin/Release/net10.0/WorldSpatial.A17.dll")
LOADED = SUITE / "bin/Release/net10.0/WorldSpatial.A17.dll"
BOUNDARY = Path("PresentationBoundary/StaticZonePresentationBoundary.cs")
EVENT = Path("PresentationBoundary/StaticZoneTransition.cs")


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

    def run(label, argv, cwd, expected):
        argv = [str(part) for part in argv]
        result = subprocess.run(argv, cwd=cwd, capture_output=True, text=True)
        for suffix, content in (("stdout", result.stdout), ("stderr", result.stderr),
                                ("exit", str(result.returncode) + "\n")):
            (evidence / f"{label}.{suffix}").write_text(content)
        commands.append({"label": label, "command": argv, "cwd": str(cwd), "exit": result.returncode})
        (evidence / "commands.jsonl").write_text("".join(json.dumps(row) + "\n" for row in commands))
        assert result.returncode == expected, (label, result.returncode, result.stdout, result.stderr)
        return result

    run("product-reverse", ["git", "apply", "--reverse", "--check", patch], root, 0)
    files = [p.relative_to(world) for p in (world / "PresentationBoundary").glob("*.cs")]
    files.append(Path("PresentationBoundary/WorldSpatial.A17.csproj"))
    files.append(Path("Contracts/WorldSpatial.Contracts.csproj"))
    for directory in ("Public", "Ports"):
        files.extend(p.relative_to(world) for p in (world / "Contracts" / directory).glob("*.cs"))
    files.extend(p.relative_to(world) for p in (world / SUITE).iterdir() if p.is_file())
    hashes = {p: sha(world / p) for p in sorted(files)}
    (evidence / "frozen.sha256").write_text("".join(f"{h}  {p}\n" for p, h in hashes.items()))
    build = ["-c", "Release", "-m:1", "-nr:false", "-p:BuildInParallel=false",
             "--configfile", world / "tests/Independent/A23/R0/NuGet.Config"]
    run("positive-build", ["dotnet", "build", world / PROJECT, *build], world, 0)
    positive = run("positive", ["dotnet", world / EXE], world, 0)
    assert re.search(r"ST-A01 PURE PASS assertions=308; worldInstances=0; providers=N/A", positive.stdout)
    assert len(re.findall(r"(?m)^ASSERT ", positive.stdout)) == 308
    normal_dll = sha(world / A17)
    assert normal_dll == sha(world / LOADED)

    run("control-build", ["dotnet", "build", world / PROJECT, *build, "-p:Probe=CONTROL"], world, 0)
    negatives = (
        ("BAD_KEY", "CS1503", "N-A01.DYNAMIC_KEY"),
        ("BAD_BATCH", "CS1503", "N-A01.DYNAMIC_BATCH"),
        ("BAD_MISSING", "CS7036", "N-A01.MISSING_VERSION"),
        ("BAD_ASSIGN", "CS0200", "N-A01.READONLY"),
    )
    compiler_receipts = []
    lines = (world / SUITE / "Negative.cs").read_text().splitlines()
    for mode, code, marker in negatives:
        expected_line = next(i for i, line in enumerate(lines, 1) if marker in line)
        result = run(mode, ["dotnet", "build", world / PROJECT, *build, "-p:Probe=" + mode], world, 1)
        diagnostic = re.findall(r"Negative\.cs\((\d+),\d+\): error (CS\d+):", result.stdout + result.stderr)
        assert diagnostic and set(diagnostic) == {(str(expected_line), code)}, (mode, diagnostic)
        assert set(re.findall(r"\berror (CS\d+):", result.stdout + result.stderr)) == {code}
        compiler_receipts.append({"mode": mode, "code": code, "line": expected_line, "exit": 1})

    # Mutate actual products only in two separate source copies. Run normal consumer, no fault switches.
    old_loop = """            }

            for (int i = 0; i < changes.Length; i++)
            {
                StaticZoneChange change = changes[i];
                if (change.Old != change.New)"""
    new_loop = """                if (change.Old != change.New)"""
    mutants = (
        ("half-batch", BOUNDARY, old_loop, new_loop, "N-A01.HALF_BATCH.zero-delivery"),
        ("missing-epoch", EVENT, "Key = key;", "Key = new StaticKey(key.Owner, key.SceneId, key.LocalId, 1);",
         "N-A01.MISSING_EPOCH.first"),
    )
    mutation_receipts = []
    for label, source, old, new, first_failure in mutants:
        scratch = evidence / ("isolated-" + label)
        scratch.mkdir()
        for path in hashes:
            target = scratch / path
            target.parent.mkdir(parents=True, exist_ok=True)
            shutil.copy2(world / path, target)
        original = (scratch / source).read_text()
        assert original.count(old) == 1
        (scratch / source).write_text(original.replace(old, new, 1))
        assert [path for path, h in hashes.items() if sha(scratch / path) != h] == [source]
        (evidence / f"{label}.mutation.txt").write_text(
            f"source={source}\nsource-sha={hashes[source]}\nmutant-sha={sha(scratch / source)}\nold:\n{old}\nnew:\n{new}\n")
        run(label + "-build", ["dotnet", "build", scratch / PROJECT, *build], scratch, 0)
        mutant_hash = sha(scratch / A17)
        assert mutant_hash != normal_dll and mutant_hash == sha(scratch / LOADED)
        failed = run(label + "-run", ["dotnet", scratch / EXE], scratch, 1)
        assert failed.stderr.strip() == "ST-A01 FAIL " + first_failure
        assert "PURE PASS" not in failed.stdout
        assert all(sha(scratch / path) == h for path, h in hashes.items() if path != source)
        mutation_receipts.append({"mode": label, "firstFailure": first_failure, "exit": 1,
                                  "actualProductDllSha": mutant_hash,
                                  "consumerSourceSha": sha(scratch / SUITE / "Program.cs")})
    assert all(sha(world / path) == h for path, h in hashes.items())
    report = {"status": "PASS", "base": BASE, "productPatchSha": PATCH_SHA, "assertions": 308,
              "compileRejects": compiler_receipts, "actualProductDllSha": normal_dll,
              "mutants": mutation_receipts, "sourceLeaves": len(hashes),
              "worldInstances": 0, "providerIds": [], "scope": "ST-A01 typed A17 only"}
    (evidence / "result.json").write_text(json.dumps(report, indent=2) + "\n")
    print(json.dumps(report))


if __name__ == "__main__":
    main()

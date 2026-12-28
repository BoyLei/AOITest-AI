#!/usr/bin/env python3
"""Verify independent ST-V01 priority through frozen product and two actual mutants."""
import argparse
import hashlib
import json
import re
import shutil
import subprocess
from pathlib import Path

BASE = "8014788decd488e0e4476e552548988a112a0ca0"
PATCH_SHA = "8634733e255555324e254281ac70b380b96f87e4ba866ad3b65380c2fec22e69"
TOP = Path("Experiments/AOI/WorldSpatialV1")
SUITE = Path("tests/Independent/StaticV2/V01")
SRC = Path("StaticObservers/StaticCellResolver.cs")
PROJECT = Path("StaticObservers/WorldSpatial.StaticObservers.csproj")
PRODUCT = Path("StaticObservers/bin/Release/net10.0/WorldSpatial.StaticObservers.dll")
LOADED = SUITE / "bin/Release/net10.0/WorldSpatial.StaticObservers.dll"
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
    assert (root / ".git").is_file(), "isolated worktree required"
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
    files = [SRC, PROJECT, Path("Contracts/WorldSpatial.Contracts.csproj")]
    files.extend(SUITE / f for f in ("Program.cs", "Independent.csproj", "VerifyV01.py", "README.md"))
    for sub in ("Public", "Ports"):
        files.extend(p.relative_to(world) for p in (world / "Contracts" / sub).glob("*.cs"))
    hashes = {p: sha(world / p) for p in sorted(files)}
    (evidence / "frozen.sha256").write_text("".join(f"{h}  {p}\n" for p, h in hashes.items()))
    build = ["-c", "Release", "-m:1", "-nr:false", "-p:BuildInParallel=false",
             "--configfile", world / "tests/Independent/A23/R0/NuGet.Config"]
    run("positive-build", ["dotnet", "build", world / SUITE / "Independent.csproj", *build], world, 0)
    result = run("positive", ["dotnet", world / EXE], world, 0)
    proof = re.search(r"ST-V01 PURE PASS assertions=(\d+); worldInstances=0; providers=N/A", result.stdout)
    assert proof and int(proof[1]) == 172 and len(re.findall(r"(?m)^ASSERT ", result.stdout)) == 172
    normal_dll = sha(world / PRODUCT)
    assert normal_dll == sha(world / LOADED)
    original = (world / SRC).read_text()
    baseline_source = subprocess.check_output(["git", "-C", str(root), "show", f"{BASE}:{TOP / SRC}"]).decode()
    assert baseline_source.endswith("    }\n}\n")
    assert original.startswith(baseline_source[:-len("    }\n}\n")])
    assert original.count("TryResolveRegion(view.") == 2
    assert "new HashSet<" not in original.split("public static bool TryResolveView(", 1)[1]
    old_priority = "preloadOnlyCells.ExceptWith(visibleCells);"
    cases = (
        ("double-count", old_priority, "preloadOnlyCells.ExceptWith(Array.Empty<CellKey>());", "N-V01.OVERLAP"),
        ("reverse-priority", old_priority, "visibleCells.ExceptWith(preloadOnlyCells);", "N-V01.VISIBLE_PRIORITY")
    )
    receipts = []
    for label, old, new, failure in cases:
        scratch = evidence / ("isolated-" + label)
        scratch.mkdir()
        for name in hashes:
            dest = scratch / name
            dest.parent.mkdir(parents=True, exist_ok=True)
            shutil.copy2(world / name, dest)
        assert original.count(old) == 1
        source = scratch / SRC
        source.write_text(original.replace(old, new, 1))
        assert [name for name, h in hashes.items() if sha(scratch / name) != h] == [SRC]
        (evidence / f"{label}.mutation.txt").write_text(
            f"source SHA {hashes[SRC]}\nmutated SHA {sha(source)}\nreplace:\n{old}\nwith:\n{new}\n")
        run(label + "-build", ["dotnet", "build", scratch / SUITE / "Independent.csproj", *build], scratch, 0)
        mutant_dll = sha(scratch / PRODUCT)
        assert mutant_dll == sha(scratch / LOADED) and mutant_dll != normal_dll
        red = run(label + "-run", ["dotnet", scratch / EXE], scratch, 1)
        assert red.stderr.strip() == "ST-V01 FAIL " + failure and "PURE PASS" not in red.stdout
        for name, h in hashes.items():
            if name != SRC:
                assert sha(scratch / name) == h
        receipts.append({"mutant": label, "assertion": failure, "exit": 1, "actualProductDllSha": mutant_dll,
                         "unchangedConsumerSource": sha(scratch / SUITE / "Program.cs")})
    assert all(sha(world / name) == h for name, h in hashes.items())
    report = {"status": "PASS", "base": BASE, "productPatchSha": PATCH_SHA, "assertions": 172,
              "mutants": receipts, "actualProductDllSha": normal_dll, "worldInstances": 0, "actualProviderIds": []}
    (evidence / "result.json").write_text(json.dumps(report, indent=2) + "\n")
    print(json.dumps(report))


if __name__ == "__main__":
    main()

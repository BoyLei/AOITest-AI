#!/usr/bin/env python3
"""Independent ST-G04 pure geometry tests and isolated actual implementation mutants."""
import argparse
import hashlib
import json
import shutil
import subprocess
from pathlib import Path
import re

BASE = "e136f47ee11a03b34f2f5bf8cc12846af02e35b1"
TOP = "Experiments/AOI/WorldSpatialV1"
SUITE = Path("tests/Independent/StaticV2/G04")
SRC = Path("StaticObservers/StaticCellResolver.cs")
PROJECT = Path("StaticObservers/WorldSpatial.StaticObservers.csproj")


def sha(path):
    return hashlib.sha256(path.read_bytes()).hexdigest()


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--root", type=Path, required=True)
    parser.add_argument("--evidence", type=Path, required=True)
    args = parser.parse_args()
    root = args.root.resolve()
    world = root / TOP
    evidence = args.evidence.resolve()
    assert root != evidence and root not in evidence.parents
    evidence.mkdir()
    head = subprocess.check_output(["git", "-C", str(root), "rev-parse", "HEAD"], text=True).strip()
    assert head == BASE
    files = [SRC, PROJECT, SUITE / "Program.cs", SUITE / "Independent.csproj", SUITE / "VerifyG04.py",
             SUITE / "README.md", Path("Contracts/WorldSpatial.Contracts.csproj")]
    for subdirectory in ("Public", "Ports"):
        files.extend(p.relative_to(world) for p in (world / "Contracts" / subdirectory).glob("*.cs"))
    hashes = {name: sha(world / name) for name in files}
    (evidence / "frozen.sha256").write_text("".join(f"{digest}  {name}\n" for name,digest in sorted(hashes.items())))
    config = world / "tests/Independent/A23/R0/NuGet.Config"
    commands = []
    def run(label, command, cwd, expected):
        string_command = [str(item) for item in command]
        result = subprocess.run(string_command, cwd=cwd, capture_output=True, text=True)
        for key, value in (("stdout", result.stdout), ("stderr", result.stderr), ("exit", str(result.returncode) + "\n")):
            (evidence / (label + "." + key)).write_text(value)
        commands.append({"label": label, "argv": string_command, "cwd": str(cwd), "exit": result.returncode})
        (evidence / "commands.jsonl").write_text("".join(json.dumps(row) + "\n" for row in commands))
        assert result.returncode == expected, (label, result.returncode, result.stdout, result.stderr)
        return result
    build_common = ["-c", "Release", "-m:1", "-nr:false", "-p:BuildInParallel=false", "--configfile", config]
    run("positive-build", ["dotnet", "build", world / SUITE / "Independent.csproj", *build_common], world, 0)
    exe = world / SUITE / "bin/Release/net10.0/Independent.dll"
    normal = run("positive", ["dotnet", exe], world, 0)
    proof = re.search(r"ST-G04 PURE PASS assertions=(\d+); providers=N/A; noWorld=true", normal.stdout)
    assert proof and len(re.findall(r"(?m)^ASSERT ", normal.stdout)) == int(proof[1])
    product_dll = world / "StaticObservers/bin/Release/net10.0/WorldSpatial.StaticObservers.dll"
    loaded = world / SUITE / "bin/Release/net10.0/WorldSpatial.StaticObservers.dll"
    assert sha(product_dll) == sha(loaded)
    original = (world / SRC).read_text()
    cases = (
        ("truncate", "int x = WorldConventions.PointCell(worldX, cellWidth);",
         "int x = (int)(worldX / cellWidth);", "N-G04.ROUND_NEGATIVE"),
        ("coarse", "cell = new CellKey(IndexLayer.Static, x, z);",
         "cell = new CellKey(IndexLayer.Coarse, x, z);", "N-G04.STATIC_LAYER"),
    )
    receipts = []
    for label, before, after, assertion in cases:
        assert original.count(before) == 1
        scratch = evidence / ("isolated-" + label)
        scratch.mkdir()
        for name in hashes:
            dest = scratch / name
            dest.parent.mkdir(parents=True, exist_ok=True)
            shutil.copy2(world / name, dest)
        mutated = scratch / SRC
        mutated.write_text(original.replace(before, after, 1))
        changed = [str(name) for name, h in hashes.items() if sha(scratch / name) != h]
        assert changed == [str(SRC)]
        (evidence / (label + ".mutant.txt")).write_text(
            f"before SHA {hashes[SRC]}\nmutated SHA {sha(mutated)}\nreplace: {before}\nby: {after}\n")
        run(label + "-build", ["dotnet", "build", scratch / SUITE / "Independent.csproj", *build_common], scratch, 0)
        private_product = scratch / "StaticObservers/bin/Release/net10.0/WorldSpatial.StaticObservers.dll"
        private_loaded = scratch / SUITE / "bin/Release/net10.0/WorldSpatial.StaticObservers.dll"
        assert sha(private_product) == sha(private_loaded) and sha(private_product) != sha(product_dll)
        mutant_exe = scratch / SUITE / "bin/Release/net10.0/Independent.dll"
        result = run(label + "-run", ["dotnet", mutant_exe], scratch, 1)
        assert result.stderr.strip() == "ST-G04 FAIL " + assertion and "PURE PASS" not in result.stdout
        for name, h in hashes.items():
            if name != SRC:
                assert sha(scratch / name) == h
        receipts.append({"mutant": label, "assertion": assertion, "exit": 1, "actualProductDllSha": sha(private_product),
                         "unchangedConsumerSource": sha(scratch / SUITE / "Program.cs")})
    assert all(sha(world / name) == h for name, h in hashes.items())
    report = {"status": "PASS", "base": head, "assertions": int(proof[1]), "mutants": receipts,
              "actualProductDllSha": sha(product_dll), "worldInstances": 0, "actualProviderIds": []}
    (evidence / "result.json").write_text(json.dumps(report, indent=2) + "\n")
    print(json.dumps(report))


if __name__ == "__main__":
    main()

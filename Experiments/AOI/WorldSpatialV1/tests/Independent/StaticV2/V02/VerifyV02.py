#!/usr/bin/env python3
"""Verify ST-V02 normal source and the two real isolated source mutants."""
import argparse
import hashlib
import json
import re
import shutil
import subprocess
from pathlib import Path

BASE = "f534bdf9390f9813a866aa462e23d97d10920fd3"
PATCH_SHA = "3295fdf91db93064ea5d9823b0303b969599b44f8a0eb8efb1be18a1268f08ce"
SOURCE_SHA = "3bf55bb9fd5537d4ec12d61552f6645e1e3d4f0ca6c073cb2707524ae2fc5ef8"
PROJECT_SHA = "514c0ae7b104a72111f1c5f960a3755c69b4166a11ae971965b10cd14fefd7ec"
TOP = Path("Experiments/AOI/WorldSpatialV1")
SUITE = Path("tests/Independent/StaticV2/V02")
SRC = Path("StaticObservers/StaticSubscriptionBook.cs")
PROJECT = Path("StaticObservers/WorldSpatial.StaticObservers.csproj")
RESOLVER = Path("StaticObservers/StaticCellResolver.cs")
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
    assert (root / ".git").is_file()
    assert subprocess.check_output(["git", "-C", str(root), "rev-parse", "HEAD"], text=True).strip() == BASE
    assert subprocess.run(["git", "-C", str(root), "symbolic-ref", "-q", "HEAD"], capture_output=True).returncode == 1
    assert sha(patch) == PATCH_SHA
    assert sha(world / SRC) == SOURCE_SHA and sha(world / PROJECT) == PROJECT_SHA
    evidence.mkdir()
    commands = []

    def run(label, argv, cwd, expected):
        argv = [str(x) for x in argv]
        result = subprocess.run(argv, cwd=cwd, capture_output=True, text=True, timeout=120)
        for suffix, content in (("stdout", result.stdout), ("stderr", result.stderr),
                                ("exit", str(result.returncode) + "\n")):
            (evidence / f"{label}.{suffix}").write_text(content)
        commands.append({"label": label, "argv": argv, "cwd": str(cwd), "exit": result.returncode})
        (evidence / "commands.jsonl").write_text("".join(json.dumps(row) + "\n" for row in commands))
        assert result.returncode == expected, (label, result.returncode, result.stdout, result.stderr)
        return result

    run("reverse-check", ["git", "apply", "--reverse", "--check", patch], root, 0)
    files = [SRC, PROJECT, RESOLVER, Path("Contracts/WorldSpatial.Contracts.csproj")]
    for sub in ("Public", "Ports"):
        files.extend(p.relative_to(world) for p in (world / "Contracts" / sub).glob("*.cs"))
    files.extend(SUITE / name for name in ("Program.cs", "Independent.csproj", "VerifyV02.py", "README.md"))
    hashes = {p: sha(world / p) for p in sorted(files)}
    (evidence / "frozen.sha256").write_text("".join(f"{h}  {p}\n" for p, h in hashes.items()))
    build = ["-c", "Release", "-m:1", "-nr:false", "-p:BuildInParallel=false",
             "--configfile", world / "tests/Independent/A23/R0/NuGet.Config"]
    run("positive-build", ["dotnet", "build", world / SUITE / "Independent.csproj", *build], world, 0)
    result = run("positive", ["dotnet", world / EXE], world, 0)
    assert result.stdout.strip().endswith("PASS assertions=1901")
    labels = re.findall(r"(?m)^ASSERT \d+ (.+)$", result.stdout)
    assert len(labels) == len(set(labels)) == 1901
    dll = sha(world / PRODUCT)
    assert dll == sha(world / LOADED)
    original = (world / SRC).read_text()
    old_revision = ("                currentView.Preload == view.Preload &&\n"
                    "                ReferenceEquals(currentView.VisibleFootprint, view.VisibleFootprint) &&\n"
                    "                ReferenceEquals(currentView.PreloadFootprint, view.PreloadFootprint) &&\n"
                    "                visibleFootprintVersion == visibleVersion &&\n"
                    "                preloadFootprintVersion == preloadVersion)")
    variants = (
        ("rect-only", "revision", old_revision, "                currentView.Preload == view.Preload)",
         "N-V02.rect-only.delta"),
        ("rescan-noop", "noop", "            if (hasView &&\n",
         "            if (hasView && ViewRevision == 0 &&\n", "N-V02.noop.classifications"),
    )
    receipts = []
    for name, mode, old, new, label in variants:
        scratch = evidence / ("isolated-" + name)
        scratch.mkdir()
        for file in hashes:
            dest = scratch / file
            dest.parent.mkdir(parents=True, exist_ok=True)
            shutil.copy2(world / file, dest)
        assert original.count(old) == 1
        (scratch / SRC).write_text(original.replace(old, new, 1))
        assert [file for file, h in hashes.items() if sha(scratch / file) != h] == [SRC]
        (evidence / (name + ".mutation.txt")).write_text(
            f"source SHA {SOURCE_SHA}\nmutated SHA {sha(scratch / SRC)}\nreplace:\n{old}\nwith:\n{new}\n")
        run(name + "-build", ["dotnet", "build", scratch / SUITE / "Independent.csproj", *build], scratch, 0)
        mutant_dll = sha(scratch / PRODUCT)
        assert mutant_dll == sha(scratch / LOADED) and mutant_dll != dll
        red = run(name + "-run", ["dotnet", scratch / EXE, mode], scratch, 1)
        assert red.stdout.strip().splitlines()[-1] == "FAIL " + label and "PASS assertions=" not in red.stdout
        assert all(sha(scratch / file) == h for file, h in hashes.items() if file != SRC)
        receipts.append({"mutant": name, "assertion": label, "exit": 1, "actualProductDllSha": mutant_dll})
    assert all(sha(world / file) == h for file, h in hashes.items())
    report = {"status": "PASS", "base": BASE, "productPatchSha": PATCH_SHA, "assertions": 1901,
              "mutants": receipts, "actualProductDllSha": dll, "worldInstances": 0, "actualProviderIds": []}
    (evidence / "result.json").write_text(json.dumps(report, indent=2) + "\n")
    print(json.dumps(report))


if __name__ == "__main__":
    main()

#!/usr/bin/env python3
"""Actual ST-V03 functional proof and two isolated product-source mutants."""
import argparse
import hashlib
import json
import re
import shutil
import subprocess
from pathlib import Path

BASE = "237747b96d583f6d4e89c5e9ed44d337e7120ef9"
PATCH = "a3c838048f611e11b9398949b0f49f9bbb89b1bf6be97961b22aebfbf97b53a6"
SOURCE = "2bc32964298ad5bddb003957739cefbe496431afff5bba0d28a12fa5cb241165"
TOP = Path("Experiments/AOI/WorldSpatialV1")
SUITE = Path("tests/Independent/StaticV2/V03")
SRC = Path("StaticObservers/StaticSubscriptionBook.cs")
PRODUCT = Path("StaticObservers/bin/Release/net10.0/WorldSpatial.StaticObservers.dll")
LOADED = SUITE / "bin/Release/net10.0/WorldSpatial.StaticObservers.dll"
EXE = SUITE / "bin/Release/net10.0/Independent.dll"


def sha(p):
    return hashlib.sha256(p.read_bytes()).hexdigest()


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
    assert sha(patch) == PATCH and sha(world / SRC) == SOURCE
    evidence.mkdir()
    commands = []

    def run(name, argv, cwd, expected):
        argv = [str(x) for x in argv]
        result = subprocess.run(argv, cwd=cwd, capture_output=True, text=True, timeout=180)
        for suffix, content in (("stdout", result.stdout), ("stderr", result.stderr), ("exit", str(result.returncode) + "\n")):
            (evidence / f"{name}.{suffix}").write_text(content)
        commands.append({"name": name, "argv": argv, "cwd": str(cwd), "exit": result.returncode})
        (evidence / "commands.json").write_text(json.dumps(commands, indent=2) + "\n")
        assert result.returncode == expected, (name, result.returncode, result.stdout, result.stderr)
        return result

    run("reverse-check", ["git", "apply", "--reverse", "--check", patch], root, 0)
    leaves = [SRC, Path("StaticObservers/StaticCellResolver.cs"), Path("StaticObservers/WorldSpatial.StaticObservers.csproj"),
              Path("Contracts/WorldSpatial.Contracts.csproj")]
    for sub in ("Public", "Ports"):
        leaves.extend(p.relative_to(world) for p in (world / "Contracts" / sub).glob("*.cs"))
    leaves.extend(SUITE / name for name in ("Program.cs", "Independent.csproj", "VerifyV03.py", "README.md"))
    hashes = {p: sha(world / p) for p in sorted(leaves)}
    (evidence / "frozen.sha256").write_text("".join(f"{h}  {p}\n" for p,h in hashes.items()))
    build = ["-c","Release","-m:1","-nr:false","-p:BuildInParallel=false","--configfile",world/"tests/Independent/A23/R0/NuGet.Config"]
    run("positive-build", ["dotnet","build",world/SUITE/"Independent.csproj",*build], world, 0)
    result = run("positive", ["dotnet",world/EXE], world, 0)
    labels = re.findall(r"(?m)^ASSERT \d+ (.+)$", result.stdout)
    assert len(labels) == len(set(labels)) == 14530
    assert result.stdout.strip().endswith("V03 PASS assertions=14530; worldInstances=0; providers=N/A")
    dll = sha(world/PRODUCT)
    assert dll == sha(world/LOADED)
    original = (world/SRC).read_text()
    variants = (
        ("shared-remove", "if (observers.Count == 0)", "if (observers.Count >= 0)", "N-V03.SHARED_SURVIVORS"),
        ("stale-observer", "                DetachReverse(observer, cell);", "                // mutant: skip real unregister reverse detach", "N-V03.NO_OLD_REVERSE"),
    )
    receipts = []
    for name, old, new, label in variants:
        scratch = evidence/("isolated-"+name)
        scratch.mkdir()
        for leaf in hashes:
            dst=scratch/leaf
            dst.parent.mkdir(parents=True,exist_ok=True)
            shutil.copy2(world/leaf,dst)
        assert original.count(old)==1
        (scratch/SRC).write_text(original.replace(old,new,1))
        assert [leaf for leaf,h in hashes.items() if sha(scratch/leaf)!=h]==[SRC]
        (evidence/(name+".mutation.txt")).write_text(f"source SHA {SOURCE}\nmutant SHA {sha(scratch/SRC)}\nold:\n{old}\nnew:\n{new}\n")
        run(name+"-build",["dotnet","build",scratch/SUITE/"Independent.csproj",*build],scratch,0)
        mutant_dll=sha(scratch/PRODUCT)
        assert mutant_dll==sha(scratch/LOADED) and mutant_dll!=dll
        red=run(name+"-run",["dotnet",scratch/EXE,"lifecycle"],scratch,1)
        assert red.stderr.strip()=="V03 FAIL "+label and "V03 PASS" not in red.stdout
        assert all(sha(scratch/leaf)==h for leaf,h in hashes.items() if leaf!=SRC)
        receipts.append({"mutant":name,"firstFailure":label,"exit":1,"actualProductDllSha":mutant_dll,
                         "consumerSourceSha":sha(scratch/SUITE/"Program.cs")})
    assert all(sha(world/leaf)==h for leaf,h in hashes.items())
    report={"status":"PASS","base":BASE,"productPatchSha":PATCH,"assertions":len(labels),"sourceLeaves":len(hashes),
            "actualProductDllSha":dll,"mutants":receipts,"worldInstances":0,"actualProviderIds":[],"scope":"V03 only"}
    (evidence/"result.json").write_text(json.dumps(report,indent=2)+"\n")
    print(json.dumps(report))


if __name__=="__main__":
    main()

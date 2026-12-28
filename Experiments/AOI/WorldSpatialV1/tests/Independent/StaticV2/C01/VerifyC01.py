#!/usr/bin/env python3
"""ST-C01 independent contract-only verification. No AOI instance or provider."""
import argparse
import hashlib
import json
import re
import subprocess
from pathlib import Path

BASE = "fbe6a65b0af7b36ec457d2fc96b9e34302991b20"
ROOT = "Experiments/AOI/WorldSpatialV1"
SUITE = ROOT + "/tests/Independent/StaticV2/C01"


def sha(data):
    return hashlib.sha256(data).hexdigest()


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--root", required=True, type=Path)
    parser.add_argument("--evidence", required=True, type=Path)
    args = parser.parse_args()
    root = args.root.resolve()
    evidence = args.evidence.resolve()
    if root == evidence or root in evidence.parents:
        raise ValueError("evidence must be outside the candidate tree")
    evidence.mkdir()
    def git(*arguments):
        return subprocess.check_output(["git", "-C", str(root), *arguments])
    head = git("rev-parse", "HEAD").decode().strip()
    assert head == BASE, head
    inputs = {}
    for relative in (
        ROOT + "/Contracts/Public/IAoiWorld.cs",
        ROOT + "/Contracts/Public/Values.cs"
    ):
        actual = (root / relative).read_bytes()
        baseline = git("show", BASE + ":" + relative)
        assert actual == baseline, f"original dynamic source changed: {relative}"
        inputs[relative] = sha(actual)
    product_contract = root / ROOT / "Contracts"
    actual_key_source = product_contract / "Public" / "StaticKey.cs"
    assert actual_key_source.is_file(), "the real contract StaticKey source is absent"
    all_definitions = []
    for parent in (product_contract / "Public", root / ROOT / "Static"):
        for source in parent.glob("*.cs"):
            for _ in re.finditer(r"\b(?:record\s+(?:struct\s+)?|struct\s+|class\s+)StaticKey\b", source.read_text()):
                all_definitions.append(str(source.relative_to(root)))
    assert all_definitions == [str(actual_key_source.relative_to(root))], all_definitions
    for source in (root / SUITE).rglob("*"):
        if source.is_file() and not {"bin", "obj", "__pycache__"}.intersection(source.relative_to(root / SUITE).parts):
            inputs[str(source.relative_to(root))] = sha(source.read_bytes())
    for relative in (ROOT + "/Contracts/Public/StaticKey.cs", ROOT + "/Contracts/WorldSpatial.Contracts.csproj",
                     ROOT + "/Static/StaticObjectView.cs", ROOT + "/tests/Independent/A23/R0/NuGet.Config"):
        inputs[relative] = sha((root / relative).read_bytes())
    (evidence / "frozen-leaves.sha256").write_text("".join(f"{digest}  {name}\n" for name, digest in sorted(inputs.items())))
    (evidence / "head.txt").write_text(head + "\n")
    world = root / ROOT
    suite = root / SUITE
    config = world / "tests/Independent/A23/R0/NuGet.Config"
    commands = []
    def run(name, command, expected):
        result = subprocess.run([str(x) for x in command], cwd=world, text=True, capture_output=True)
        (evidence / (name + ".stdout")).write_text(result.stdout)
        (evidence / (name + ".stderr")).write_text(result.stderr)
        (evidence / (name + ".exit")).write_text(str(result.returncode) + "\n")
        commands.append({"case": name, "argv": [str(x) for x in command], "exit": result.returncode})
        (evidence / "commands.jsonl").write_text("".join(json.dumps(row) + "\n" for row in commands))
        assert result.returncode == expected, f"{name}: expected exit {expected}, got {result.returncode}"
        return result.stdout + "\n" + result.stderr

    common = ["-c", "Release", "-m:1", "-nr:false", "-p:BuildInParallel=false"]
    positive = suite / "Independent.csproj"
    neg = suite / "Reject/Reject.csproj"
    run("build-positive", ["dotnet", "build", positive, *common, "--configfile", config], 0)
    contract_assembly = product_contract / "bin/Release/net10.0/WorldSpatial.Contracts.dll"
    (evidence / "contract-assembly.sha256").write_text(sha(contract_assembly.read_bytes()) + "\n")
    exe = suite / "bin/Release/net10.0/Independent.dll"
    pos = run("positive", ["dotnet", exe], 0)
    match = re.search(r"ST-C01 CONTRACT PASS assertions=(\d+); contractsOnly=true; noWorld=true", pos)
    assert match and int(match[1]) > 0 and len(re.findall(r"(?m)^ASSERT ", pos)) == int(match[1])
    for field in ("WORLD", "SESSION", "SCENE", "LOCAL", "EPOCH"):
        output = run("fault-" + field.lower(), ["dotnet", exe, "--fault", field], 1)
        assert re.search(r"(?m)^ST-C01 FAIL N-C01\.FIELD\." + field + r"$", output), output
        assert "CONTRACT PASS" not in output
    run("negative-project-control", ["dotnet", "build", neg, *common, "--configfile", config,
                                     "-p:BuildProjectReferences=false"], 0)
    cases = {"IMPLICIT": "CS0029", "EXPLICIT": "CS0030", "REMOVE": "CS1503", "QUERY": "CS1503"}
    source_lines = (suite / "Reject/Negative.cs").read_text().splitlines()
    for name, code in cases.items():
        line = next(i + 1 for i, text in enumerate(source_lines) if "N-C01.COMPILE." + name in text)
        output = run("compile-" + name.lower(), ["dotnet", "build", neg, *common, "--no-restore",
                     "-p:BuildProjectReferences=false", "-p:DefineConstants=C01_" + name], 1)
        diagnostics = set(re.findall(r"(?m)Negative\.cs\((\d+),\d+\): error (CS\d+)", output))
        assert diagnostics == {(str(line), code)}, f"{name} wrong error: {diagnostics}"
        assert set(re.findall(r"\berror (CS\d+)", output)) == {code}, output
    for relative, expected in inputs.items():
        assert sha((root / relative).read_bytes()) == expected, relative
    assert sha(contract_assembly.read_bytes()) == (evidence / "contract-assembly.sha256").read_text().strip()
    result = {
        "status": "PASS", "scope": "ST-C01_CONTRACT_ONLY",
        "assertions": int(match[1]), "equality_faults": 5, "exact_compile_rejects": 4,
        "old_dynamic_source_equal": True, "actual_static_key_assembly": True,
        "providers": [], "worldInstances": 0
    }
    (evidence / "result.json").write_text(json.dumps(result, indent=2) + "\n")
    print(json.dumps(result))


if __name__ == "__main__":
    main()

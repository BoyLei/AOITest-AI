#!/usr/bin/env python3
"""ST-G06 real consumer; exact frozen production closure, actual runtime/compile proof."""
import argparse
import hashlib
import json
from pathlib import Path
import re
import subprocess

PLAN = "58961d4003a9bab70dc1204694da64075326a2487398fd51f7133063c26f2ecc"
PATCH = "78280deb8ba962d1d640b52f9ad4ab94cefb44c73047979dcf36f9eb61e3c642"
CLOSURE = "9bfbc9a060467e784b4137295f3fa8f45bdb99632af4e3f15c77223759e31ff4"
HEAD = "e136f47ee11a03b34f2f5bf8cc12846af02e35b1"
W = "Experiments/AOI/WorldSpatialV1"
D = W + "/tests/Independent/StaticV2/G06"
CASES = (
    ("BAD_CTOR", "CS1729", "ATTACH_EXISTING"),
    ("BAD_FACTORY", "CS1503", "FAKE_FACTORY"),
    ("BAD_WORLD", "CS0200", "SET_WORLD"),
    ("BAD_OWNER", "CS0200", "SET_OWNER"),
    ("BAD_WIDTH", "CS0200", "SET_WIDTH"),
    ("BAD_OPTIONS", "CS8852", "SET_OPTIONS"),
    ("BAD_PRIVATE", "CS1729", "PRIVATE_CTOR"),
)
SUITE = ("CASES.md", "Consumer.csproj", "Program.cs", "Reject.cs", "VerifyG06.py")


def sha(path):
    return hashlib.sha256(path.read_bytes()).hexdigest()


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--root", type=Path, required=True)
    ap.add_argument("--plan", type=Path, required=True)
    ap.add_argument("--patch", type=Path, required=True)
    ap.add_argument("--closure", type=Path, required=True)
    ap.add_argument("--suite-sha", required=True)
    ap.add_argument("--evidence", type=Path, required=True)
    a = ap.parse_args()
    root, evidence = a.root.resolve(), a.evidence.resolve()
    assert root not in evidence.parents and root != evidence and not evidence.exists()
    evidence.mkdir()
    assert sha(a.plan) == PLAN and sha(a.patch) == PATCH and sha(a.closure) == CLOSURE
    assert subprocess.check_output(["git", "-C", str(root), "rev-parse", "HEAD"]).decode().strip() == HEAD
    leafs = dict((name, digest) for digest, name in (r.split("  ",1) for r in a.closure.read_text().splitlines()))
    assert len(leafs) == 129
    for path, digest in leafs.items():
        assert sha(root/path) == digest, path
    suite = root/D
    suite_text = "".join(f"{sha(suite/f)}  {f}\n" for f in SUITE)
    assert hashlib.sha256(suite_text.encode()).hexdigest() == a.suite_sha
    (evidence/"suite.sha256").write_text(suite_text)
    (evidence/"closure.sha256").write_bytes(a.closure.read_bytes())
    commands=[]
    def run(name, command, expected):
        process=subprocess.run([str(x) for x in command], cwd=root/W, text=True, capture_output=True)
        (evidence/(name+".stdout")).write_text(process.stdout)
        (evidence/(name+".stderr")).write_text(process.stderr)
        (evidence/(name+".exit")).write_text(str(process.returncode)+"\n")
        commands.append({"case":name,"argv":[str(x) for x in command],"exit":process.returncode})
        (evidence/"commands.json").write_text(json.dumps(commands,indent=2)+"\n")
        assert process.returncode == expected, (name,process.returncode,process.stdout[-1000:],process.stderr[-1000:])
        return process.stdout+"\n"+process.stderr
    project=suite/"Consumer.csproj"
    config=root/W/"tests/Independent/A23/R0/NuGet.Config"
    build=["dotnet","build",project,"-c","Release","-m:1","-nr:false","-p:BuildInParallel=false","--nologo"]
    run("positive-build", build+["--configfile",config],0)
    out=suite/"bin/Release/net10.0"
    dll=out/"WorldSpatial.StaticV2.G06.Independent.dll"
    # The executed consumer is a separate real assembly. Freeze copied runtime byte identities prior to any compiler probes.
    (evidence/"actual-dlls.sha256").write_text("".join(f"{sha(p)}  {p.name}\n" for p in sorted(out.glob("*.dll"))))
    assert sha(out/"WorldSpatial.StaticIngress.dll") == sha(root/W/"Integration/StaticIngress/bin/Release/net10.0/WorldSpatial.StaticIngress.dll")
    output=run("positive", ["dotnet",dll],0)
    labels=re.findall(r"(?m)^ASSERT ([^ ]+) ",output)
    count=re.search(r"G06 PASS assertions=(\d+) actualProvider=fishmmo-timerwheel-1155a0dee2f9",output)
    assert count and int(count[1]) == len(labels) == len(set(labels)) == 32
    assert all("P-G06.ACTUAL_WIDTH"+x in labels for x in ("8_1","8_2","16_1","16_2"))
    sealed_dll=sha(out/"WorldSpatial.StaticIngress.dll")
    run("compile-control",build+["--no-restore","-p:BuildProjectReferences=false","-p:ProbeFile=Reject.cs"],0)
    src=(suite/"Reject.cs").read_text().splitlines()
    compiled=[]
    for symbol,code,label in CASES:
        line=next(i+1 for i,s in enumerate(src) if "N-G06.COMPILE."+label in s)
        output=run(symbol,build+["--no-restore","-p:BuildProjectReferences=false","-p:ProbeFile=Reject.cs","-p:DefineConstants="+symbol],1)
        diag=set(re.findall(r"Reject\.cs\((\d+),\d+\): error (CS\d+)",output))
        assert diag=={(str(line),code)} and set(re.findall(r"\berror (CS\d+)",output))=={code}, (symbol,diag)
        compiled.append({"symbol":symbol,"label":"N-G06.COMPILE."+label,"line":line,"code":code,"exit":1})
    assert sha(out/"WorldSpatial.StaticIngress.dll") == sealed_dll
    assert all(sha(root/path)==digest for path,digest in leafs.items())
    assert all(line.split("  ",1)[0]==sha(suite/line.split("  ",1)[1]) for line in suite_text.splitlines())
    result={"status":"PASS","card":"ST-G06","productPatchSha":PATCH,"planSha":PLAN,"suiteSha":a.suite_sha,
        "realProductLeafs":len(leafs),"provider":"fishmmo-timerwheel-1155a0dee2f9","worldInstances":2,
        "assertions":len(labels),"physicalGridWitness":4,"compilePositiveControl":True,"compileRejections":compiled,
        "scope":"G06 only; no static Import, no T04 or performances, no Reference instance"}
    (evidence/"receipt.json").write_text(json.dumps(result,indent=2)+"\n")
    print(json.dumps(result,indent=2))


if __name__=="__main__":
    main()

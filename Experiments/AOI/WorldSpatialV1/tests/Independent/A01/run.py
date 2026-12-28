#!/usr/bin/env python3
"""Independent functional runner. Results are versioned, nonempty and reproducible; no timings or Unity claim."""
import argparse, hashlib, json, os, pathlib, re, subprocess, sys
from datetime import datetime,timezone
from pathlib import Path
def digest(data): return hashlib.sha256(data).hexdigest()
def note(blob): return json.dumps(blob,ensure_ascii=False,sort_keys=True,indent=2)+"\n"
HERE=Path(__file__).resolve().parent
args=argparse.ArgumentParser()
args.add_argument("--world-root",required=True,type=Path)
args.add_argument("--out",required=True,type=Path)
args.add_argument("--dotnet",default="dotnet")
a=args.parse_args(); world=a.world_root.resolve(); out=a.out.resolve()
if out.exists(): raise SystemExit("output directory must be new")
out.mkdir(parents=True)
suite=HERE.name
if suite not in ("A01","A04"): raise SystemExit("wrong suite folder")
guard=json.loads((HERE/"binding.json").read_text())
if guard["suite"]!=suite or guard["contractSha"]!="9e6a4ba673b2a0cc25fcf8dca3bffd86584b3c8d92653f28e062b40d9dd05749": raise SystemExit("wrong public contract lock")
def manifest(leafnames,root):
    return "".join(digest((root/name).read_bytes())+"  "+name+"\n" for name in sorted(leafnames))
contractNames=["Contracts/CONTRACT.md","Contracts/WorldSpatial.Contracts.csproj","Contracts/Public/Values.cs","Contracts/Public/IAoiWorld.cs","Contracts/Ports/SpatialPrimitives.cs"]
if digest(manifest(contractNames,world).encode())!=guard["contractSha"]: raise SystemExit("wrong public contracts")
gsrc=world/guard["productDir"]
actual=sorted(p.relative_to(world).as_posix() for p in gsrc.rglob("*") if p.is_file() and p.suffix in (".cs",".csproj") and not set(p.relative_to(gsrc).parts)&{"bin","obj",".git","DevSelfTest","SelfTest","AuthorTest","AuthorTests"})
if actual!=sorted(guard["sources"]) or digest(manifest(actual,world).encode())!=guard["sourceSha"]: raise SystemExit("wrong subject source files/sha")
selfNames=["Program.cs",suite+".Independent.csproj","run.py","binding.json","CASES.md"]
lock=(HERE/"SUITE.sha256").read_bytes()
if lock!=manifest(selfNames,HERE).encode(): raise SystemExit("suite leaves changed")
suiteSha=digest(lock); subject=(world/guard["project"]).resolve()
env={**os.environ,"DOTNET_NOLOGO":"1","DOTNET_CLI_TELEMETRY_OPTOUT":"1","DOTNET_GENERATE_ASPNET_CERTIFICATE":"false"}
def proc(command):return subprocess.run(command,capture_output=True,env=env)
sdk=proc([a.dotnet,"--version"])
if sdk.returncode or sdk.stdout.decode().strip()!=guard["sdk"]:raise SystemExit("wrong SDK or unavailable")
def scrub(s):
    for name,path in (("$WORLD",str(world)),("$SUITE",str(HERE)),("$RUN",str(out)),("$SDK",str(Path(a.dotnet).parent))):
        if path not in ("",".","/"): s=s.replace(path,name)
    return s
def save(name,bin): (out/name).write_text(scrub(bin.decode("utf-8","replace")),encoding="utf-8")
receipt={"suite":suite,"runner":"cloud Linux functional, Mac/HYF2 device not measured","sdk":guard["sdk"],"sourceSha":guard["sourceSha"],"suiteSha":suiteSha,"contractSha":guard["contractSha"],"expectedBase":guard["base"],"startedUtc":datetime.now(timezone.utc).isoformat(),"status":"RUNNING","runs":[]}
def write(): (out/"receipt.json").write_text(note(receipt))
write()
art=out/"artifacts"
build=proc([a.dotnet,"build",str(HERE/(suite+".Independent.csproj")),"-c","Release","--nologo","-m:1","-nr:false","-p:UseSharedCompilation=false","--verbosity","minimal","--artifacts-path",str(art),"-p:ProductProject="+str(subject)])
save("build.log",build.stdout+build.stderr)
if build.returncode: receipt.update(status="BUILD_FAIL");write();raise SystemExit("build failed")
dll=list((art/"bin").glob(suite+".Independent/release/"+suite+".Independent.dll"))
if len(dll)!=1:receipt.update(status="BUILD_FAIL");write();raise SystemExit("missing executable")
for fault,target in {"none":None,**guard["negative"]}.items():
    got=proc([a.dotnet,str(dll[0]),fault])
    name=fault+".jsonl";save(name,got.stdout);save(fault+".stderr",got.stderr)
    try:
        lines=[json.loads(line) for line in got.stdout.splitlines()];asserts=lines[:-1];fin=lines[-1]
        valid=fin["kind"]=="result" and fin["suite"]==suite and fin["fault"]==fault and fin["checks"]==len(asserts) and fin["errors"]==sum(not row["ok"] for row in asserts)
        valid=valid and all(row["kind"]=="assert" and isinstance(row["ok"],bool) and ("expected" in row and "actual" in row) and (row["expected"]==row["actual"])==row["ok"] for row in asserts)
        red=[row["id"] for row in asserts if not row["ok"]]
        if fault=="none": valid=valid and got.returncode==0 and not red and len(asserts)>=guard["minChecks"] and len({row["id"] for row in asserts})==len(asserts)
        else: valid=valid and got.returncode==3 and target in red
    except Exception: valid=False;red=[];asserts=[]
    receipt["runs"].append(dict(fault=fault,checks=len(asserts),expectedRed=target,actualRed=red,exit=got.returncode,log=name,sha=digest((out/name).read_bytes()),ok=bool(valid)))
    write()
    if not valid: receipt.update(status="FAIL");write();raise SystemExit("gate failed for "+fault)
receipt["status"]="PASS";receipt["finishedUtc"]=datetime.now(timezone.utc).isoformat();write()
print(note({"suite":suite,"status":"PASS","checks":receipt["runs"][0]["checks"],"negative":len(receipt["runs"])-1,"suiteSha":suiteSha,"sourceSha":guard["sourceSha"]}))

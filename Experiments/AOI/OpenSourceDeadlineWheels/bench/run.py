import csv,os,platform,shutil,subprocess,sys,pathlib,statistics
from pathlib import Path
root=Path(__file__).resolve().parents[1];os.chdir(root);out=root/'raw';out.mkdir(exist_ok=True);dot=os.environ.get("DOTNET_EXE",shutil.which("dotnet") or "dotnet"); env=dict(os.environ,DOTNET_TieredCompilation="0",DOTNET_CLI_TELEMETRY_OPTOUT="1",DOTNET_gcServer="0")
keys="arm n seed profile hits arm_ms mutate_ms advance_ms p95Frame_ms p95Active_ms maxActive_ms coldCtor_bytes warmArm_bytes warmMutate_bytes warmAdvance_bytes gen0 coldWarmup_bytes".split()
with open(out/'bench.csv','w',buffering=1) as fp:
 w=csv.writer(fp);w.writerow(keys)
 for seed,arms in [(65011,['fish','mark','celerity','fancy']),(65012,['fancy','celerity','mark','fish']),(65013,['mark','fish','fancy','celerity']),(65014,['celerity','fancy','fish','mark'])]:
  for n in [17689,1000000]:
   for p in [0,1]:
    for a in arms:
     cmd=['taskset','-c',os.environ.get('BENCH_CPU','8'),dot,'bin/Release/net10.0/WheelBench.dll','bench',a,str(n),str(seed),str(p)]
     r=subprocess.run(cmd,text=True,stdout=subprocess.PIPE,stderr=subprocess.PIPE,env=env)
     if r.returncode: print(cmd,r.stdout,r.stderr,flush=True);sys.exit(r.returncode)
     line=r.stdout.strip().split(',');assert len(line)==len(keys),(line,keys);w.writerow(line);fp.flush()
print("64 isolated processes finished")

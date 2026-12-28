from pathlib import Path
import subprocess,os
r=Path(__file__).resolve().parents[1];os.chdir(r);exe=os.environ.get("DOTNET_EXE","dotnet")
with open('raw/facade-bench.csv','w') as f:
 f.write("n,seed,profile,hits,arm_ms,mutate_ms,advanceAndDrain_ms,p95Active_ms,ctor_bytes,hot_bytes\n")
 for seed in [65011,65012,65013,65014]:
  for n in [17689,1000000]:
   for b in [0,1]:
    f.write(subprocess.check_output(['taskset','-c',os.environ.get('BENCH_CPU','8'),exe,'facade-test/bin/Release/net10.0/Facade.dll',str(n),str(seed),str(b)],env=dict(os.environ,DOTNET_TieredCompilation='0',DOTNET_gcServer='0'),text=True));f.flush()

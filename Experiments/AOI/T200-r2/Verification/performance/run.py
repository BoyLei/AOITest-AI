import csv,json,os,sys,subprocess,time,platform,shutil
from pathlib import Path
from datetime import datetime,timezone
p=Path(__file__).resolve().parent;runtime=shutil.which('dotnet');assert runtime,'install .NET 10 SDK or add dotnet to PATH';sdk=Path(runtime).resolve().parent;cpu=min(os.sched_getaffinity(0));env=dict(os.environ,DOTNET_ROOT=str(sdk),DOTNET_CLI_HOME=str(p/'home'),DOTNET_TieredCompilation='0',DOTNET_CLI_TELEMETRY_OPTOUT='1',DOTNET_NOLOGO='1')
now=lambda:datetime.now(timezone.utc).isoformat()
small='--small' in sys.argv
pr=p/('small' if small else 'raw');pr.mkdir(exist_ok=True)
n=500 if small else 17689;machine=dict(start=now(),cpu=cpu,affinity=sorted(os.sched_getaffinity(0)),platform=platform.platform(),sdk=subprocess.check_output([sdk/'dotnet','--version'],text=True).strip(),tiered=0,n=n)
(pr/'machine.json').write_text(json.dumps(machine,indent=2))
with (pr/'order.csv').open('w') as out:
 w=csv.writer(out);w.writerow('lane seed pair arm utc elapsed_wall exit load_before load_after'.split())
 schedule=[(seed,lane,j,arm) for seed in ([0] if small else [0,1]) for lane in (['K','U'] if seed==0 else ['U','K']) for j,arm in enumerate(('ON' if small else ('ONNO' if seed==0 else 'NOON')))]
 for seed,lane,j,arm in schedule:
  outcsv=pr/f'{lane}-{seed}-{j}-{arm}.csv';abs0=now();t=time.monotonic();l=os.getloadavg()[0]
  cmd=['taskset','-c',str(cpu),str(sdk/'dotnet')]
  if lane=='K':cmd += [str(p/'bin/known/Long.dll'),str(outcsv),arm,str(n),str(seed),'60','240']
  else: cmd += [str(p/'bin/unknown/Short.dll'),str(outcsv),str(seed),'200','authoritative',str(n),'2']
  env['AOI_PAIR_STRATEGY']={'N':'DirectionalDualBoundsCommittedTime200','O':'DirectionalDualBoundsGrowInPlace'}[arm]
  with outcsv.with_suffix('.log').open('w') as log:q=subprocess.run(cmd,env=env,stdout=log,stderr=subprocess.STDOUT)
  dt=round(time.monotonic()-t,3);w.writerow([lane,seed,j//2,arm,abs0,dt,q.returncode,l,os.getloadavg()[0]]);out.flush();print(outcsv.name,dt,q.returncode,flush=True)
  if q.returncode:print(outcsv.with_suffix('.log').read_text()[-1000:]);sys.exit(2)
  rows=list(csv.DictReader(outcsv.open()));assert [int(r['tick']) for r in rows]==list(range(60,300))

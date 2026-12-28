import os,sys,subprocess,hashlib,csv,time,json,statistics as st,fcntl,math
from pathlib import Path
d=Path(__file__).resolve().parent; reference=d.parent/'results/raw';raw=d/'raw';raw.mkdir(exist_ok=True)
env={k:v for k,v in os.environ.items()if not k.startswith(('AOI_','COMPlus_','DOTNET_','CORECLR_','COR_'))}
env.update(DOTNET_CLI_TELEMETRY_OPTOUT='1',DOTNET_NOLOGO='1',DOTNET_TieredCompilation='0',DOTNET_EnableDiagnostics='0')
groups={0:['C-G','E-G','Q-G','C-N','D-N'],10:['C-N','D-N','C-G','E-G','Q-G'],100:['C-N','D-N','S-N','C-L','W-L','C-G','E-G','Q-G']};guards=('input','samples','commands','adds','removes','TotalSpatialReindexes','TotalActualBodyWrites'); hashes=('body','events','observer')
def get(p):return list(csv.DictReader(p.open()))
def sha(p):return hashlib.sha256(p.read_bytes()).hexdigest()
def same(left,right,cols):
 assert len(left)==len(right)==240,(len(left),len(right))
 for a,b in zip(left,right):
  if not all(a[k]==b[k] for k in cols):raise AssertionError((a['tick'],[(k,a[k],b[k])for k in cols if a[k]!=b[k]]))
def run(tag,seed,r,mode,rep):
 typ,arm=mode.split('-');mark=f'{tag}-{seed}-{r}-{mode}-{rep}';csvp=raw/(mark+'.csv');dll=d/('src-'+typ)/'bin/Release/net10.0/Runner.dll'; t=time.monotonic()
 log=raw/(mark+'.log')
 with log.open('w')as f:proc=subprocess.run(['dotnet',str(dll),str(csvp),arm,str(seed),str(r),tag],env=env,stdout=f,stderr=subprocess.STDOUT)
 if proc.returncode:raise RuntimeError(mark+': '+log.read_text()[-800:])
 row=get(csvp);gold=get(reference/f'audit-s{seed}-{r}-{arm}.csv');same(row,gold,guards)
 if tag=='audit':same(row,gold,hashes);assert all(int(v['checked_entities'])==17689 for v in row)
 else:assert all(row[-1][k]==gold[-1][k] for k in hashes)
 if typ not in ('D','Q'):
  same(row,gold,('body_dirty','main_class','remote_class','main_reads','remote_reads'))
 if typ=='D':assert sum(int(v['body_dirty'])for v in row)==0
 if typ=='Q':assert sum(int(v['main_class'])+int(v['remote_class'])for v in row)==0
 with (d/'order.jsonl').open('a')as f:f.write(json.dumps(dict(mark=mark,elapsed=round(time.monotonic()-t,4),cpu=sorted(os.sched_getaffinity(0)),load=os.getloadavg()[0],sha256=sha(csvp)))+'\n')
 return row
if __name__=='__main__':
 os.sched_setaffinity(0,{8});lock=open('/tmp/aoitest-l1-benchmark.lock','a');fcntl.flock(lock,fcntl.LOCK_EX|fcntl.LOCK_NB); assert not (d/'order.jsonl').exists(),'previous run preserved'
 for seed in (0,1):
  for r,group in groups.items():
   for x in group:run('audit',seed,r,x,'a')
  run('audit',seed,100,'P-N','a');run('audit',seed,100,'P-L','a')
 # Pair N vs J, G vs E vs Q, L vs W, production adapter vs S; reverse whole sequence and per seed.
 for seed,rep in [(0,0),(0,1),(1,0),(1,1)]:
  for r in (list(groups)if (seed+rep)%2==0 else list(groups)[::-1]):
   group=groups[r]if (seed+rep)%2==0 else groups[r][::-1]
   for x in group:run('timed',seed,r,x,rep)
 (d/'completed').write_text('ordinary-frame diagnostic complete; not formal promotion\n')


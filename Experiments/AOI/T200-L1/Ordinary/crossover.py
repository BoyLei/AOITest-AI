"""Switch only the documented BodyDirty logging mode in 200ms windows ABBA (complementary replicate); analyze ordinary frames only, excluding first ordinary frame of each window as washout."""
import os,sys,csv,json,time,fcntl,subprocess,statistics as st,hashlib,shutil,math,zipfile
from pathlib import Path
import run
d=Path(__file__).resolve().parent;w=d/'crossover';w.mkdir();raw=w/'raw';raw.mkdir()
lock=open('/tmp/aoitest-l1-benchmark.lock','a');fcntl.flock(lock,fcntl.LOCK_EX);os.sched_setaffinity(0,{8})
src=d/'src-C';b=w/'src';b.mkdir();shutil.copytree(src/'Prediction',b/'Prediction')
for n in ('PerfMain.cs','Runner.csproj','NuGet.Config','GridStubs.cs'):shutil.copy(src/n,b/n)
f=b/'PerfMain.cs';s=f.read_text().replace('if(a.Length!=5)','if(a.Length!=6)').replace('g.BeginObserverFrame(true,true);','g.BeginObserverFrame(true,(((frame/12)%4 is 0 or 3)?1:0)==int.Parse(a[5]));');assert s!=f.read_text();f.write_text(s)
with (w/'build.log').open('w')as log:subprocess.run(['dotnet','build','Runner.csproj','-c','Release','--configfile','NuGet.Config','-p:Candidate=true','-p:UseSharedCompilation=false','--disable-build-servers'],cwd=b,env=run.env,stdout=log,stderr=subprocess.STDOUT,check=True)
def case(tag,s,r,v):
 o=raw/f'{tag}-{s}-{r}-{v}.csv'
 with o.with_suffix('.log').open('w') as log:subprocess.run(['dotnet',str(b/'bin/Release/net10.0/Runner.dll'),str(o),'N',str(s),str(r),tag,str(v)],env=run.env,check=True,stdout=log,stderr=subprocess.STDOUT)
 rr=run.get(o);gold=run.get(run.reference/f'audit-s{s}-{r}-N.csv');run.same(rr,gold,run.guards)
 enabled=lambda k:int((k//12)%4 in (0,3))==v
 assert all(int(x['body_dirty'])==(int(y['body_dirty']) if enabled(int(x['tick'])) else 0) for x,y in zip(rr,gold))
 if tag=='audit':run.same(rr,gold,run.hashes)
 else:assert all(rr[-1][k]==gold[-1][k] for k in run.hashes)
for tag in ('audit','timed'):
 for s in [0,1]:
  for r in [0,10,100]:
   for v in ([0,1]if s==0 else[1,0]):case(tag,s,r,v)
def stats(arr):return {'mean':st.mean(arr),'p95':sorted(arr)[math.ceil(.95*len(arr))-1]}
keys=['full_ms','samples_ms','flush_ms','query_ms','begin_ms','alloc_bytes','main_reads','remote_reads','body_dirty']
result={}
for r in (0,10,100):
 rows=[];group={}
 for seed in [0,1]:
  for v in [0,1]:
   rr=run.get(raw/f'timed-{seed}-{r}-{v}.csv')
   for pos in (False,True):
    subset=[x for x in rr if int(x['tick'])%12>=2 and (int((int(x['tick'])//12)%4 in (0,3))==v)==pos]; assert len(subset)==100
    group[seed,v,pos]={k:stats([float(x[k])for x in subset]) for k in keys}
  # complement has reversed state for every corresponding frame; differences also computed within each process to reduce slow host drift
  for v in [0,1]:rows.append({k:group[seed,v,False][k]['mean']-group[seed,v,True][k]['mean'] for k in keys})
 result[r]=dict(mean_off_minus_on_within_process=rows,on={k:st.mean(group[s,v,True][k]['mean']for s in (0,1) for v in (0,1))for k in keys},off={k:st.mean(group[s,v,False][k]['mean']for s in (0,1)for v in (0,1))for k in keys})
 print(r, 'full/flush/query', [[round(d[k],4)for d in rows]for k in ('full_ms','flush_ms','query_ms')])
(w/'crossover.json').write_text(json.dumps(result,indent=2));(w/'complete').write_text('independent crossover complete')

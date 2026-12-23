import os,sys,subprocess,json,time,fcntl,csv,hashlib,statistics as st,math
from pathlib import Path
w=Path(__file__).resolve().parent
env={k:v for k,v in os.environ.items()if not k.startswith(('DOTNET_','AOI_','COMPlus_','CORECLR_','COR_'))};env.update(DOTNET_CLI_TELEMETRY_OPTOUT='1',DOTNET_NOLOGO='1',DOTNET_TieredCompilation='0',DOTNET_EnableDiagnostics='0')
exe=w.parents[3]/'.r8-sdk/dotnet'
dll=w/'src/bin/Release/net10.0/Runner.dll'
lock=open('/tmp/aoitest-l1-benchmark.lock','a');fcntl.flock(lock,fcntl.LOCK_EX);os.sched_setaffinity(0,{8})
cases=[(2,0,0),(1,0,0),(4,0,0),(2,1,0),(2,0,1),(2,1,1)]
guard='tick movers samples commits input adds removes live death'.split();digest='body observer events'.split()
def equal(x,y,keys):
 for l,r in zip(x,y):
  assert all(l[k]==r[k]for k in keys),(l['tick'],[(k,l[k],r[k])for k in keys if l[k]!=r[k]])
def job(key,tag):
 r,o,wi,p,s,c,li=key
 fn=w/'raw'/('-'.join(map(str,[o,wi,p,r,s,c,li,tag]))+'.csv');t=time.monotonic()
 with fn.with_suffix('.log').open('w')as f:x=subprocess.run(list(map(str,[exe,dll,fn,r,o,wi,p,s,c,tag,li])),cwd=w,env=env,stdout=f,stderr=subprocess.STDOUT)
 if x.returncode:raise RuntimeError((key,tag,fn.with_suffix('.log').read_text()))
 rows=list(csv.DictReader(fn.open()));assert len(rows)==96 and list(map(lambda x:int(x['tick']),rows))==list(range(48,144))
 assert all(int(a['capture'])==(int((int(a['tick'])//12)%4 in (0,3))==c) and (int(a['dirty'])==0 or a['capture']=='1') for a in rows)
 with(w/'order.jsonl').open('a')as f:f.write(json.dumps(dict(file=fn.name,cpu=8,seconds=time.monotonic()-t,sha=hashlib.sha256(fn.read_bytes()).hexdigest()))+'\n')
 return rows
def core(r,o,wi,p,life):
 rs={}
 for tag in (['audit']if life else['audit','timed']):
  for s,c in [(0,0),(0,1),(1,1),(1,0)]:
   rr=job((r,o,wi,p,s,c,life),tag);rs[tag,s,c]=rr
   if tag=='timed':
    equal(rs['audit',s,c],rr,guard+['dirty','exact','visits'])
    equal(rs['audit',s,c][-1:],rr[-1:],digest)
  for s in (0,1):equal(rs[tag,s,0],rs[tag,s,1],guard+(digest if tag=='audit'else[]))
 if life:return
 keys=['full','sample','flush','query','exact','visits','dirty','alloc'];q=lambda y,p:sorted(y)[math.ceil(p*len(y))-1]
 ob={}
 for s in (0,1):
  for c in (0,1):
   for side in ('0','1'):
    sel=[i for i in rs['timed',s,c]if i['capture']==side and int(i['tick'])%12>=2];assert len(sel)==40
    ob[s,c,side]={k:st.mean(float(v[k])for v in sel) for k in keys};ob[s,c,side]['p95']=q([float(v['full'])for v in sel],.95)
 ag=lambda side:{k:st.mean(ob[s,c,side][k] for s in(0,1)for c in(0,1))for k in keys+['p95']}
 row=dict(observers=o,wide=wi,pan=p,ratio=r,on=ag('1'),off=ag('0'),differences=[ob[s,c,'0']['full']-ob[s,c,'1']['full']for s in(0,1)for c in(0,1)])
 with(w/'summaries.jsonl').open('a')as f:f.write(json.dumps(row)+'\n')
 print((o,wi,p,r),round(row['off']['full']-row['on']['full'],4),[round(x,3)for x in row['differences']],flush=True)
if __name__=='__main__':
 for cfg in [(2,0,0),(4,1,1)]:core(100,*cfg,1)
 for cfg in cases:
  for r in (0,5,10,20,30,50,75,100):core(r,*cfg,0)
 (w/'complete').write_text('all audit/timed comparison guards passed; no product changes')

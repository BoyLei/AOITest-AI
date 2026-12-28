"""Linux cloud performance runner; macOS only supplies functional receipts."""
import gate
import argparse,csv,datetime as dt,fcntl,hashlib,json,math,os,platform,re,shutil,statistics as st,subprocess,sys,tempfile,time
from pathlib import Path
SHA='04b941ebe5921cfe7fc8d089cbc9d8c497813f34a7c9ec91d31cabc73782ff78'
REF='7e3740d2e56877cfc5decddf0a4448e91de1dbe228f8d1a5b823c28765adf1fc'
STUB='054cb43448cc32f89eff4d2bf1a09cf2fd22e6035cad9ebfcf87a7f45758ab5c'
def ok(x,msg):
 if not x:raise ValueError(msg)
def sha(p):return hashlib.sha256(p.read_bytes()).hexdigest()
def safe(root,rel):
 ok(isinstance(rel,str) and bool(rel) and not Path(rel).is_absolute() and '..' not in Path(rel).parts,'unsafe receipt path')
 p=(root/rel).resolve();ok(p.is_relative_to(root.resolve()) and p.is_file() and p.stat().st_size>0,'missing/unsafe/empty '+str(rel));return p
def manifest(p,root,expected=None):
 ok(p.is_file() and (expected is None or sha(p)==expected),'manifest mismatch '+str(p))
 out={}
 for line in p.read_text().splitlines():
  if not line.strip():continue
  digits,rel=line.split(maxsplit=1);rel=rel.strip().lstrip('*');q=safe(root,rel);ok(re.fullmatch('[a-f0-9]{64}',digits) and rel not in out and sha(q)==digits,'bad manifest leaf '+rel);out[rel]=digits
 ok(out,'empty manifest');return out
def write(p,x):p.write_text(json.dumps(x,ensure_ascii=False,indent=2,allow_nan=False))
def percentile(xs,q):return sorted(xs)[math.ceil(q*len(xs))-1]
arms=['R2','N','L','G','GL']; ratios=[0,10,100];metrics=['begin_ms','samples_ms','flush_ms','command_ms','seal_ms','query_ms','full_ms']
counts='adds removes body_dirty main_calls remote_calls main_reads remote_reads main_class remote_class main_bucket_visits remote_bucket_visits TotalActualBodyWrites TotalSpatialReindexes TotalSpatialEnqueues TotalT200Skips TotalT200BodyQueues TotalT200Due TotalT200PlanBuilds TotalSampleBoxes TotalCenterWrites TotalRectCalls TotalKeys TotalObserverNominalCoveredMembers TotalObserverRectangleProofPasses TotalFull TotalOut TotalT200MemberChecks TotalT200NominalCoveredMembers TotalT200RectangleProofPasses'.split()
common='input samples commands adds removes body_dirty TotalActualBodyWrites TotalSpatialReindexes TotalSpatialEnqueues TotalT200Skips TotalT200BodyQueues TotalT200Due TotalT200PlanBuilds main_calls remote_calls main_bucket_visits remote_bucket_visits'.split()
def rows(path,arm,seed,ratio,kind):
 with path.open() as q:
  rd=csv.DictReader(q);ok(rd.fieldnames and len(rd.fieldnames)==len(set(rd.fieldnames)),'broken CSV header');r=list(rd)
 ok(len(r)==240,'not 240 frames: '+str(path));m=(17689*ratio+50)//100
 for i,v in enumerate(r,60):
  ok(v['arm']==arm and v['kind']==kind and [int(v[k])for k in ('n','seed','ratio','tick','movers','samples','commands')]==[17689,seed,ratio,i,m,m,m if i%12==0 else 0],'bad run identity or cadence '+str(path))
  checked=kind=='audit' or i==299
  ok(int(v['checked_entities'])==(17689 if checked else 0) and re.fullmatch('[A-F0-9]{16}',v['input']),'invalid oracle exposure')
  for k in ('body','observer','events'):
   ok(bool(re.fullmatch('[A-F0-9]{16}',v[k])) if checked else v[k]=='NA','missing expected oracle hash '+k)
  for k in metrics:
   f=float(v[k]);ok(math.isfinite(f) and f>=0,'invalid '+k)
  ok(float(v['full_ms'])>0 and abs(sum(float(v[k]) for k in metrics[:-1])-float(v['full_ms']))<.00001,'stage/total timing mismatch')
  for k in counts+['alloc_bytes','gc0','gc1','gc2']:
   if v[k]=='NA':ok(arm=='R2' and k in counts[counts.index('TotalSampleBoxes'):],'unexpected missing counter '+k)
   else:ok(int(v[k])>=0,'negative counter '+k)
  for o in ['main','remote']:ok(int(v[o+'_class'])+int(v[o+'_reads'])==int(v[o+'_calls']),'exact or classified count')
  if arm!='R2':
   ok(int(v['TotalT200MemberChecks'])==0 and int(v['TotalT200NominalCoveredMembers'])>=int(v['TotalT200RectangleProofPasses']),'prediction enumeration/proof counters mixed up')
   ok(int(v['TotalRectCalls'])>=int(v['TotalObserverRectangleProofPasses'])>=int(v['TotalFull'])+int(v['TotalOut']),'classification counters')
   ok(int(v['main_class'])+int(v['remote_class'])==int(v['TotalFull'])+int(v['TotalOut']),'classified count not equal full/out')
  if arm in ('G','GL') and kind=='audit':
   for ob in ('main','remote'):
    full,ot,mixed,fallback,key,nom=[int(v[ob+'_'+k])for k in ['full','out','mixed','unproved','classifier_actual_keys','classifier_nominal']]
    ok(min(full,ot,mixed,fallback,key,nom)>=0 and full+ot==int(v[ob+'_class']) and mixed+fallback==int(v[ob+'_reads']),'per-observer branch accountability')
  if arm in ('R2','N','L'):ok(int(v['main_class'])+int(v['remote_class'])==0,'unexpected classifier')
  if arm in ('N','G'):ok(int(v['TotalCenterWrites'])==0,'unexpected narrow write')
  if i in (60,299):ok(int(v['rss'])>0 and int(v['heap_live'])>0,'missing heap/RSS')
 if ratio:
  ok(len({v['input']for v in r})>=20,'motion trace frozen')
  if arm=='R2':ok(sum(int(v['TotalT200MemberChecks'])for v in r)>0,'reference actual access not exercised')
  else:ok(sum(int(v['TotalT200RectangleProofPasses'])for v in r)>0,'candidate prediction proof not exercised')
  if arm in ('L','GL'):ok(sum(int(v['TotalCenterWrites'])for v in r)>0,'L did not exercise')
  if arm in ('G','GL'):ok(sum(int(v['TotalObserverRectangleProofPasses'])for v in r)>0,'G did not exercise')
 return r
def parity(ref,other,fields):
 ok(len(ref)==len(other) and len(ref)>0,'empty or unpaired traces')
 for x,y in zip(ref,other):
  for k in fields:ok(x[k]==y[k],f"frame {x['tick']}: {x['arm']}!={y['arm']} {k} {x[k]}!={y[k]}")
def summary(raw,out,meta):
 ok(len(list(raw.glob('timed-*.csv')))==60 and len(list(raw.glob('audit-*.csv')))==30,'unexpected/missing process CSV')
 evidence=[];paired={};n=0
 for s in [0,1]:
  for ratio in ratios:
   gold=rows(raw/f'audit-s{s}-{ratio}-R2.csv','R2',s,ratio,'audit')
   for arm in arms:
    audit=rows(raw/f'audit-s{s}-{ratio}-{arm}.csv',arm,s,ratio,'audit');parity(gold,audit,common+['body','observer','events'])
    for rep in [0,1]:
     p=raw/f'timed-s{s}-{ratio}-r{rep}-{arm}.csv';r=rows(p,arm,s,ratio,'timed')
     parity(audit,r,['input','samples','commands']+counts);parity(audit[-1:],r[-1:],['body','observer','events'])
     d=dict(arm=arm,seed=s,ratio=ratio,repeat=rep,process_rows=len(r),file_sha=sha(p),frames_verified=240,oracle_rows_executed_in_separate_audit=240)
     for metric in metrics+['alloc_bytes']:
      arr=[float(v[metric])for v in r];d[metric]={'mean':st.mean(arr),'p50':st.median(arr),'p95':percentile(arr,.95),'p99':percentile(arr,.99),'max':max(arr)}
     if arm in ('G','GL'):
      for ob in ['main','remote']:
       for k in ['full','out','mixed','unproved','classifier_actual_keys','classifier_nominal']:
        d['audit_'+ob+'_'+k]=sum(int(v[ob+'_'+k])for v in audit)
     for k in counts:d[k]=None if r[0][k]=='NA' else sum(int(v[k]) for v in r)
     for k in ['gc0','gc1','gc2']:d[k]=sum(int(v[k])for v in r)
     d['heap_live_first_last'],d['rss_first_last']=[[int(r[j][k]) for j in [0,-1]] for k in ['heap_live','rss']]
     for k,t in [('renewal',0),('nonrenewal',1)]:
      arr=[float(v['full_ms']) for v in r if (int(v['tick'])%12!=0)==bool(t)];d[k+'_full_ms']={'mean':st.mean(arr),'p95':percentile(arr,.95),'p99':percentile(arr,.99)}
     paired[s,ratio,rep,arm]=d;evidence.append(d);n+=len(r)
 checks=[]
 for ratio in ratios:
  for x,y in [('R2','N'),('N','L'),('N','G'),('N','GL'),('L','GL'),('G','GL')]:
   diffs={q:[]for q in ['mean','p95','p99']};noise=[]
   for s in [0,1]:
    for rep in [0,1]:
     a=paired[s,ratio,rep,x]['full_ms'];b=paired[s,ratio,rep,y]['full_ms']
     for q in diffs:diffs[q].append(100*(b[q]/a[q]-1))
    for arm in [x,y]:
     a,b=[paired[s,ratio,rp,arm]['full_ms']['mean'] for rp in (0,1)]
     noise.append(100*abs(a-b)/min(a,b))
   stable=all(z<0 for q in ('mean','p95') for z in diffs[q]);med=st.median(diffs['mean']);noise_med=st.median(noise)
   checks.append({'ratio':ratio,'baseline':x,'candidate':y,'paired_full_delta_pct':diffs,'repeat_noise_median_pct':noise_med,'label':'consistent direction (not promotion)' if stable and -med>noise_med else 'mixed, slower or within observed noise; no stable gain'})
 write(out/'per_run.json',evidence);write(out/'comparisons.json',checks);return n
def main():
 ap=argparse.ArgumentParser()
 for name in ('bundle','source-zip','evidence-zip','release-json','output'):ap.add_argument('--'+name,type=lambda x:Path(x).resolve(),required=True)
 for name in ('function-sha','perf-sha','evidence-sha','release-sha','campaign'):ap.add_argument('--'+name,required=True)
 ap.add_argument('--cpu',type=int,required=True);ap.add_argument('--verify-only',action='store_true');a=ap.parse_args()
 ok(platform.system()=='Linux' and hasattr(os,'sched_getaffinity'),'cloud Linux only; do not run on local Mac')
 available=sorted(os.sched_getaffinity(0));ok(a.cpu in available,'selected CPU unavailable')
 temp=tempfile.TemporaryDirectory(prefix='l1-cloud-evidence-')
 product,evidence,rp,cp,offline=gate.check_all(a,Path(temp.name))
 ok(len(cp)==11 and len(rp)==10,'exact source lists');sig=a.perf_sha;a.source=product
 if a.verify_only:print('verified offline cloud gate, no product launched: '+a.campaign);return
 os.sched_setaffinity(0,{a.cpu});ok(os.sched_getaffinity(0)=={a.cpu},'cannot bind selected core')
 with (Path(tempfile.gettempdir())/'aoitest-l1-benchmark.lock').open('a') as lock:
  fcntl.flock(lock,fcntl.LOCK_EX|fcntl.LOCK_NB)
  a.output.mkdir(parents=True,exist_ok=False);raw=a.output/'raw';raw.mkdir();state=a.output/'status.json';write(state,{'status':'RUNNING','suite_sha':sig})
  try:
   dot=shutil.which('dotnet');ok(bool(dot),'dotnet SDK missing');env=os.environ.copy()
   # Isolate CLI home/config and ignore inherited driver feature switches.
   for k in list(env):
    if k.startswith(('AOI_','COMPlus_','DOTNET_','CORECLR_','COR_')):env.pop(k)
   env.update(DOTNET_CLI_HOME=str(a.output/'dotnet-home'),DOTNET_CLI_TELEMETRY_OPTOUT='1',DOTNET_NOLOGO='1',DOTNET_TieredCompilation='0',DOTNET_EnableDiagnostics='0')
   sdk=subprocess.check_output([dot,'--version'],env=env,text=True).strip();ok(sdk.startswith('10.'),'requires .NET 10 SDK; do not silently retarget')
   meta={'suite_sha':sig,'product_manifest_sha':SHA,'r2_manifest_sha':REF,'platform':platform.platform(),'arch':platform.machine(),'cpu':a.cpu,'allowed_affinity':available,'bound_affinity':sorted(os.sched_getaffinity(0)),'cpu_model':next((x.split(':',1)[1].strip() for x in Path('/proc/cpuinfo').read_text().splitlines() if x.startswith('model name')),'unknown'),'function_sha':a.function_sha,'perf_sha':sig,'func_campaign':a.campaign,'release_sha':a.release_sha,'product_zip':gate.P_ZIP,'evidence_zip_sha':a.evidence_sha,'mac_offline_verify':offline.strip(),'sdk':sdk,'dirty':True,'prediction_ms':200,'nominal_hz':60,'warm':60,'measured':240,'scope':'cloud Linux .NET managed simulation; not Unity; input generation and oracle excluded','start_utc':dt.datetime.now(dt.timezone.utc).isoformat()}
   write(a.output/'machine.json',meta);bins={}
   for variant,paths,stub in [('r2',rp,a.bundle/'reference/GridStubs.cs'),('candidate',cp,a.source/'work/GridStubs.cs')]:
    root=a.output/('build-'+variant);root.mkdir();(root/'Prediction').mkdir()
    for f in paths:shutil.copyfile(f,root/'Prediction'/f.name)
    shutil.copyfile(stub,root/'GridStubs.cs')
    for fn in ['PerfMain.cs','Runner.csproj']:shutil.copyfile(Path(__file__).resolve().parent/fn,root/fn)
    (root/'NuGet.Config').write_text('<configuration><packageSources><clear/></packageSources></configuration>')
    with (root/'build.log').open('w') as log:subprocess.run([dot,'build','Runner.csproj','-c','Release','--configfile','NuGet.Config','-p:Candidate='+('true' if variant=='candidate' else 'false'),'-p:UseSharedCompilation=false','--disable-build-servers'],cwd=root,env=env,stdout=log,stderr=subprocess.STDOUT,check=True)
    bins[variant]=root/'bin/Release/net10.0/Runner.dll'
   def proc(kind,s,r,arm,rep=None):
    tag=f"{kind}-s{s}-{r}-"+('' if rep is None else f"r{rep}-")+arm;dest=raw/(tag+'.csv');start=time.monotonic();l0=os.getloadavg()[0]
    with (raw/(tag+'.log')).open('w') as log:subprocess.run([dot,str(bins['r2' if arm=='R2' else 'candidate']),str(dest),arm,str(s),str(r),kind],env=env,stdout=log,stderr=subprocess.STDOUT,check=True)
    rr=rows(dest,arm,s,r,kind)
    with (a.output/'order.jsonl').open('a')as out:out.write(json.dumps(dict(tag=tag,elapsed=time.monotonic()-start,load_before=l0,load_after=os.getloadavg()[0],rows=len(rr),sha=sha(dest)))+'\n')
    return rr
   # All separately executed truth oracles must pass BEFORE collecting timed runs.
   for s in [0,1]:
    for r in ratios:
     base=proc('audit',s,r,'R2')
     for arm in arms[1:]:parity(base,proc('audit',s,r,arm),common+['body','observer','events'])
   for s in [0,1]:
    for rep in [0,1]:
     for r in (ratios if (s+rep)%2==0 else ratios[::-1]):
      for arm in (arms if (s+rep)%2==0 else arms[::-1]):proc('timed',s,r,arm,rep)
   n=summary(raw,a.output,meta);ok(n==14400,'wrong sample count')
   write(state,{'status':'MEASURED','suite_sha':sig,'timed_frames':n,'audit_frames':7200,'product_manifest_sha':SHA,'promotion':False,'utc':dt.datetime.now(dt.timezone.utc).isoformat()})
  except BaseException as e:
   write(state,{'status':'FAIL','suite_sha':sig,'error':repr(e)});raise
if __name__=='__main__':main()

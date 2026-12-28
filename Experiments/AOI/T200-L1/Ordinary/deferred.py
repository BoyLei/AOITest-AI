"""Standalone fused-loop diagnostic only. All normal public APIs/transactions outside this fixture are unchanged. 
Ordinary frame has exactly one live sample per moved entity, no external writers/reentry before Flush, observers strictly post-Seal.
Never use in production; source lifetime/effects are changed within this protected interval. V removes only renewed validation in this synthetic interval to bound cost, not a safe generic optimization."""
from pathlib import Path
import os,shutil,subprocess,csv,json,time,hashlib,difflib,fcntl,statistics as st,math
import run
d=Path(__file__).resolve().parent;src=d/'src-S';work=d/'deferred';work.mkdir();raw=work/'raw';raw.mkdir()
orig=run.reference
lock=open('/tmp/aoitest-l1-benchmark.lock','a');fcntl.flock(lock,fcntl.LOCK_EX);os.sched_setaffinity(0,{8})
for v in ('F','V'):
 b=work/('src-'+v);b.mkdir();shutil.copytree(src/'Prediction',b/'Prediction')
 for fn in ('GridStubs.cs','Runner.csproj','PerfMain.cs','NuGet.Config'):shutil.copyfile(src/fn,b/fn)
 pp=b/'Prediction/IncrementalLooseGridCandidate.Presentation.cs';s=pp.read_text();old=s
 a=s.index('            foreach(var e in presentationDirty)');st0=s.index('                var p=e.Pres;',a);end=s.index('            presentationDirty.Clear();',st0)
 body=s[st0:end].rstrip();assert body.endswith('}');body=body[:-1].replace('continue;','return;')
 s=s[:a]+'''            foreach(var e in presentationDirty) FlushPresentationEntry(e);
            presentationDirty.Clear();
        }
        public bool DiagnosticExclusiveOrdinaryBatch; // isolated timing, no other input/writer/query before seal
        private void FlushPresentationEntry(Entry e)
        {
'''+body+'\n'+s[end:].replace('            presentationDirty.Clear();','',1)
 st0='presentationPending++;presentationDirty.Add(e);TotalT200BodyQueues++;return true;';assert s.count(st0)==1
 s=s.replace(st0,'presentationPending++;TotalT200BodyQueues++;if(DiagnosticExclusiveOrdinaryBatch)FlushPresentationEntry(e);else presentationDirty.Add(e);return true;')
 if v=='V':
  st0='bool same=p.Active && p.Gate';assert s.count(st0)==1;s=s.replace(st0,'bool same=DiagnosticExclusiveOrdinaryBatch || p.Active && p.Gate')
 st='        public bool DiagnosticExclusiveOrdinaryBatch;'
 guard='''private PresentationSourceHandle[] sdH; private int[] sdIds; private long sdTime; public int LastStagedRecords;
 public void StageExclusiveSamples(PresentationSourceHandle[] h,int[] ids,long frame) {
  if(!observerFrameOpen||sdIds!=null||frame<0||presentationPending!=0||dirty.Count!=0)throw new System.InvalidOperationException("nonexclusive batch");
  sdH=h; sdIds=ids;sdTime=frame;LastStagedRecords=0;
 }
 private void DrainExclusiveSamples() { var ids=sdIds;if(ids==null)return; var h=sdH;sdIds=null;sdH=null;
  DiagnosticExclusiveOrdinaryBatch=true;try{foreach(int id in ids){if(!QueuePresentationSample(in h[id],sdTime))throw new System.InvalidOperationException("invalid staged input");LastStagedRecords++;}}finally{DiagnosticExclusiveOrdinaryBatch=false;}
 }
 '''
 s=s.replace(st,guard+st)
 pp.write_text(s)
 grid=b/'Prediction/IncrementalLooseGridCandidate.cs';gs=grid.read_text();assert gs.count('            FlushBodyPending();')==1;grid.write_text(gs.replace('            FlushBodyPending();','            FlushBodyPending();DrainExclusiveSamples();'))
 pf=b/'PerfMain.cs';s=pf.read_text();old='else foreach(var i in ids){Must(g.QueuePresentationSample(in handles[i],frame),"sample");samples++;}';assert s.count(old)==1
 s=s.replace(old,'else if(frame%12!=0){g.StageExclusiveSamples(handles,ids,frame);}'+old)
 old='g.FlushDirty();long t3=Stopwatch.GetTimestamp();';assert s.count(old)==1;s=s.replace(old,'g.FlushDirty();if(frame%12!=0)samples=g.LastStagedRecords;long t3=Stopwatch.GetTimestamp();');pf.write_text(s)
 with (work/(v+'.diff')).open('w')as f:
  for file in [pp,pf,grid]:
   path=file.relative_to(b);f.writelines(difflib.unified_diff((src/path).read_text().splitlines(True),file.read_text().splitlines(True),fromfile='C/'+path.as_posix(),tofile=v+'/'+path.as_posix()))
 with (work/(v+'.build.log')).open('w')as log:subprocess.run(['dotnet','build','Runner.csproj','-c','Release','--configfile','NuGet.Config','-p:Candidate=true','-p:UseSharedCompilation=false','--disable-build-servers'],cwd=b,env=run.env,stdout=log,stderr=subprocess.STDOUT,check=True)
def do(kind,s,r,v,rep):
 a='N';b=src if v=='C' else work/('src-'+v);t=f'{kind}-{s}-{r}-{v}-{rep}';o=raw/(t+'.csv')
 with (raw/(t+'.log')).open('w')as log:rc=subprocess.run(['dotnet',str(b/'bin/Release/net10.0/Runner.dll'),str(o),'N',str(s),str(r),kind],env=run.env,stdout=log,stderr=subprocess.STDOUT)
 if rc.returncode:raise RuntimeError(t)
 rr=run.get(o);gold=run.get(orig/f'audit-s{s}-{r}-N.csv')
 fields=run.guards+('TotalT200Due','TotalT200Skips','TotalT200BodyQueues','body_dirty','main_reads','remote_reads','main_bucket_visits','remote_bucket_visits')
 run.same(rr,gold,fields)
 if kind=='audit':run.same(rr,gold,run.hashes)
 else:assert all(rr[-1][k]==gold[-1][k] for k in run.hashes)
 with (work/'order.jsonl').open('a')as f:f.write(json.dumps(dict(run=t,sha256=run.sha(o),load=os.getloadavg()[0]))+'\n')
for s in (0,1):
 for r in (10,100):
  for v in ('C','F','V'):do('audit',s,r,v,'a')
for s,i in ((0,0),(0,1),(1,0),(1,1)):
 for r in (10,100):
  for v in (('C','F','V')if (s+i)%2==0 else('V','F','C')):do('timed',s,r,v,i)
(work/'complete').write_text('complete\n')

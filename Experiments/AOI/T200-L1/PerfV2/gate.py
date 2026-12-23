"""Fail closed: vetted Mac functional evidence in one immutable campaign, before cloud perf."""
import hashlib,json,os,stat,zipfile,re,subprocess,sys,uuid
from pathlib import Path,PurePosixPath
FUNCTION_SHA='152abfb7c1f8a7bda19fa922b11453a1a5d7e2802c63b2d73b174f2971ac71b2'
P_SHA='04b941ebe5921cfe7fc8d089cbc9d8c497813f34a7c9ec91d31cabc73782ff78'
P_ZIP='53caefd07b3baec899e9c19b7babfb166318c7ddc8d697eae268b4b846c78000'
R_SHA='7e3740d2e56877cfc5decddf0a4448e91de1dbe228f8d1a5b823c28765adf1fc'
STUB='054cb43448cc32f89eff4d2bf1a09cf2fd22e6035cad9ebfcf87a7f45758ab5c'
def check(ok,s):
 if not ok:raise ValueError(str(s))
def hx(p):
 h=hashlib.sha256()
 with p.open('rb') as f:
  for b in iter(lambda:f.read(1048576),b''):h.update(b)
 return h.hexdigest()
def issha(v):return isinstance(v,str) and bool(re.fullmatch('[a-f0-9]{64}',v))
def js(p):
 def unique(kv):
  r={}
  for k,v in kv:check(k not in r,'duplicate JSON key');r[k]=v
  return r
 return json.loads(p.read_text(),object_pairs_hook=unique,parse_constant=lambda s:check(False,'nonfinite JSON'))
def exactpath(root,rel):
 check(isinstance(rel,str) and rel!='' and not PurePosixPath(rel).is_absolute() and '\\' not in rel and all(x not in ('','.','..') for x in rel.split('/')),'invalid relative evidence path');p=root/rel
 for parent in [p,*p.parents]:
  if parent==root:break
  check(not parent.is_symlink(),'symlink not evidence '+str(parent))
 check(p.is_file() and p.resolve().is_relative_to(root.resolve()),'missing/outside '+rel);return p
def manifest(root,path,exp):
 check(issha(exp) and hx(path)==exp,'unapproved manifest: '+str(path)); out={}
 for line in path.read_text().splitlines():
  dig,name=line.split(maxsplit=1);name=name.lstrip('*')
  while name.startswith('./'):name=name[2:]
  p=exactpath(root,name);check(issha(dig) and hx(p)==dig and name not in out,'bad frozen input '+name);out[name]=p
 check(out,'empty manifest');return out
def inflate(src,expect,dest):
 check(issha(expect) and hx(src)==expect,'transport/archive SHA mismatch '+str(src))
 dest.mkdir(parents=True,exist_ok=False)
 with zipfile.ZipFile(src) as z:
  total=0;seen=set()
  for f in z.infolist():
   s=f.filename.rstrip('/');pp=PurePosixPath(s);mt=(f.external_attr>>16)&0o170000
   check(s and not pp.is_absolute() and all(x not in ('','.','..') for x in s.split('/')) and '\\' not in s and s not in seen and mt in (0,stat.S_IFREG,stat.S_IFDIR),'noncanonical archive entry '+s)
   seen.add(s);total+=f.file_size;check(len(seen)<=12000 and total<=1_200_000_000 and f.file_size<=300_000_000,'archive transfer budget exceeded')
   p=dest/pp
   if f.is_dir():p.mkdir(exist_ok=True,parents=True);continue
   p.parent.mkdir(exist_ok=True,parents=True)
   with z.open(f)as a,p.open('xb')as b:
    import shutil;shutil.copyfileobj(a,b,1024*1024)
 return dest
PACKS=['geometry','lifecycle','fulltrack']; ARMS=['R','N','G','L','GL']; RED=['old sample accepted','old cancel killed','stale cancel dropped']
def gate_evidence(results,campaign,fsha):
 check(str(uuid.UUID(campaign))==campaign,'bad external campaign ID');cam=js(exactpath(results,'campaign.json'))
 check(cam.get('id')==campaign and cam.get('suite_sha')==fsha,'wrong function campaign or suite')
 seen_runs=set()
 for pack in PACKS:
  receipt=js(exactpath(results,pack+'.pass.json'))
  check(receipt.get('status')=='PASS' and receipt.get('pack')==pack and receipt.get('campaign')==campaign and receipt.get('suite_sha')==fsha and receipt.get('product_manifest_sha')==P_SHA,'receipt pack/suite/campaign/source mismatch '+pack)
  check(receipt.get('test_output_path')==pack+'/R.tsv' and receipt.get('results_path')==pack+'/artifact.json','noncanonical output paths '+pack)
  rfile=exactpath(results,pack+'/R.tsv'); rp=exactpath(results,pack+'/artifact.json')
  check(hx(rfile)==receipt.get('test_output_sha') and hx(rp)==receipt.get('results_sha256'),'stale receipt')
  rr=js(rp);check(rr.get('campaign')==campaign and rr.get('pack')==pack and rr.get('suite_sha')==fsha and rr.get('product_manifest_sha')==P_SHA,'cross-campaign/pack artifact')
  runid=rr.get('run_id','');check(rr.get('executor')=='Darwin' and bool(rr.get('machine')) and rr.get('sdk','').startswith('10.') and str(uuid.UUID(runid))==runid and runid not in seen_runs,'bad or reused Mac function run');seen_runs.add(runid)
  check(set(rr.get('runs',{}))==set(ARMS),'five real arms missing '+pack);base=None;uids=set()
  for arm in ARMS:
   rec=rr['runs'][arm];check(type(rec.get('exit_code')) is int and rec['exit_code']==0,'arm did not complete '+arm)
   files={k:exactpath(results,pack+'/'+arm+v)for k,v in [('semantic_sha','.tsv'),('observations_sha','.jsonl'),('stderr_sha','.err')]}
   for k,p in files.items():
    st=p.stat();ident=(st.st_dev,st.st_ino);check(ident not in uids and hx(p)==rec.get(k),'reused/absent/skewed arm file '+arm+'/'+k);uids.add(ident)
   lines=files['semantic_sha'].read_text().splitlines();check(lines and type(rec.get('rows')) is int and rec['rows']==len(lines),'empty/wrong semantic row count')
   if arm=='R':base=lines
   else:check(lines==base,'mismatching reference semantics '+arm)
   if pack=='geometry':check(len(lines)>=38 and lines[0].startswith('geo\t0\t') and len(set(lines))==len(lines),'geometry sentinel')
   if pack=='lifecycle':check(len(lines)>=333 and lines[0].startswith('history\t0\t') and any(x.startswith('phase\t')for x in lines) and any(x.startswith('lease\t')for x in lines) and any(x.startswith('session\t')for x in lines),'history/phase/lease/session missing')
   if pack=='fulltrack':check(len(lines)==312 and lines[0].startswith('full\t0\t') and len(set(lines))==312,'fulltrack matrix absent')
   side=files['observations_sha'].read_text().splitlines()
   for line in side:check(isinstance(json.loads(line),dict),'bad observed JSONL')
   if arm!='R' and pack in ('geometry','fulltrack'):check(len(side)>= (38 if pack=='geometry' else 636),'missing branch/actor observations')
   if pack=='fulltrack':
    matrix=[(s,r,o,f) for s in (7193,104729) for r in (0,10,100) for o in (0,1) for f in range(26)]
    for j,(line,coord) in enumerate(zip(lines,matrix)):
     typ,num,payload=line.split('\t');vals=payload.split(':')
     check(typ=='full' and int(num)==j and len(vals)==19 and tuple(map(int,vals[:4]))==coord,'wrong fulltrack coordinate')
     s,r,o,f=coord; live=17671 if f in (10,11) else 17689
     check(int(vals[4])==live and int(vals[5])==(17689 if f==0 else 18 if f==12 else 0) and int(vals[6])==(18 if f==10 else 0) and 0<=int(vals[7])<=live,'wrong lifecycle population/operation')
     check(int(vals[16])>0 and int(vals[18])>0 and all(re.fullmatch('[a-fA-F0-9]{16}',vals[k])for k in [8,9,10,11,15,17]),'missing truth/observer output')
    if arm!='R':
     z=[json.loads(l) for l in side];obs=[v for v in z if v.get('kind')=='observer'];prod=[v for v in z if v.get('kind')=='production']
     check([(v['seed'],v['ratio'],v['order'],v['f'],v['observer'])for v in obs]==[(*x,k^x[2])for x in matrix for k in (0,1)],'observations do not cover actual two observers and every frame')
     check([(v['seed'],v['ratio'],v['order'])for v in prod]==[x[:3] for x in matrix if x[3]==0],'missing production scenario')
     for v in obs:
      for k in ('history','exact','quick','calls','full','outside','mixed','fallback','proofs','actualKeys','nominal'):
       check(type(v.get(k)) is int and v[k]>=0,'invalid real observed count')
      check(v['history']==v['exact']+v['quick'] and v['full']+v['outside']==v['quick'] and v['calls']==v['proofs']+v['fallback'] and v['proofs']==v['mixed']+v['quick'] and v['actualKeys']==0,'unbalanced observer work')
   if pack=='geometry':
    check(len(lines)==41 and [l.split('\t')[:2]for l in lines]==[['geo',str(i)]for i in range(38)]+[['t200',str(i)]for i in range(3)],'geometry+T200 schedule missing')
    if arm!='R':
     metrics=[json.loads(l)for l in side];check(len(metrics)==41 and [(v.get('kind'),v.get('j')) for v in metrics]==[('geometry',i)for i in range(38)]+[('t200',i)for i in range(3)],'geometry metric identity')
   if pack=='lifecycle':
    schedule=[('history',i)for i in range(324)]+[('phase',i)for i in range(3)]+[('lease',i)for i in range(5)]+[('session',0)]+[('generation',i)for i in range(3)]+[('share',0)]
    check([line.split('\t')[:2]for line in lines]==[[k,str(i)]for k,i in schedule],'wrong lifecycle sequence/coverage')
    check(len(side)==1,'missing shared-pose measurements');q=json.loads(side[0]);check(q.get('kind')=='share' and q.get('callbacks')==2 and q.get('queryHits')==1,'two real observer callbacks required')
    if arm!='R':check((q.get('sampleBoxes'),q.get('centerWrites'),q.get('writes'))==((0,1,1) if 'L' in arm else (1,0,1)),'bad shared-pose publication counters')
   
  # Functional verifier below checks a second time, including each actual semantic payload, observable branch & metric and its row key.
  builds=rr.get('builds',{});want={'R','candidate'}|({'RED'} if pack=='lifecycle' else set())
  check(set(builds)==want,'missing actual compilation evidence '+pack)
  for name in want:
   b=builds[name];check(b.get('exit_code')==0 and hx(exactpath(results,pack+'/'+name+'/build.log'))==b.get('stdout_sha') and hx(exactpath(results,pack+'/'+name+'/build.err'))==b.get('stderr_sha'),'compile receipt missing')
  if pack=='lifecycle':
   neg=rr.get('negative');check(isinstance(neg,list) and len(neg)==3,'original failure controls missing')
   for i in range(3):
    c=neg[i];check(c.get('mode')==i and type(c.get('exit_code'))is int and c['exit_code']==3,'old revision wrong result')
    for ext,k in [('.err','stderr_sha'),('.log','stdout_sha'),('.jsonl','observations_sha')]:
     p=exactpath(results,f'{pack}/red{i}{ext}');check(hx(p)==c.get(k),'missing old revision output')
     if ext=='.err':check(RED[i]in p.read_text(),'required old revision failure absent '+RED[i])
def release(a):
 check(a.function_sha==FUNCTION_SHA,'incorrect independent functional suite')
 check(issha(a.release_sha) and hx(a.release_json)==a.release_sha,'release envelope not the operator-approved digest')
 r=js(a.release_json);check((r.get('function_sha'),r.get('perf_sha'),r.get('product_sha'),r.get('campaign'),r.get('evidence_zip_sha'))==(a.function_sha,a.perf_sha,P_SHA,a.campaign,a.evidence_sha),'release bound to other datasets')
 for name,expected in [('functional',a.function_sha),('performance',a.perf_sha)]:
  reviews=r.get(name);check(isinstance(reviews,list) and len(reviews)>=2,'two independent reviews required')
  seats=set();links=set()
  for v in reviews:
   seat=v.get('seat');link=v.get('evidence_url');check(v.get('result')=='PASS' and v.get('manifest_sha')==expected and isinstance(seat,str) and seat.strip() and isinstance(link,str) and link.startswith('https://'),'missing pinned acceptance record')
   seats.add(seat.strip().casefold());links.add(link.strip())
  check(len(links)>=2,'two distinct acceptance records required');check(len(seats)>=2,'duplicate reviewer is not two approvals')
 check(r.get('execution_target')=='cloud-linux-serial','invalid release target')
def check_all(a,private):
 release(a)

 here=Path(__file__).resolve().parent
 perf=manifest(here,here/'PERF-MANIFEST.sha256',a.perf_sha)
 check({'gate.py','run.py','PerfMain.cs','Runner.csproj'}<=set(perf),'perf list incomplete')
 fs=manifest(a.bundle,a.bundle/'MANIFEST.sha256',a.function_sha)
 check('run.py' in fs,'missing reviewed functional verifier')
 for p in a.bundle.rglob('*'):
  if p.is_file():check(p.relative_to(a.bundle).as_posix() in fs or p==a.bundle/'MANIFEST.sha256','unfrozen functional source '+str(p))
 prod=inflate(a.source_zip,P_ZIP,private/'product');sp=manifest(prod,prod/'SHA256SUMS',P_SHA)
 check(len(sp)==22 and len(list(prod.rglob('*.cs')))==len([k for k in sp if k.endswith('.cs')]),'unexpected product source count')
 rp=manifest(a.bundle/'reference/Prediction',a.bundle/'reference/product.sha256',R_SHA)
 check(len(rp)==10 and hx(a.bundle/'reference/GridStubs.cs')==STUB,'reference freeze')
 results=inflate(a.evidence_zip,a.evidence_sha,private/'evidence');gate_evidence(results,a.campaign,a.function_sha)
 # Execute only the independent, double-reviewed functional suite's OFFLINE verifier; zero product process in this step.
 proc=subprocess.run([sys.executable,'-I','-B',str(fs['run.py']),'verify','--results',str(results),'--suite-sha',a.function_sha],capture_output=True,text=True,timeout=240)
 check(proc.returncode==0 and proc.stdout.strip().splitlines()[-1:]==['verified functional campaign '+a.campaign],'reviewed verifier rejected supplied evidence: '+proc.stderr[-2500:])
 return prod,results,list(rp.values()),[v for k,v in sp.items() if k.startswith('work/Prediction/') and k.endswith('.cs')],proc.stdout

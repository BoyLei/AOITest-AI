#!/usr/bin/env python3
"""Local HYF only. Builds own drivers, executes products, checks them, writes receipts atomically. Never accepts a user-supplied trace."""
import platform
import sys,json,hashlib,tempfile,os,pathlib,subprocess,shutil,argparse,datetime,uuid,zipfile
from pathlib import Path
ROOT=Path(__file__).resolve().parent
HREF='7e3740d2e56877cfc5decddf0a4448e91de1dbe228f8d1a5b823c28765adf1fc'
HNEW='04b941ebe5921cfe7fc8d089cbc9d8c497813f34a7c9ec91d31cabc73782ff78'
OLD={'AoiGridObserver.cs':'d5c01bf1097580f1d4322821d0612dd8bbd6c6ac03f89489e7ed502efaa4eaaf','IncrementalLooseGridCandidate.Presentation.cs':'62548a8f0d3d6ac6b58f20ee3d311ae5fc51d16ef4494e5825200e69241d5d90','IncrementalLooseGridCandidate.PresentationGeometry.cs':'543944c94c9e2bda4c7aa8a270baba8959f2581978cd18191b3e70c77178abb7','Research.cs':'c82f40ee18154aeed9b6645287b144e65fe0a50a1e994b073249b20f752a970d','Long.cs':'44dfe56ade045b5f934de75f973d2b523043b1cf05257d171b7d44f4beaa9b57'}
def check(v,n):
 if not v:raise ValueError(n)
def sha(p):return hashlib.sha256(p.read_bytes()).hexdigest()
def guard(root,path,expect=None):
 anchor=sha(path)
 if expect is not None:check(anchor==expect,'manifest SHA mismatch '+str(path))
 pairs=[]
 for l in path.read_text().splitlines():
  digest,name=l.split(None,1);name=name.strip().lstrip('*');p=(root/name).resolve()
  check(p.is_relative_to(root.resolve()) and p.is_file() and sha(p)==digest,'source mismatch: '+name);pairs.append(name)
 check(len(set(pairs))==len(pairs) and pairs,'duplicate or empty manifest');return anchor,pairs
def run(args,stdout,stderr):
 with open(stdout,'w') as o,open(stderr,'w') as e:return subprocess.run(args,stdout=o,stderr=e,env={**os.environ,'DOTNET_CLI_TELEMETRY_OPTOUT':'1','DOTNET_NOLOGO':'1'}).returncode
def callbuild(folder,src,variant):
 stage=folder/'src';stage.mkdir(parents=True);shutil.copytree(ROOT/'code',stage/'tests');shutil.copytree(src/'Prediction',stage/'Prediction');shutil.copy(src/'GridStubs.cs',stage/'GridStubs.cs')
 project=('<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><OutputType>Exe</OutputType><TargetFramework>net10.0</TargetFramework><EnableDefaultCompileItems>false</EnableDefaultCompileItems><UseSharedCompilation>false</UseSharedCompilation><Optimize>true</Optimize><DefineConstants>'+('VARIANT' if variant else '')+'</DefineConstants></PropertyGroup><ItemGroup><Compile Include="tests/*.cs;GridStubs.cs;Prediction/*.cs"/></ItemGroup></Project>')
 (stage/'Runner.csproj').write_text(project);(stage/'NuGet.Config').write_text('<configuration><packageSources><clear/></packageSources></configuration>')
 rc=run(['dotnet','build',str(stage/'Runner.csproj'),'-c','Release','--nologo','--configfile',str(stage/'NuGet.Config')],folder/'build.log',folder/'build.err');check(rc==0,'build failed '+str(folder))
 return stage/'bin'/'Release'/'net10.0'/'Runner.dll'
def prep_old(folder,source,old):
 check(old,'lifecycle requires --negative-source pointing to original 5 hash-pinned files');old=Path(old).resolve()
 target=folder/'oldsrc';shutil.copytree(source,target)
 for name,digest in OLD.items():
  files=[p for p in old.rglob(name) if p.is_file() and sha(p)==digest];check(files,'missing known old '+name)
  sub='Verification/performance' if name=='Long.cs' else 'Prediction';(target/sub).mkdir(parents=True,exist_ok=True);shutil.copy(files[0],target/sub/name)
 return target
def geometry_metrics(q,arm):
 check(len(q)==38 and [r['j'] for r in q]==list(range(38)),'missing actual geometry rows')
 if 'G' in arm:
  check(q[0]['full']==1 and q[1]['outside']==1 and q[2]['route']=='exact' and q[15]['fallback']==1,'classification paths not exercised')
  check(q[17]['UsedFallback']==True,'virtual coarse fallback not exercised')
  for r in q:
   check(r['actualKeyReads']==0 and r['observedActualMembers']>=0,'O(1) actual key denominator')
   if r['proofSuccess']:check(r['nominal']==r['observedActualMembers'],'nominal members mismatch')
def evidence(arm,pack,raw,aux):
 data=raw.read_text().splitlines();parts=[l.split('\t',2) for l in data];check(all(len(p)==3 and p[2] for p in parts),'missing semantic payload')
 if pack=='geometry':
  check([(k,int(i)) for k,i,_ in parts]==[('geo',i) for i in range(38)]+[('t200',i) for i in range(3)],'wrong geometry schedule')
 elif pack=='lifecycle':
  check([(k,int(i)) for k,i,_ in parts]==[('history',i) for i in range(324)]+[('phase',i) for i in range(3)]+[('lease',i) for i in range(5)]+[('session',0)]+[('generation',i) for i in range(3)]+[('share',0)],'wrong lifecycle sequence')
  want=[(s,m,rev,f) for s in (7193,104729) for m in (0,10,100) for rev in ('False','True') for f in range(27)]
  actual=[]
  for _,_,l in parts[:324]:
   z=l.split(',',9);check(len(z)==10 and int(z[4]) in (36,37) and int(z[8])>0,'missing public history')
   actual.append((int(z[0]),int(z[1]),z[2],int(z[3])))
  check(actual==want,'wrong replay order')
 else:
  want=[(s,m,o,f) for s in (7193,104729) for m in (0,10,100) for o in (0,1) for f in range(26)]
  check([(k,int(i)) for k,i,_ in parts]==[('full',i) for i in range(len(want))],'wrong fulltrack count')
  for (_,_,line),key in zip(parts,want):
   r=line.split(':');check(len(r)==19 and tuple(map(int,r[:4]))==key and int(r[4]) in (17689,17671) and int(r[16])>0 and int(r[18])>0,'missing actor/observer/order')
 q=[json.loads(l) for l in aux.read_text().splitlines()]
 if pack=='geometry':
  check(len(q)==(3 if arm=='R' else 41),'missing real geometry observations')
  t=q[-3:]
  for j,r in enumerate(t):
   check(r['kind']=='t200' and r['j']==r['layer']==j and r['duplicate']=='rejected:no work' and (r['real']==1 if j==0 else r['real']>1 if j==1 else r['real']==0),'invalid independent T200 fixture')
   check((r['nominal'],r['visits'],r['proof'])==((-1,r['real'],-1) if arm=='R' else (r['real'],0,int(j<2))),'misreported actual vs nominal vs proof')
  if arm!='R':check(all(r['kind']=='geometry' for r in q[:38]),'not real classifier observations')
 elif pack=='lifecycle':
  check(len(q)==1 and q[0]['kind']=='share' and q[0]['callbacks']==2 and q[0]['queryHits']==1,'missing shared-pose exact read proof')
  if arm!='R':
   check(q[0]['sampleBoxes']==(0 if 'L' in arm else 1) and q[0]['centerWrites']==int('L' in arm) and q[0]['writes']==1,'wrong narrow/publication effects')

 elif arm=='R':check(q==[],'unexpected reference fulltrack sidecar')
 if arm!='R':
  if pack=='geometry':geometry_metrics(q[:38],arm)
  if pack=='fulltrack':
   obs=[r for r in q if r['kind']=='observer'];prod=[r for r in q if r['kind']=='production'];check(len(prod)==12 and len(obs)==624,'missing observed effects')
   wants=[(s,m,o,t,oi^o) for s in (7193,104729) for m in (0,10,100) for o in (0,1) for t in range(26) for oi in (0,1)]
   check([(r['seed'],r['ratio'],r['order'],r['f'],r['observer']) for r in obs]==wants,'observer evidence order or missing rows')
   check([(r['seed'],r['ratio'],r['order']) for r in prod]==[(s,m,o) for s in (7193,104729) for m in (0,10,100) for o in (0,1)],'prod evidence missing or unordered')
   for r in obs:
    check(r['history']==r['exact']+r['quick'] and 0<=r['full']+r['outside']==r['quick'] and r['actualKeys']==0,'observer counter error')
   if 'G' in arm:check(sum(r['quick'] for r in obs)>0 and sum(r['exact'] for r in obs)>0,'no measured class/exact decisions')
   else:check(sum(r['calls'] for r in obs)==0,'G active on off arm')
   if 'L' in arm:check(sum(r['centers'] for r in prod)>0,'no true center writes')
   else:check(sum(r['centers'] for r in prod)==0,'L active on off arm')
 return len(parts),q
ARMS=('R','N','G','L','GL')
PACKS=('geometry','lifecycle','fulltrack')
RED=('old sample accepted','old cancel killed','stale cancel dropped')
def tables(pack,allq):
 if pack=='fulltrack':
  for off,on in [('N','L'),('G','GL')]:
   a0=[x for x in allq[off] if x['kind']=='production'];b0=[x for x in allq[on] if x['kind']=='production'];check(sum(v['actualFullSamples'] for v in b0)<sum(v['actualFullSamples'] for v in a0),'no observed L reduction')
   for aa,bb in zip(a0,b0):check((aa['totalSamples'],aa['pubs'])==(bb['totalSamples'],bb['pubs']),'L changes actual publication')
  for off,on in [('N','G'),('L','GL')]:
   obs=lambda a:sum(x['exact'] for x in allq[a] if x['kind']=='observer')
   check(obs(on)<obs(off),'no G reduction')
def readj(p):return json.loads(p.read_text())
def fixed(out,name):
 p=out/name;check(not p.is_symlink() and p.resolve().is_relative_to(out.resolve()) and p.is_file(),'missing or escaped '+name);return p
def build_files(out,pack,key):
 log=fixed(out,pack+'/'+key+'/build.log');err=fixed(out,pack+'/'+key+'/build.err')
 check('Runner.dll' in log.read_text() and 'error CS' not in log.read_text(),'successful compile evidence missing '+key)
 return {'exit_code':0,'stdout_sha':sha(log),'stderr_sha':sha(err)}
def red_files(out,pack,i):
 pre=pack+'/red'+str(i);err=fixed(out,pre+'.err');log=fixed(out,pre+'.log');aux=fixed(out,pre+'.jsonl');check(RED[i] in err.read_text() and 'SameVersionAfterStop' in err.read_text() and not log.read_text().strip(),'bad exact negative output')
 return {'mode':i,'exit_code':3,'stderr_sha':sha(err),'stdout_sha':sha(log),'observations_sha':sha(aux)}
def verify(out,su,just=None,pending=False):
 camp=readj(fixed(out,'campaign.json'));cid=camp['id'];check(str(uuid.UUID(cid))==cid and camp['suite_sha']==su,'bad campaign')
 for pack in ([just] if just else PACKS):
  rec=readj(fixed(out,pack+('.tmp' if pending else '.pass.json')));report=fixed(out,pack+'/artifact.json');ra=fixed(out,pack+'/R.tsv');r=readj(report)
  check((rec['campaign'],rec['pack'],rec['status'],rec['suite_sha'],rec['product_manifest_sha'])==(cid,pack,'PASS',su,HNEW),'receipt identity')
  check((rec['test_output_path'],rec['test_output_sha'],rec['results_path'],rec['results_sha256'])==(pack+'/R.tsv',sha(ra),pack+'/artifact.json',sha(report)),'bad paths/hashes')
  check((r['campaign'],r['suite_sha'],r['pack'],r['product_manifest_sha'])==(cid,su,pack,HNEW) and set(r['runs'])==set(ARMS),'bad artifact identity')
  check(r.get('executor')=='Darwin' and bool(r.get('machine')) and r.get('sdk','').split('.')[0]=='10' and str(uuid.UUID(r['run_id']))==r['run_id'],'not three certified Mac function runs')
  qb={}
  for arm in ARMS:
   raw=fixed(out,pack+'/'+arm+'.tsv');aux=fixed(out,pack+'/'+arm+'.jsonl');err=fixed(out,pack+'/'+arm+'.err');rows,qb[arm]=evidence(arm,pack,raw,aux)
   check(not err.read_text().strip() and raw.read_bytes()==ra.read_bytes() and r['runs'][arm]=={'rows':rows,'exit_code':0,'semantic_sha':sha(raw),'observations_sha':sha(aux),'stderr_sha':sha(err)},'failed product semantics '+arm)
  tables(pack,qb)
  check(r['builds']=={k:build_files(out,pack,k) for k in (('R','candidate','RED') if pack=='lifecycle' else ('R','candidate'))},'build receipts fail')
  check(r['negative']==([red_files(out,pack,i) for i in range(3)] if pack=='lifecycle' else []),'red receipts fail')
 return cid
def main():
 p=argparse.ArgumentParser();p.add_argument('pack',choices=['init','verify','geometry','lifecycle','fulltrack']);p.add_argument('--source');p.add_argument('--results',required=True);p.add_argument('--negative-source');p.add_argument('--suite-sha',required=True);a=p.parse_args()
 su,listing=guard(ROOT,ROOT/'MANIFEST.sha256',a.suite_sha);out=Path(a.results).resolve();campaign=out/'campaign.json'
 if a.pack=='verify':
  print('verified functional campaign',verify(out,su));return
 if a.pack=='init':
  check(not out.exists() or (out.is_dir() and not any(out.iterdir())),'choose a new empty results directory')
  out.mkdir(parents=True,exist_ok=True);campaign.write_text(json.dumps(dict(suite_sha=su,id=str(uuid.uuid4()))));print(campaign);return
 check(a.source and campaign.is_file() and json.loads(campaign.read_text())['suite_sha']==su,'init same campaign first')
 source=Path(a.source).resolve();prod_sha,plist=guard(source,source/'SHA256SUMS',HNEW);check(len(plist)==22,'not 22 immutable inputs')
 ref=ROOT/'reference';_,rl=guard(ref/'Prediction',ref/'product.sha256',HREF);check(len(rl)==10,'not ten original sources')
 check({p.name for p in (source/'work'/'Prediction').glob('*.cs')}=={Path(s).name for s in plist if s.startswith('work/Prediction/') and s.endswith('.cs')},'extra candidate source')
 check({p.name for p in (ref/'Prediction').glob('*.cs')}==set(rl),'extra reference source')
 check({p.relative_to(ROOT).as_posix() for p in (ROOT/'code').glob('*.cs')}=={s for s in listing if s.startswith('code/') and s.endswith('.cs')},'extra driver source')
 folder=out/a.pack;folder.mkdir(exist_ok=False);base=callbuild(folder/'R',ref,False);variant=callbuild(folder/'candidate',source/'work',True);allq={};runs={};refrows=None;negative=[]
 if a.pack=='lifecycle':
  red=callbuild(folder/'RED',prep_old(folder,source/'work',a.negative_source),False)
  for mode,expression in enumerate(['old sample accepted','old cancel killed','stale cancel dropped']):
   err=folder/('red%d.err'%mode);rc=run(['dotnet',str(red),'negative'+str(mode),'RED',str(folder/('red%d.jsonl'%mode))],folder/('red%d.log'%mode),err)
   check(rc==3 and expression in err.read_text(),'old candidate did not reproduce exact failure: '+str(mode));negative.append(red_files(out,a.pack,mode))
 for arm in ['R','N','G','L','GL']:
  raw=folder/(arm+'.tsv');aux=folder/(arm+'.jsonl');rc=run(['dotnet',str(base if arm=='R' else variant),a.pack,arm,str(aux)],raw,folder/(arm+'.err'));check(rc==0,'public API assertion failed on '+arm+'; inspect '+str(folder/(arm+'.err')))
  count,q=evidence(arm,a.pack,raw,aux);allq[arm]=q;runs[arm]={'rows':count,'exit_code':rc,'semantic_sha':sha(raw),'observations_sha':sha(aux),'stderr_sha':sha(folder/(arm+'.err'))}
  if arm=='R':refrows=raw.read_bytes()
  else:check(raw.read_bytes()==refrows,'semantic trace differs in '+arm)
 tables(a.pack,allq)
 report=folder/'artifact.json';report.write_text(json.dumps(dict(campaign=json.loads(campaign.read_text())['id'],pack=a.pack,suite_sha=su,product_manifest_sha=prod_sha,executor=platform.system(),machine=platform.machine(),run_id=str(uuid.uuid4()),sdk=subprocess.check_output(['dotnet','--version'],text=True).strip(),runs=runs,negative=negative,builds={k:build_files(out,a.pack,k) for k in (('R','candidate','RED') if a.pack=='lifecycle' else ('R','candidate'))}),indent=2))
 raw=folder/'R.tsv';receipt=dict(status='PASS',pack=a.pack,suite_sha=su,product_manifest_sha=prod_sha,campaign=json.loads(campaign.read_text())['id'],test_output_path=raw.relative_to(out).as_posix(),test_output_sha=sha(raw),results_path=report.relative_to(out).as_posix(),results_sha256=sha(report))
 tmp=out/(a.pack+'.tmp');tmp.write_text(json.dumps(receipt,indent=2));verify(out,su,just=a.pack,pending=True);os.replace(tmp,out/(a.pack+'.pass.json'));print(json.dumps(receipt))
if __name__=='__main__':main()

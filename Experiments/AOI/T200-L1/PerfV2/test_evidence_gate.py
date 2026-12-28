"""Synthetic transport rejection tests. Never launches product or benchmark."""
import tempfile,json,zipfile,copy,uuid,collections,subprocess,sys
from types import SimpleNamespace
from pathlib import Path
import gate
C='4c9af265-e7fb-45d7-9677-baa07f30c3e2';ALT='50cbf265-90ba-433b-9831-5ff2c109b1d9';S='a'*64
def wr(p,v):p.parent.mkdir(parents=True,exist_ok=True);p.write_text(v if isinstance(v,str) else json.dumps(v))
def edit(p,fn):
 v=json.loads(p.read_text());fn(v);wr(p,v)
def invalid(why,fn):
 try:fn()
 except (ValueError,KeyError,TypeError,IndexError,FileNotFoundError):return
 raise RuntimeError('negative control accepted: '+why)
def fixture(root):
 wr(root/'campaign.json',{'suite_sha':S,'id':C})
 for pack in gate.PACKS:
  runs={};builds={};neg=[];folder=root/pack;folder.mkdir()
  def put(path,content):p=folder/path;wr(p,content);return gate.hx(p)
  matrix=[(s,r,o,f)for s in (7193,104729)for r in (0,10,100)for o in (0,1)for f in range(26)]
  for arm in gate.ARMS:
   side=[];lines=[]
   if pack=='geometry':
    seq=[('geo',j)for j in range(38)]+[('t200',j)for j in range(3)]
    lines=[f'{k}\t{i}\tSYNTHETIC-GATE-SHAPE-ONLY'for k,i in seq]
    side=[{'kind':'geometry'if k=='geo'else k,'j':i}for k,i in seq if arm!='R' or k!='geo']
   elif pack=='lifecycle':
    seq=[('history',j)for j in range(324)]+[('phase',j)for j in range(3)]+[('lease',j)for j in range(5)]+[('session',0)]+[('generation',j)for j in range(3)]+[('share',0)]
    lines=[f'{k}\t{i}\tSYNTHETIC-GATE-SHAPE-ONLY'for k,i in seq]
    side=[dict(kind='share',callbacks=2,queryHits=1,sampleBoxes=int('L' not in arm),centerWrites=int('L' in arm),writes=1)]
   else:
    sig='1111111111111111'
    for j,(s,r,o,f) in enumerate(matrix):
     live=17671 if f in (10,11)else 17689
     vals=[s,r,o,f,live,17689 if f==0 else 18 if f==12 else 0,18 if f==10 else 0,0,sig,sig,sig,sig,0,0,0,sig,1,sig,1]
     lines.append('full\t'+str(j)+'\t'+':'.join(map(str,vals)))
     if arm!='R':
      for i in (0,1):side.append(dict(kind='observer',seed=s,ratio=r,order=o,f=f,observer=i^o,history=1,exact=1,quick=0,calls=0,full=0,outside=0,mixed=0,fallback=0,proofs=0,actualKeys=0,nominal=0))
      if f==25:side.append(dict(kind='production',seed=s,ratio=r,order=o))
   runs[arm]=dict(rows=len(lines),exit_code=0,semantic_sha=put(arm+'.tsv','\n'.join(lines)+'\n'),observations_sha=put(arm+'.jsonl',''.join(json.dumps(v)+'\n'for v in side)),stderr_sha=put(arm+'.err',''))
  for k in (['R','candidate','RED']if pack=='lifecycle'else['R','candidate']):builds[k]=dict(exit_code=0,stdout_sha=put(k+'/build.log','SYNTHETIC ONLY'),stderr_sha=put(k+'/build.err',''))
  if pack=='lifecycle':
   for i,m in enumerate(gate.RED):
    neg.append(dict(mode=i,exit_code=3,stdout_sha=put(f'red{i}.log',''),observations_sha=put(f'red{i}.jsonl',''),stderr_sha=put(f'red{i}.err',m+' -- SYNTHETIC ONLY')))
  art=dict(run_id=str(uuid.uuid4()),executor="Darwin",machine="SYNTHETIC",sdk="10.synthetic",campaign=C,pack=pack,suite_sha=S,product_manifest_sha=gate.P_SHA,runs=runs,builds=builds,negative=neg)
  report=put('artifact.json',art)
  wr(root/(pack+'.pass.json'),dict(campaign=C,pack=pack,status='PASS',suite_sha=S,product_manifest_sha=gate.P_SHA,test_output_path=pack+'/R.tsv',test_output_sha=runs['R']['semantic_sha'],results_path=pack+'/artifact.json',results_sha256=report))
def check_cases():
 from contextlib import contextmanager
 with tempfile.TemporaryDirectory() as d:
  root=Path(d)/'evidence';root.mkdir();fixture(root);gate.gate_evidence(root,C,S)
  # This fixture cannot pass functional verification: semantic payloads intentionally non-product.
  def alter(files,fn):
   saved={p:p.read_bytes()for p in files};fn()
   try:invalid('tampered evidence',lambda:gate.gate_evidence(root,C,S))
   finally:
    for p,b in saved.items():p.write_bytes(b)
  if len(sys.argv)>1:
   verifier=Path(sys.argv[1]).resolve();assert gate.hx(verifier.parent/'MANIFEST.sha256')==gate.FUNCTION_SHA;assert gate.hx(verifier)==next(l.split()[0]for l in (verifier.parent/'MANIFEST.sha256').read_text().splitlines() if l.split()[-1].split('/')[-1]=='run.py');rc=subprocess.run([sys.executable,'-B','-I',str(verifier),'verify','--results',str(root),'--suite-sha',S],capture_output=True,text=True);assert rc.returncode!=0 and 'verified functional campaign' not in rc.stdout;print('frozen functional verifier rejects synthetic full gate-shaped evidence')
  p=root/'lifecycle.pass.json';ap=root/'lifecycle/artifact.json'
  alter([p],lambda:edit(p,lambda r:r.update(campaign=ALT)))
  alter([p],lambda:edit(p,lambda r:r.update(test_output_path='geometry/R.tsv',test_output_sha=gate.hx(root/'geometry/R.tsv'))))
  alter([p],lambda:edit(p,lambda r:r.update(results_path='geometry/artifact.json',results_sha256=gate.hx(root/'geometry/artifact.json'))))
  def changing(fn):
   edit(ap,fn);edit(p,lambda r:r.update(results_sha256=gate.hx(ap)))
  alter([p,ap],lambda:changing(lambda r:r.update(campaign=ALT)))
  alter([p,ap],lambda:changing(lambda r:r['runs'].pop('GL')))
  alter([p,ap],lambda:changing(lambda r:r['negative'][1].update(exit_code=0)))
  alter([p,ap],lambda:changing(lambda r:r.update(suite_sha='b'*64)))
  alter([p,ap],lambda:changing(lambda r:r.update(executor='Linux')))
  alter([p,ap],lambda:changing(lambda r:r.update(run_id=json.loads((root/'geometry/artifact.json').read_text())['run_id'])))
  oldlog=root/'lifecycle/red1.err'
  def wrongold():
   oldlog.write_text('unrelated exception');changing(lambda r:r['negative'][1].update(stderr_sha=gate.hx(oldlog)))
  alter([p,ap,oldlog],wrongold)
  st=root/'geometry/G.tsv';sa=root/'geometry/artifact.json';sr=root/'geometry.pass.json'
  def short():
   st.write_text('geo\t0\tstub\n');edit(sa,lambda r:r['runs']['G'].update(semantic_sha=gate.hx(st),rows=1));edit(sr,lambda r:r.update(results_sha256=gate.hx(sa)))
  alter([st,sa,sr],short)
  q=root/'fulltrack/GL.jsonl';art=root/'fulltrack/artifact.json';receipt=root/'fulltrack.pass.json'
  def dupe():
   lines=q.read_text().splitlines();lines[1]=lines[0];q.write_text('\n'.join(lines)+'\n');edit(art,lambda r:r['runs']['GL'].update(observations_sha=gate.hx(q)));edit(receipt,lambda r:r.update(results_sha256=gate.hx(art)))
  alter([q,art,receipt],dupe)
  alias=Path(d)/'alias';alias.mkdir();wr(alias/'campaign.json',{'suite_sha':S,'id':C});wr(alias/'empty.json',{})
  for pack in gate.PACKS:
   h=gate.hx(alias/'empty.json');wr(alias/(pack+'.pass.json'),dict(status='PASS',suite_sha=S,product_manifest_sha=gate.P_SHA,pack=pack,campaign=C,test_output_path='empty.json',test_output_sha=h,results_path='empty.json',results_sha256=h))
  invalid('three receipts reuse {}',lambda:gate.gate_evidence(alias,C,S))
  path=Path(d)/'bad.zip'
  with zipfile.ZipFile(path,'w')as z:z.writestr('../outside','x')
  invalid('traversal',lambda:gate.inflate(path,gate.hx(path),Path(d)/'scratch'))
  invalid('wrong extern SHA',lambda:gate.inflate(path,'0'*64,Path(d)/'scratch2'))
  rel=Path(d)/'release.json';ps='b'*64;es='c'*64;ff=gate.FUNCTION_SHA
  def reviews(d):return [dict(seat=x,result='PASS',manifest_sha=d,evidence_url='https://example.invalid/'+x)for x in ('test-review-A','test-review-B')]
  release=dict(function_sha=ff,perf_sha=ps,product_sha=gate.P_SHA,campaign=C,evidence_zip_sha=es,execution_target='cloud-linux-serial',functional=reviews(ff),performance=reviews(ps));wr(rel,release)
  a=SimpleNamespace(function_sha=ff,perf_sha=ps,campaign=C,evidence_sha=es,release_json=rel,release_sha=gate.hx(rel));gate.release(a)
  for bad in (dict(campaign=ALT),dict(function_sha=S),dict(product_sha='9'*64),dict(performance=reviews(ps)[:1]),dict(functional=[reviews(ff)[0]]*2),dict(evidence_zip_sha='5'*64),dict(execution_target='Darwin')):
   wr(rel,{**release,**bad});a.release_sha=gate.hx(rel);invalid('false or unbound approval',lambda:gate.release(a))
 print('Seven release binding/authorization negatives rejected.')
 print('15 corrupted evidence/signature/arm/campaign/log/matrix/archive cases REJECTED; shape-only positive is synthetic, not a functional PASS.')
if __name__=='__main__':check_cases()

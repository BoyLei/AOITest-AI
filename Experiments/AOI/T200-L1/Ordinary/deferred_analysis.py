import json,csv,math,statistics as st,zipfile,hashlib
from pathlib import Path
d=Path(__file__).resolve().parent;w=d/'deferred';p=w/'raw';out=w/'report';out.mkdir(exist_ok=False)
def sha(p):return hashlib.sha256(p.read_bytes()).hexdigest()
def rr(p):return [a for a in csv.DictReader(p.open())if int(a['tick'])%12]
def stats(row,k):
 x=[float(r[k])for r in row];return {'mean':st.mean(x),'p95':sorted(x)[math.ceil(.95*len(x))-1]}
keys=['full_ms','samples_ms','flush_ms','query_ms','alloc_bytes','main_reads','remote_reads','TotalActualBodyWrites','TotalSpatialReindexes','TotalT200BodyQueues','TotalT200Skips','TotalT200Due','body_dirty','adds','removes']
tot={};delta={};n=0
for r in (10,100):
 for v in ('C','F','V'):
  files=sorted(p.glob(f'timed-*-{r}-{v}-*.csv'));assert len(files)==4;rows=[q for f in files for q in rr(f)];assert len(rows)==880;tot[f'{r}/{v}']={k:stats(rows,k)for k in keys};n+=len(rows)
 for base,var in [('C','F'),('F','V')]:
  label=f'{r}/{base}->{var}';delta[label]={}
  for k in keys[:5]:
   paired=[]
   for s in (0,1):
    for i in (0,1):
     a,b=[stats(rr(p/f'timed-{s}-{r}-{m}-{i}.csv'),k)for m in (base,var)]
     paired.append(dict(seed=s,order=i,abs_mean=b['mean']-a['mean'],rel_mean=None if a['mean']==0 else 100*(b['mean']/a['mean']-1),abs_p95=b['p95']-a['p95']))
   delta[label][k]=paired
for k,v in delta.items():print(k,[(m,[(round(x['abs_mean'],4),round(x['abs_p95'],4))for x in v[m]])for m in ['full_ms','samples_ms','flush_ms','query_ms']])
print('TOTALS',[(k,[round(v[c]['mean'],4)for c in keys[:5]])for k,v in tot.items()])
(out/'metrics.json').write_text(json.dumps(dict(ordinary_frames=n,aggregate=tot,paired=delta),indent=2))
files=[(q,'deferred/raw/'+q.name) for q in sorted(p.iterdir())]+[(q,'deferred/'+q.name)for q in [*sorted(w.glob('*.diff')),*sorted(w.glob('*.build.log')),w/'order.jsonl',w/'complete',out/'metrics.json']]+[(q,q.name)for q in [d/'run.py',d/'deferred.py',d/'deferred_analysis.py',d/'prepare.py']]
fa=d/'fused';files += [(q,'early-rejected/'+q.name) for q in [fa/'raw/audit-0-10-F-a.csv', fa/'raw/audit-0-10-F-a.log',fa/'F.diff',d/'fusion.py']]
import csv
def early(src):return {x['tick']:x for x in csv.DictReader(src.open())}
er=early(fa/'raw/audit-0-10-F-a.csv')['62'];ref=early(d.parent/'results/raw/audit-s0-10-N.csv')['62'];assert (er['adds'],er['removes'],ref['adds'],ref['removes'])==('0','0','11','2')
red=w/'early-red.json';red.write_text(json.dumps(dict(tick=62,actual=[er['adds'],er['removes']],reference=[ref['adds'],ref['removes']],timed=False)))
files.append((red,'early-rejected/report.json'))
mf=out/'SHA256SUMS';mf.write_text(''.join(sha(q)+'  '+k+'\n'for q,k in files))
z=out/'Deferred-Batch-Ordinary-Linux.zip'
with zipfile.ZipFile(z,'x',compression=zipfile.ZIP_DEFLATED)as f:
 for q,k in files:f.write(q,k)
 f.write(mf,mf.name)
with zipfile.ZipFile(z)as f:assert f.testzip() is None and all(q.read_bytes()==f.read(k)for q,k in files)
print('EVIDENCE',sha(z),z.stat().st_size,len(files))

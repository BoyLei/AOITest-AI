"""Usage: python3 audit.py official_raw_dir [diagnostic_raw_dir]. Standard library only; never consumes future inputs in product."""
from pathlib import Path
import csv,collections,statistics as s,math,sys
p=Path(sys.argv[1]); groups=collections.defaultdict(list);truth=collections.defaultdict(set)
for f in sorted(p.glob('K-*.csv')):
 _,seed,order,arm=f.stem.split('-'); rs=list(csv.DictReader(f.open())); assert [int(z['tick']) for z in rs]==list(range(60,300))
 for z in rs:
  q={k:(v if k in ('truth','trace') else float(v) if k.endswith('_ms') else int(v)) for k,v in z.items()};q.update(seed=seed,order=order);groups[arm].append(q)
  truth[(seed,q['tick'])].add(tuple(q[k] for k in ('trace','truth','main_truth','remote_truth','TotalActualBodyWrites','TotalPublishedFinalBodyCount')))
assert len(truth)==480 and all(len(x)==1 for x in truth.values())
for arm,rs in sorted(groups.items()):
 assert len(rs)==960;rs.sort(key=lambda x:x['full_ms']);p95=rs[math.ceil(.95*len(rs))-1]['full_ms'];tail=[r for r in rs if r['full_ms']>=p95]
 print(arm,'mean',s.mean(r['full_ms'] for r in rs),'P95',p95,'tail commits',sum(r['command_count']>0 for r in tail),'/',len(tail))
 for phase,selected in [('commit',[r for r in rs if r['command_count']]),('ordinary',[r for r in rs if not r['command_count']]),('p95+',tail)]:
  print(arm,phase,len(selected),{k:round(s.mean(r[k] for r in selected),3) for k in ('full_ms','begin_ms','samples_ms','flush_ms','command_ms','seal_ms','query_ms','TotalT200PlanBuilds','TotalT200Due','TotalT200InA','TotalT200MemberChecks','TotalSpatialEnqueues','TotalSpatialReindexes','adds','removes')})
 print('maxima',[(r['seed'],r['order'],r['tick'],r['full_ms'],r['command_ms'],r['flush_ms']) for r in rs[-3:]])
if len(sys.argv)>2:
 for f in sorted(Path(sys.argv[2]).glob('raw-*.csv')):
  _,seed,on=f.stem.split('-'); a=list(csv.DictReader(f.open())); b=list(csv.DictReader(next(p.glob(f'K-{seed}-*-N.csv')).open()))[:len(a)]
  keys=['trace','truth','main_truth','remote_truth','main_extra','remote_extra','adds','removes','command_count','samples','tick']+[k for k in a[0] if k.startswith('Total')]
  assert len(a)==len(b)==120 and all(x[k]==y[k] for x,y in zip(a,b) for k in keys);print('all equal:',f.name,len(a),len(keys))

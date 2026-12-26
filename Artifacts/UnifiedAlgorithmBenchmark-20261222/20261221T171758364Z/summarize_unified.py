import csv,collections,math,statistics,pathlib,sys
p=pathlib.Path(sys.argv[1]);status=(p/'Status.txt').read_text()
if not status.startswith('PASS '):raise SystemExit('not complete: '+status)
rows=list(csv.DictReader((p/'Samples.csv').open()))
groups=collections.defaultdict(list);pairs=collections.defaultdict(dict);names={}
skip={'scenario','repeat','route','algorithm','tick','trace_hash','state_hash','oracle'}
metrics=[k for k in rows[0] if k not in skip]
for row in rows:
 sc,rp,route=(int(row[k]) for k in ('scenario','repeat','route'))
 assert row['oracle']=='PASS'
 assert route not in names or names[route]==row['algorithm']
 names[route]=row['algorithm']
 groups[sc,rp,route].append(row)
 match=pairs[sc,rp,int(row['tick'])]
 assert route not in match
 match[route]=row
for key,match in pairs.items():
 assert set(match)==set(range(8)),key
 for field in ('trace_hash','state_hash','accepted','rejected','alive','inside','preview','outside','zone_changes'):
  assert len({r[field] for r in match.values()})==1,(key,field)
assert len(groups)==168 and len(rows)==20160 and len(pairs)==2520
assert {len(g) for g in groups.values()}=={120}
def values(g,k):return [(float(r[k]),int(r['tick']),int(r['repeat'])) for r in g if r[k]!='NA']
def stats(vals):
 if not vals:return [None]*6
 s=sorted(vals);n=len(s)
 return [statistics.mean(x[0] for x in s),s[0][0],s[-1][0],*[s[math.ceil(q*n)-1][0] for q in(.5,.95,.99)]]
def n(x):return 'NA' if x is None else f'{x:.9g}'
def entries(v,reverse=False):return ';'.join(f'{x:g}@{t}/r{r}' for x,t,r in sorted(v,key=lambda a:(-a[0] if reverse else a[0],a[2],a[1]))[:5]) or 'NA'
allgroups=dict(groups)
for key,g in groups.items():allgroups.setdefault((key[0],'all',key[2]),[]).extend(g)
results={}
with (p/'MetricSummary.csv').open('w',newline='') as f:
 w=csv.writer(f);w.writerow(['scenario','repeat','route','algorithm','metric','count','mean','min','max','P50','P95','P99','top5@tick/repeat','bottom5@tick/repeat'])
 for key,g in allgroups.items():
  for m in metrics:
   v=values(g,m);s=stats(v);results[key,m]=s
   w.writerow([*key,names[key[2]],m,len(v),*[n(x) for x in s],entries(v,True),entries(v)])
with (p/'Rankings.csv').open('w',newline='') as f:
 w=csv.writer(f);w.writerow(['scenario','repeat','metric','aggregation','rank','route','algorithm','value','0042_vs_route_percent_positive_0042_faster'])
 for sc in range(1,8):
  for repeat in (0,1,2,'all'):
   for metric in ('event_index_ms','observer_canonicalize_ms','e2e_ms'):
    for idx,agg in ((0,'mean'),(4,'P95'),(5,'P99')):
     ranked=sorted((results[(sc,repeat,route),metric][idx],route) for route in range(8))
     new=results[(sc,repeat,7),metric][idx]
     for rank,(x,route) in enumerate(ranked,1):
      w.writerow([sc,repeat,metric,agg,rank,route,names[route],n(x),f'{100*(x-new)/x:.2f}' if x else 'NA'])
print(f'PASS {len(rows)} rows {len(groups)} groups {len(pairs)} matched 8-route ticks')
for sc in range(1,8):
 ranked=sorted((results[(sc,'all',route),'e2e_ms'][0],route) for route in range(8))
 print(sc,' | '.join(f'{names[route]}={x:.3f}' for x,route in ranked))

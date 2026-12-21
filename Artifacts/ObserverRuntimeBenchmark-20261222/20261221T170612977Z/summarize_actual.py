import csv,collections,math,statistics,pathlib,sys
p=pathlib.Path(sys.argv[1])
if not (p/'Status.txt').read_text().startswith('PASS '):raise SystemExit('not complete')
rows=list(csv.DictReader((p/'Samples.csv').open()))
groups=collections.defaultdict(list);pairs=collections.defaultdict(dict)
skip={'scenario','repeat','precise','implementation','tick','trace_hash','state_hash','oracle'}
metrics=[k for k in rows[0] if k not in skip]
for row in rows:
 key=(int(row['scenario']),int(row['repeat']),int(row['precise']))
 assert row['oracle']=='PASS'
 groups[(*key,row['implementation'])].append(row)
 pair=pairs[(*key,int(row['tick']))]
 assert row['implementation'] not in pair
 pair[row['implementation']]=row
for key,pair in pairs.items():
 assert set(pair)=={'003','0042'},key
 for field in ('trace_hash','state_hash','accepted','rejected','inside','preview','desired','remote_inside','remote_preview'):
  assert pair['003'][field]==pair['0042'][field],(key,field)
 for row in pair.values():
  assert int(row['leases'])<=4096 and int(row['rents'])<=128 and int(row['prefetched'])<=256
assert len(groups)==96 and len(rows)==11520 and len(pairs)==5760
assert {len(g) for g in groups.values()}=={120}
def values(g,k):return [(float(r[k]),int(r['tick']),int(r['repeat'])) for r in g if r[k]!='NA']
def stats(vals):
 if not vals:return [None]*6
 s=sorted(vals);n=len(s)
 return [statistics.mean(x[0] for x in s),s[0][0],s[-1][0],*[s[math.ceil(q*n)-1][0] for q in(.5,.95,.99)]]
def num(x):return 'NA' if x is None else f'{x:.9g}'
def rate(a,b):return 'NA' if a is None or b is None or a==0 else f'{100*(a-b)/a:.2f}'
def entries(v,rev=False):return ';'.join(f'{x:g}@{t}/r{r}' for x,t,r in sorted(v,key=lambda a:(-a[0] if rev else a[0],a[2],a[1]))[:5]) or 'NA'
allgroups=dict(groups)
for key,g in groups.items():allgroups.setdefault((key[0],'all',key[2],key[3]),[]).extend(g)
allrows={}
with (p/'MetricSummary.csv').open('w',newline='') as sf,(p/'Improvement.csv').open('w',newline='') as df:
 w=csv.writer(sf);c=csv.writer(df)
 w.writerow(['scenario','repeat','precise','implementation','metric','count','mean','min','max','P50','P95','P99','top5@tick/repeat','bottom5@tick/repeat'])
 c.writerow(['scenario','repeat','precise','metric','aggregation','old003','new0042','improvement_percent_positive_is_reduction'])
 for key,g in allgroups.items():
  for m in metrics:
   v=values(g,m);s=stats(v);allrows[key,m]=s
   w.writerow([*key,m,len(v),*[num(x) for x in s],entries(v,True),entries(v)])
 for key in dict.fromkeys(k[:3] for k in allgroups):
  for m in metrics:
   a=allrows[(*key,'003'),m];b=allrows[(*key,'0042'),m]
   for i,agg in [(0,'mean'),(4,'P95'),(5,'P99')]:c.writerow([*key,m,agg,num(a[i]),num(b[i]),rate(a[i],b[i])])
print(f'PASS rows={len(rows)}, groups={len(groups)}, matched pairs={len(pairs)}')
for scenario in range(1,9):
 for precision in range(2):
  key=(scenario,'all',precision)
  def pair(m):
   a=allrows[(*key,'003'),m];b=allrows[(*key,'0042'),m]
   return a,b
  a,b=pair('e2e_wall_ms');ca,cb=pair('core_wall_ms')
  print(scenario,precision,'core',num(ca[0]),num(cb[0]),rate(ca[0],cb[0]),'e2e',num(a[0]),num(b[0]),rate(a[0],b[0]),'p95',num(a[4]),num(b[4]),rate(a[4],b[4]),'p99',num(a[5]),num(b[5]),rate(a[5],b[5]))
print('GC allocated/pauses NA if unsupported; Gen0 process collection counts total',sum(int(r['gc_collections_gen0']) for r in rows if r['gc_collections_gen0']!='NA'))

import csv, collections, math, statistics, pathlib, sys
p=pathlib.Path(sys.argv[1]); status=p.with_suffix(p.suffix+'.status').read_text()
if not status.startswith('PASS '): raise SystemExit(status)
rows=list(csv.DictReader(p.open())); candidate=sys.argv[2]; groups=collections.defaultdict(list); pairs=collections.defaultdict(dict)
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
    assert set(pair)=={'003',candidate}, key
    for field in ['trace_hash','state_hash','alive','events','accepted','rejected','reindexed','bucket_adds','bucket_removes','inside','preview','authorized','unique_candidates']:
        assert pair['003'][field]==pair[candidate][field],(key,field,pair['003'][field],pair[candidate][field])
count=set(len(g) for g in groups.values());assert len(count)==1
def values(g,k): return [(float(r[k]),int(r['tick']),int(r['repeat'])) for r in g if r[k]!='NA']
def stats(vals):
    if not vals:return [None]*6
    s=sorted(vals);n=len(s)
    return [statistics.mean(x[0] for x in s),s[0][0],s[-1][0],*[s[math.ceil(q*n)-1][0] for q in(.5,.95,.99)]]
def num(x):return 'NA' if x is None else f'{x:.9g}'
def rate(a,b):return 'NA' if a is None or b is None or a==0 else f'{100*(a-b)/a:.2f}'
def entries(v,rev=False):
    return ';'.join(f'{x:g}@{t}/r{r}' for x,t,r in sorted(v,key=lambda p:(-p[0] if rev else p[0],p[2],p[1]))[:5]) or 'NA'
allgroups=dict(groups)
for key,g in groups.items(): allgroups.setdefault((key[0],'all',key[2],key[3]),[]).extend(g)
allrows={}
with p.with_name(p.stem+'-MetricSummary.csv').open('w',newline='') as sf,p.with_name(p.stem+'-Improvement.csv').open('w',newline='') as df:
    w=csv.writer(sf);c=csv.writer(df)
    w.writerow(['scenario','repeat','precise','implementation','metric','count','mean','min','max','P50','P95','P99','top5@tick/repeat','bottom5@tick/repeat'])
    c.writerow(['scenario','repeat','precise','metric','aggregation','old003','new'+candidate,'improvement_percent_positive_is_reduction'])
    for key,g in allgroups.items():
        for m in metrics:
            v=values(g,m);s=stats(v);allrows[key,m]=s
            w.writerow([*key,m,len(v),*[num(x) for x in s],entries(v,True),entries(v)])
    for key in dict.fromkeys(k[:3] for k in allgroups):
        for m in metrics:
            a=allrows[(*key,'003'),m];b=allrows[(*key,candidate),m]
            for i,agg in [(0,'mean'),(4,'P95'),(5,'P99')]: c.writerow([*key,m,agg,num(a[i]),num(b[i]),rate(a[i],b[i])])
print(f'PASS samples={len(rows)}, groups={len(groups)}, samples/group={next(iter(count))}, matched={len(pairs)}')
for scenario in sorted({key[0] for key in groups}):
    for precise in range(2):
        key=(scenario,'all',precise)
        a=allrows[(*key,'003'),'slice_wall_ms'];b=allrows[(*key,candidate),'slice_wall_ms']
        ac=allrows[(*key,'003'),'observer_core_ms'];bc=allrows[(*key,candidate),'observer_core_ms']
        ag=allrows[(*key,'003'),'gc_thread_bytes'];bg=allrows[(*key,candidate),'gc_thread_bytes']
        print(scenario,precise, 'core',num(ac[0]),num(bc[0]),rate(ac[0],bc[0]),'e2e',num(a[0]),num(b[0]),rate(a[0],b[0]),'p95',num(a[4]),num(b[4]),rate(a[4],b[4]),'p99',num(a[5]),num(b[5]),rate(a[5],b[5]),'alloc',num(ag[0]),num(bg[0]))

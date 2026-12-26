from pathlib import Path
import csv, hashlib, math, re, collections, statistics, datetime
p=Path(__file__).parent
run='20261221T154031053Z'
assert p.joinpath('Status.txt').read_text().strip()==f'PASS {run} groups=141/141'
assert p.joinpath('SuiteStatus.txt').read_text().strip()==f'PASS core + integration + benchmark; PASS {run} groups=141/141'
rows=list(csv.DictReader(p.joinpath('Samples.csv').open()))
assert len(rows)==8460 and {r['run_id'] for r in rows}=={run}
groups=collections.defaultdict(list); traces=collections.defaultdict(set)
def eq(a,b):
    return math.isnan(a) and math.isnan(b) or math.isclose(a,b,rel_tol=5e-8,abs_tol=1e-8)
countfields=('trace_hash','alive','deaths','respawns','events','unique_dirty','candidates','inside','preview','outside','leases','rents','returns')
for r in rows:
    tick=int(r['tick'])
    assert re.fullmatch('[0-9A-F]{16}',r['trace_hash']) and r['oracle']=='PASS'
    assert r['gc_thread_bytes']=='NA'
    assert int(r['events'])>=int(r['unique_dirty'])
    assert int(r['inside'])+int(r['preview'])+int(r['outside'])==int(r['leases'])
    assert eq(float(r['core_ms']),sum(float(r[k]) for k in ('index_ms','query_ms','mark_ms','classify_ms')))
    assert eq(float(r['end_to_end_ms']),sum(float(r[k]) for k in ('source_ms','core_ms','lease_ms')))
    if r['fine_cell']!='NA':
        assert r['snapshot_ms']=='NA' and r['snapshot_scanned']=='0'
        assert eq(float(r['index_ms']),float(r['queue_ms'])+float(r['flush_ms']))
        assert int(r['fine'])+int(r['coarse'])+int(r['large'])==int(r['alive'])
    else:
        assert r['queue_ms']==r['flush_ms']=='NA'
        assert all(r[k]=='NA' for k in ('fine','coarse','large','reindexed','bucket_adds','bucket_removes','bucket_count'))
        assert float(r['index_ms'])>=float(r['snapshot_ms'])-1e-8
    group=(r['scenario'],int(r['repeat']),int(r['movers_percent']),int(r['death_on']),r['algorithm'],r['fine_cell'])
    groups[group].append(r)
    trace=('special' if r['scenario']=='special' else 'main',int(r['movers_percent']),int(r['death_on']),tick)
    traces[trace].add(tuple(r[k] for k in countfields))
assert len(groups)==141 and all(len(v)==1 for v in traces.values()) and len(traces)==420
for key,rs in groups.items():
    assert [int(x['tick']) for x in rs]==list(range(60))
    for i in range(1,60):
        assert int(rs[i]['alive'])==int(rs[i-1]['alive'])-int(rs[i]['deaths'])+int(rs[i]['respawns'])
        assert int(rs[i]['leases'])==int(rs[i-1]['leases'])+int(rs[i]['rents'])-int(rs[i]['returns'])
assert collections.Counter(k[0] for k in groups)=={'main':126,'sensitivity':6,'special':9}
# Ensure each main condition has all seven algorithms for all 3 repeats.
for d in (0,1):
 for v in (0,10,100):
  for repeat in range(3):
   subset=[k for k in groups if k[:4]==('main',repeat,v,d)]
   assert len(subset)==7 and len(set(k[4] for k in subset))==7
for v in (0,10,100):
 assert {k[5] for k in groups if k[:4]==('sensitivity',0,v,1)}=={'4','16'}
assert len({k[4] for k in groups if k[0]=='special'})==7
lines=p.joinpath('Summary.txt').read_text().splitlines()
assert lines[2]=='GC thread calibrated=False'
header=re.compile(r'(main|sensitivity|special) repeat=(\d+) movers=(\d+) death=(True|False) algorithm=(.+) fine=(\d+) oracle=60/60 deaths=(\d+) respawns=(\d+) reindex=(\d+) maxLarge=(\d+)')
line_re=re.compile(r'([^:]+): count=(\d+) mean=(\S+) min=(\S+) max=(\S+) p50=(\S+) p95=(\S+) p99=(\S+) window=(\d+)/(\d+) overwritten=(\d+) rejected=(\d+) \| top5=(.+) \| bottom5=(.+)')
seen=set(); metrics=0; tie_order_differences=0
for line in lines[3:]:
 m=header.fullmatch(line)
 if m:
  sc,rp,mv,death,name,cell,*tot=m.groups()
  k=(sc,int(rp),int(mv),int(death=='True'),name,cell if name.startswith('Incremental') else 'NA')
  assert k not in seen;seen.add(k);rg=groups[k]
  d,r,reindex,maxlarge=map(int,tot)
  assert (d,r)==((7504,3932) if death=='True' else (0,0))
  assert d>=sum(int(x['deaths']) for x in rg) and r>=sum(int(x['respawns']) for x in rg)
  if k[-1]!='NA':
   assert reindex>=sum(int(x['reindexed']) for x in rg) and maxlarge>=max(int(x['large']) for x in rg)
  else:assert reindex==maxlarge==0
  continue
 m=line_re.fullmatch(line);assert m,line
 name,count,mean,minv,maxv,p50,p95,p99,win,cap,over,reject,top,bottom=m.groups()
 v=[(float(x[name]),int(x['tick'])) for x in rg if x[name]!='NA'];n=len(v)
 assert tuple(map(int,[count,win,cap,over,reject]))==(n,n,60,0,60-n)
 s=sorted(a for a,t in v)
 exp=[statistics.fmean(s),s[0],s[-1],*[s[math.ceil(q*n)-1] for q in (.50,.95,.99)]] if n else [math.nan]*6
 assert all(eq(float(x),y) for x,y in zip([mean,minv,maxv,p50,p95,p99],exp)),line
 for actual,expected in ((top,sorted(v,key=lambda x:(-x[0],x[1]))[:5]),(bottom,sorted(v,key=lambda x:(x[0],x[1]))[:5])):
  pairs=[] if actual=='n/a' else [(float(a.split('@frame=')[0]),int(a.split('@frame=')[1])) for a in actual.split(', ')]
  assert len(pairs)==len(expected) and all(eq(a,c) for (a,b),(c,d) in zip(pairs,expected)),line
  assert len(set(b for a,b in pairs))==len(pairs) and all(b in dict((t,a) for a,t in v) and eq(a,dict((t,a) for a,t in v)[b]) for a,b in pairs),line
  if [b for a,b in pairs]!=[b for a,b in expected]: tie_order_differences+=1
 metrics+=1
assert len(seen)==141 and metrics==141*32
print('PASS',len(rows),len(groups),len(traces),metrics,'rounding tie orders',tie_order_differences)
def stat(rs,field):
 a=sorted(float(x[field]) for x in rs);n=len(a)
 return (statistics.fmean(a),a[math.ceil(.95*n)-1],a[math.ceil(.99*n)-1])
def fmt(v):return '/'.join(f'{x:.3f}' for x in v)
t='''# 旺财｜独立七算法性能证据验收
RunID 20261221T154031053Z｜AOITest / Unity Editor 2022.3.62f3c1 Apple M1 Pro。2026-12-21 23:47 SGT。
- 141/141组，8460唯一采样，主126组、敏感性6组、专项9组，每组60帧。主每个算法、运动率、死生开关均3次重复（180帧）。
- 420个同场景、死生开关、运动率、tick键：跨算法、重复与对应灵敏度，trace_hash、死亡重生、活体、原始事件数、去重dirty数、候选/三区/租约/租借归还计数完全相同。逐tick活体与租约守恒（首帧无前帧故从第二帧查），所有Oracle PASS。新算法三层成员总数等于Alive，snapshot_scanned=0；队列+flush=索引，旧快照fill纳入索引。
- 4512项（141×32）指标重新计算 count/mean/min/max/p50/p95/p99、top5/bottom5数值及帧标识回查均匹配原始Summary；CSV十进制舍入后的等值排序与内部浮点值可能不同（个别同值帧顺序不能独立复原）。每帧Core=Index+Query+Mark+Classify，E2E=Source+Core+Lease；Source包括实体生命、运动、真实变动事件收集；Queue去重计入Index。
- GC校准False，全8460行GC均NA。没有帧GC、实际原生/托管内存、候选桶访问数、内部重复候选次数；只知最终输出无重复（Unity oracle）。不能用BucketCount冒充访问数量或内存。
- 没有原始事件明细CSV，不能外部重新生成trace hash，15热身帧也没有CSV；依据Unity内置Trace校验，外部仅检验采样hash及输出一致和计数守恒。Summary死亡/复生总数7504/3932含15热身，不是60采样帧计数。特殊场景是边界/瞬移/Boss合并轨迹，不能分别归因；4/16m只各运动率死生开启一次，8m取主重复0的60样本横向，不作三重复同权排名。所有数据为单次Editor逻辑运行、无渲染、非移动设备生产预算。
\n## 文件摘要\n'''
for f in ('Status.txt','SuiteStatus.txt','Samples.csv','Summary.txt'):
 t+=f'- {f}: `{hashlib.sha256(p.joinpath(f).read_bytes()).hexdigest()}`\n'
t+='\n## 主算法：按E2E均值排名，180帧聚合（mean/P95/P99 ms）\n\n| 死生 | 移动率 | 排名 | 算法 | Core | E2E | Index |\n|---|---:|---:|---|---|---|---|\n'
for d in (0,1):
 for mv in (0,10,100):
  agg=collections.defaultdict(list)
  for k,rs in groups.items():
   if k[0]=='main' and k[2:4]==(mv,d):agg[k[4]].extend(rs)
  order=sorted(agg,key=lambda name:stat(agg[name],'end_to_end_ms')[0])
  print(d,mv,[(a,fmt(stat(agg[a],'end_to_end_ms'))) for a in order])
  for rank,name in enumerate(order,1):
   rs=agg[name];assert len(rs)==180
   t+=f'| {d} | {mv}% | {rank} | {name} | {fmt(stat(rs,"core_ms"))} | {fmt(stat(rs,"end_to_end_ms"))} | {fmt(stat(rs,"index_ms"))} |\n'
t+='\n## 细格敏感性：死生开启，同种子各一次、8m取主repeat0\n\n| 移动率 | 细/粗格 | Core | E2E | Index | 重索引均值 | 桶增/删均值 | 桶数均值 |\n|---|---|---|---|---|---:|---|---:|\n'
for mv in (0,10,100):
 sub=[(k,rs) for k,rs in groups.items() if k[1:4]==(0,mv,1) and k[-1] in ('4','8','16')]
 assert len(sub)==3
 for k,rs in sorted(sub,key=lambda x:int(x[0][-1])):
  a=int(k[-1]);t+=f'| {mv}% | {a}/{4*a} | {fmt(stat(rs,"core_ms"))} | {fmt(stat(rs,"end_to_end_ms"))} | {fmt(stat(rs,"index_ms"))} | {stat(rs,"reindexed")[0]:.1f} | {stat(rs,"bucket_adds")[0]:.1f}/{stat(rs,"bucket_removes")[0]:.1f} | {stat(rs,"bucket_count")[0]:.1f} |\n'
t+='\n## 专项混合轨迹（边界+瞬移+Boss）\n\n| 算法 | 细格 | Core | E2E | Index | max Large |\n|---|---|---|---|---|---|\n'
for k,rs in sorted([(k,rs) for k,rs in groups.items() if k[0]=='special'],key=lambda item:stat(item[1],'end_to_end_ms')[0]):
 t+=f'| {k[4]} | {k[-1]} | {fmt(stat(rs,"core_ms"))} | {fmt(stat(rs,"end_to_end_ms"))} | {fmt(stat(rs,"index_ms"))} | {max(int(x["large"]) for x in rs) if k[-1]!="NA" else "NA"} |\n'
p.joinpath('IndependentReview-Wangcai.md').write_text(t)

# Verify separately produced consolidated CSV, including all 42 pooled main conditions.
consolidated=list(csv.DictReader(p.joinpath('MetricSummary.csv').open()))
assert len(consolidated)==5856
seen_consolidated=set()
for q in consolidated:
 key=(q['scope'],q['repeat'],q['scenario'],q['movers_percent'],q['death_on'],q['algorithm'],q['fine_cell'],q['metric'])
 assert key not in seen_consolidated;seen_consolidated.add(key)
 selected=[]
 for k,rs in groups.items():
  if k[0]==q['scenario'] and k[2:]==(int(q['movers_percent']),int(q['death_on']),q['algorithm'],q['fine_cell']) and (q['scope']=='aggregate' or k[1]==int(q['repeat'])):
   selected+=rs
 assert selected and (q['scope']=='aggregate' and len(selected)==180 or q['scope']=='repeat' and len(selected)==60)
 vals=[(float(x[q['metric']]),int(x['repeat']),int(x['tick'])) for x in selected if x[q['metric']]!='NA']
 n=len(vals);assert int(q['samples'])==n
 if not n:
  assert all(q[k]=='NA' for k in ('mean','p95','p99','min','max','top5','bottom5'));continue
 ordered=sorted(x[0] for x in vals)
 assert all(eq(float(q[k]),v) for k,v in zip(('mean','p95','p99','min','max'),(statistics.fmean(ordered),ordered[math.ceil(.95*n)-1],ordered[math.ceil(.99*n)-1],ordered[0],ordered[-1])))
 values={(r,t):v for v,r,t in vals}
 for field,expected in (('top5',ordered[::-1][:5]),('bottom5',ordered[:5])):
  parsed=[]
  for item in q[field].split(';'):
   m=re.fullmatch(r'(.+)@r(\d+):t(\d+)',item);assert m
   val,rep,tick=m.groups();val=float(val);rep=int(rep);tick=int(tick)
   assert (rep,tick) in values and eq(val,values[(rep,tick)])
   parsed.append((val,rep,tick))
  assert len(parsed)==len(expected) and len({(r,t) for v,r,t in parsed})==len(parsed) and all(eq(x[0],v) for x,v in zip(parsed,expected))
print('PASS consolidated',len(consolidated))
with p.joinpath('IndependentReview-Wangcai.md').open('a') as f:
 f.write('\n## 合并统计复核\n5856条 MetricSummary（4512逐重复、1344主180帧合并）均独立复算，计数、mean/min/max/P95/P99、Top/Bottom数值及对应repeat/tick均一致。内部统计中有6项同值（CSV舍入）极值排序差异，不影响数值与帧对应。\n')
 for name in ('MetricSummary.csv','IncrementalPerformanceReport.md','Evidence-SHA256.txt'):
  f.write(f'- {name}: {hashlib.sha256(p.joinpath(name).read_bytes()).hexdigest()}\n')
 f.write('\n## 主测试每重复 E2E均值（ms，体现时间段负载波动）\n\n| 死生 | 移动率 | 算法 | repeat0 | repeat1 | repeat2 |\n|---|---:|---|---:|---:|---:|\n')
 for d in (0,1):
  for mv in (0,10,100):
   for alg in sorted({k[4] for k in groups if k[0]=='main'}):
    cell='8' if alg.startswith('Incremental') else 'NA'
    vals=[stat(groups[('main',r,mv,d,alg,cell)],'end_to_end_ms')[0] for r in range(3)]
    f.write(f'| {d} | {mv}% | {alg} | {vals[0]:.3f} | {vals[1]:.3f} | {vals[2]:.3f} |\n')

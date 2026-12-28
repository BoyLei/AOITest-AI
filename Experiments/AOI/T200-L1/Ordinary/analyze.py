import csv,json,statistics as st,math,hashlib,zipfile
from pathlib import Path
d=Path(__file__).resolve().parent;raw=d/'raw';official=d.parent/'results/raw';out=d/'report';out.mkdir(exist_ok=False)
def sha(p):return hashlib.sha256(p.read_bytes()).hexdigest()
def rd(p):return list(csv.DictReader(p.open()))
def stats(s):return dict(mean=st.mean(s),p95=sorted(s)[math.ceil(len(s)*.95)-1],p99=sorted(s)[math.ceil(len(s)*.99)-1])
def geth(rows,keys):return {k:(None if rows[0][k]=='NA' else stats([float(x[k]) for x in rows]))for k in keys}
def rows(pat,root):return [x for pp in sorted(root.glob(pat)) for x in rd(pp)if int(x['tick'])%12]
keys='full_ms begin_ms samples_ms flush_ms command_ms seal_ms query_ms alloc_bytes samples commands main_reads remote_reads main_calls remote_calls main_class remote_class TotalSpatialReindexes TotalActualBodyWrites TotalSampleBoxes TotalCenterWrites TotalT200BodyQueues TotalT200Due TotalT200Skips body_dirty TotalKeys TotalT200MemberChecks main_bucket_visits remote_bucket_visits'.split()
rowsums={};pairs={};rawpairs={};pt={}
for r in (0,10,100):
 for a in ['R2','N','L','G','GL']:
  rr=rows(f'timed-*-{r}-r*-{a}.csv',official);assert len(rr)==880;rowsums[f'official/{r}/{a}']=geth(rr,keys)
 for off,on in [('R2','N'),('N','L'),('N','G'),('N','GL')]:
  deltas={k:[]for k in keys[:8]};jit=[]
  for s in (0,1):
   by={}
   for i in (0,1):
    vals=[]
    for a in (off,on):
     z=geth(rows(f'timed-s{s}-{r}-r{i}-{a}.csv',official),keys[:8]);vals.append(z);by[a,i]=z
    for k in deltas:deltas[k].append([vals[1][k][m]-vals[0][k][m]for m in ('mean','p95')])
   for a in (off,on):jit.append(abs(by[a,0]['full_ms']['mean']-by[a,1]['full_ms']['mean']))
  rawpairs[f'{r}/{off}-{on}']=dict(absolute_ms_deltas=deltas,median_between_repeats_ms=st.median(jit))
 for ctrl,test in [(('C-N','D-N')),(('C-N','S-N')),(('C-G','E-G')),(('C-G','Q-G')),(('C-L','W-L'))]:
  if not list(raw.glob(f'timed-*-{r}-{test}-*.csv')):continue
  means={};ds={k:[]for k in keys[:8]};jitter=[]
  for x in (ctrl,test):
   rr=rows(f'timed-*-{r}-{x}-*.csv',raw);assert len(rr)==880;rowsums[f'diag/{r}/{x}']=geth(rr,keys)
   for s in (0,1):
    for i in (0,1):means[x,s,i]=geth(rows(f'timed-{s}-{r}-{x}-{i}.csv',raw),keys[:8])
    jitter.append(abs(means[x,s,0]['full_ms']['mean']-means[x,s,1]['full_ms']['mean']))
  for k in ds:
   for s in (0,1):
    for i in (0,1):ds[k].append([means[test,s,i][k][m]-means[ctrl,s,i][k][m]for m in ('mean','p95')])
  pairs[f'{r}/{ctrl}->{test}']=dict(delta_ms_by_seed_repeat=ds,median_repeated_arm_full_noise_abs_ms=st.median(jitter))
for arm in ('N','L'):
 rr=[q for p in raw.glob(f'audit-*-100-P-{arm}-a.csv.phases')for q in rd(p)if int(q['tick'])%12];assert len(rr)==440
 sums={}
 for k in ('pre','flushpresent','dirtytail','mark','copy','link','empty'):
  n=sum(int(x[k+'_n'])for x in rr);ticks=sum(int(x[k+'_ticks'])for x in rr);sums[k]={'counts':n,'ns_per_call':ticks/n,'ms_per_ordinary_frame_clock':ticks/len(rr)/1e6}
 pt[arm]=sums
archive={'frozen_original_ordinary':rawpairs,'per_route_ratios_and_counts':rowsums,'paired_controls':pairs,'probe_tick_units':'Linux Stopwatch Frequency 1e9 (native monotonic); instrumented samples 1/64 must not sum with ordinary stage clocks or infer causality from differences.','probe':pt}
(out/'ordinary.json').write_text(json.dumps(archive,ensure_ascii=False,indent=2))
with (out/'summary.csv').open('w') as f:
 w=csv.writer(f);w.writerow(['dataset','ratio','arm','metric','mean','p95','p99'])
 for name,val in rowsums.items():
  for k,nums in val.items():
   if nums:w.writerow([*name.split('/'),k,*nums.values()])
collection=[(p,'raw/'+p.name)for p in sorted(raw.iterdir())]+[(p,p.name)for p in [*sorted(d.glob('*.diff')),*sorted(d.glob('*.build.log')),d/'prepare.py',d/'run.py',d/'analyze.py',d/'completed',d/'order.jsonl',out/'ordinary.json',out/'summary.csv']]
m=out/'SHA256SUMS';m.write_text(''.join(sha(p)+'  '+n+'\n'for p,n in collection));z=out/'Ordinary-Linux-L1-causal-diagnostics.zip'
with zipfile.ZipFile(z,'x',compression=zipfile.ZIP_DEFLATED)as f:
 for p,n in collection:f.write(p,n)
 f.write(m,m.name)
with zipfile.ZipFile(z)as f:assert f.testzip() is None and all(f.read(n)==p.read_bytes() for p,n in collection)
print('archive:',sha(z),sha(m),z.stat().st_size,len(collection))
for name,data in pairs.items():
 print(name,[(k,round(st.mean(x[0]for x in vs),4),[round(x[0],4) for x in vs])for k,vs in data['delta_ms_by_seed_repeat'].items()if k in ['full_ms','query_ms','flush_ms','samples_ms','alloc_bytes']], 'noise:', round(data['median_repeated_arm_full_noise_abs_ms'],3))
print('PROFILE',pt)


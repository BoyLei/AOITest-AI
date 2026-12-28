import csv,statistics as st,math
from pathlib import Path
p=Path(__file__).resolve().parent/'Output';q=lambda a:sorted(a)[math.ceil(.95*len(a))-1];stats=lambda a:(st.mean(a),q(a)); by={a:[] for a in 'ON'};pairs=[]
for seed in [0,1]:
 for pair in [0,1]:
  d={a:list(csv.DictReader(list(p.glob('K-'+str(seed)+'-'+str(j)+'-'+a+'.csv'))[0].open())) for j,a in enumerate(('ONNO' if seed==0 else 'NOON')) if j//2==pair}
  for a,rs in d.items():
   assert len(rs)==240;by[a]+=rs
  for a,b in zip(d['O'],d['N']):
   for k in ['tick','n','samples','command_count','trace','truth','main_truth','remote_truth','TotalActualBodyWrites','TotalPublishedFinalBodyCount']:assert a[k]==b[k],(k,a['tick'])
  pairdata=[stats([float(x['full_ms']) for x in d[a]]) for a in 'ON'];pairs.append([seed,pair]+[j for t in pairdata for j in t])
def wr(file,header,rows):
 with (p/file).open('w') as f:w=csv.writer(f);w.writerow(header);w.writerows(rows)
wr('paired.csv',['seed','pair','off_mean','off_p95','on_mean','on_p95'],pairs)
rows=[];work=[]
for a,rs in by.items():
 for ph,take in [('all',lambda x:1),('commit',lambda x:x%12==0),('ordinary',lambda x:x%12!=0)]:
  z=[x for x in rs if take(int(x['tick']))]
  for k in ['begin_ms','samples_ms','command_ms','flush_ms','seal_ms','query_ms','full_ms','bytes']:rows.append([a,ph,len(z),k,*stats([float(x[k]) for x in z])])
  for k in rs[0]:
   if k.startswith('Total') or k in ['samples','adds','removes','main_extra','remote_extra','main_truth','remote_truth']:work.append([a,ph,k,sum(int(x[k]) for x in z)])
wr('timing.csv',['arm','phase','frames','metric','mean','p95'],rows);wr('work.csv',['arm','phase','metric','sum'],work)
print('Unity formal pairs:',*pairs,sep='\n');print('all/commit/ordinary full_ms:',*[x for x in rows if x[3]=='full_ms'],sep='\n')
# Same committed input across reference platforms, but do not compare clock or expect identical counter implementation if Unity geometry rounds differently.
cloud=p.parent/'Source/performance/raw'
for f in p.glob('K-*.csv'):
 a=list(csv.DictReader(f.open()));b=list(csv.DictReader((cloud/f.name).open()))
 for x,y in zip(a,b):
  for k in ['tick','n','samples','command_count','trace','truth','main_truth','remote_truth']:assert x[k]==y[k],('cross-platform input/truth mismatch',f.name,k,x['tick'])
print('source / trace / published oracle cross-check complete (elapsed times separate).')

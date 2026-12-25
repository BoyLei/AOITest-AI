from pathlib import Path as P
import csv,math,statistics
def read(p):return list(csv.DictReader(p.open()))
def summary(name,a):
 print(name,len(a))
 for k in ['input','tickTime','ticks']:
  times=sorted(int(r[k])/10000 for r in a)
  print(k,round(statistics.mean(times),5),times[math.ceil(.95*len(a))-1],times[-1],times[0],sum(t>3 for t in times))
 row=max(a,key=lambda r:int(r['ticks']))
 print('peak',*[row[k] for k in ['tick','input','tickTime','ticks','check','jit100ns','gc','pause']])
 print('tick%',round(100*sum(int(r['tickTime']) for r in a)/sum(int(r['ticks']) for r in a),3),'jit gc pause alloc',*[sum(int(r[k]) for r in a) for k in ['jit100ns','gc','pause','alloc']])
for p in sorted(P('.').glob('17625*.csv')):
 a=read(p)
 for q in P('../X99').glob('17625timed?'+p.stem[-1]+'.csv'):
  b=read(q)
  assert len(a)==len(b)==41
  fields=[k for k in b[0] if k not in ('ticks','alloc','gc','pause')]
  assert all(r[k]==s[k] for r,s in zip(a,b) for k in fields),q
  print('match',q,len(fields))
 assert all(int(r['ticks'])==int(r['input'])+int(r['tickTime']) for r in a)
 a=a[1:]
 if p.stem.endswith('A'):
  summary('safe',[r for r in a if r['check']=='0'])
  summary('sync',[r for r in a if r['check']!='0'])
 else:summary('phased',a)

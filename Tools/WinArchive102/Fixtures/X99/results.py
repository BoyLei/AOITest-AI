import csv,statistics,hashlib,json,zipfile,math
from pathlib import Path as P
def stat(a):
 t=[int(i['ticks'])/10000 for i in a]
 m=a[t.index(max(t))]
 return [round(statistics.mean(t),5),round(sorted(t)[math.ceil(len(t)*.95)-1],5),max(t),m['tick'],m['check'],sum(i>3 for i in t),sum(int(i['alloc']) for i in a)/len(a),sum(int(i['gc']) for i in a)]
for mode in ('timed','timedmirror'):
 by={'A':[],'B':[]}
 ref=None
 for idx,arm in enumerate('ABBA'):
  p=P('../X99mirror' if mode=='timedmirror' else '.')/('17625'+mode+str(idx)+arm)
  l=p.with_suffix('.log').read_text().splitlines()
  assert l[0].endswith(',10000000')
  a=list(csv.DictReader(p.with_suffix('.csv').open()))[1:]
  assert len(a)==40 and all(int(r['pose'])+int(r['check'])==17625 and int(r['late'])==0 for r in a)
  keys=([(r['tick'],r['hash'],r['plans'],r['version'],r['events']) for r in a],[r for r in l if r.startswith('event,')])
  if ref==None:ref=keys
  assert ref==keys
  by[arm]+=a
  print(p,l[0],stat(a))
  if idx<2:
   print('work',{k:sum(int(i[k]) for i in a) for k in 'scheduled changed lost due check pose cert rebuild events'.split()},'setup',[sum(int(i.split(',')[j]) for i in l if i.startswith('work,')) for j in range(2,6)])
 print('events',ref[1])
 for arm,a in by.items():
  print(mode,arm,stat(a),'recheck',stat([i for i in a if int(i['check'])]))
  print('last',[(k,a[-1][k]) for k in 'version live lo hi minSeen maxSeen'.split()])
 for k in (0,2):
  x,y=[stat(by[b])[k] for b in 'AB']
  print(k,round((y/x-1)*100,2))

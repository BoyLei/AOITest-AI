import csv, collections
read=lambda p: list(csv.DictReader(open(p)))
k=lambda r:(int(r['repeat']),int(r['tick']))
case=lambda r:r['n']=='17689' and r['mode']=='2'
ref={k(r):r for r in read('ABBA/C-combined.csv') if case(r)}
base={k(r):r for r in read('ABBA/B-combined.csv') if case(r)}
raw=read('d0.csv')+read('d1.csv')
print('frames',len(raw),len(ref),len(base))
fields=[s for s in raw[0] if not any(txt in s for txt in ('_ms','_bytes')) or s=='window_ms']
assert len(raw)==len(ref)==len(base)==480
for r in raw:
 for f in fields:
  assert r[f]==ref[k(r)][f],(k(r),f,r[f],ref[k(r)][f])
print('matched fields',len(fields),len(fields)*len(raw))
agg=collections.defaultdict(lambda:[0]*12)
for i in range(2):
 lines=open(f'd{i}.txt').read().splitlines()
 for l in lines[:-1]:
  vals=list(map(int,l.split(','))); p,c=vals[:2]
  for idx,v in enumerate(vals[2:]): agg[p,c][idx]+=v
 freq=list(map(int,lines[-1].split(',')[1:]))
 print('freq',i,'affected',sum(freq[1:]),'4 or more',sum(freq[4:]), 'max',max(j for j,n in enumerate(freq) if n),'total',sum(j*n for j,n in enumerate(freq)))
for p in range(3):
 for key,col in enumerate(('reindexed','bucket_add','bucket_remove')):
  expected=sum(int(r[col]) for r in raw if int(r['tick'])%3==p)
  assert sum(agg[p,c][key] for c in range(8))==expected,(p,col,expected)
 for c in range(8):
  if agg[p,c][0]: print((p,c),agg[p,c])
 print('BASE sync/phase',p,[sum(int(r[col]) for r in base.values() if int(r['tick'])%3==p) for col in ('reindexed','bucket_add','bucket_remove')])

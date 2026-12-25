import csv,statistics as st,math,sys
from pathlib import Path
root=Path(sys.argv[1])
def rows(p):
 r=list(csv.DictReader(p.read_text().splitlines()[1:]))
 assert len(r)==40
 return r
for case in ['move','silent']:
 a,b=[rows(p) for p in sorted(root.glob(case+'-audit*.csv'))]
 for x,y in zip(a,b):
  assert x['tick']==y['tick'] and x['pose_grid_hash']==y['pose_grid_hash'] and x['ticket_hash']!=y['ticket_hash']
  assert x['active_tickets']==y['active_tickets']=='17625'
 print(case,'final version',a[-1]['version_after'],b[-1]['version_after'],'due',a[-1]['min_due'],b[-1]['min_due'])
 for h,ref in [(200,a),(500,b)]:
  runs=[rows(p) for p in sorted(root.glob(f'{case}-timed-*-{h}.csv'))]
  assert len(runs)==2
  for run in runs:
   for x,y in zip(run,ref):
    for key in list(x)[1:7]+list(x)[12:25]:assert x[key]==y[key],(key,x,y)
    assert not any(int(x[k]) for k in ('rejected','appointment_fail','observer_fail','publish_fail'))
  print(h,'recheck/due',*[sum(int(x[k]) for x in ref) for k in ['recheck','processed_due']])
  for label,cond in [('all',lambda x:True),('ordinary',lambda x:x['recheck']=='0'),('burst',lambda x:x['recheck']!='0')]:
   rr=[[x for x in run if cond(x)] for run in runs]
   t=sum(rr,[])
   def ms(t):return sorted(float(x['total_ms']) for x in t)
   m=ms(t)
   print(label,len(t),'mean/p95/max',*[round(v,5) for v in (st.mean(m),m[math.ceil(len(m)*.95)-1],max(m))],'B',round(st.mean(int(x['alloc_B']) for x in t)),'GC',sum(int(x['gc']) for x in t),'peak tick',max(t,key=lambda x:float(x['total_ms']))['tick'],'pair mean/max',[(round(st.mean(ms(r)),4),max(ms(r))) for r in rr])

from pathlib import Path
from datetime import datetime,timezone
import subprocess,os,time,csv,sys,platform
p=Path(__file__).resolve().parent;u='/Applications/Unity/Hub/Editor/2022.3.62f3c1/Unity.app/Contents/MacOS/Unity'
o=p/'Output';pr=p/'UnityProbe'; now=lambda:datetime.now(timezone.utc).isoformat()
small='--smoke' in sys.argv
sched=[(0,500,'smoke-'+x,x) for x in 'ON'] if small else [(seed,17689,'K-'+str(seed)+'-'+str(j)+'-'+a,a) for seed in [0,1] for j,a in enumerate('ONNO' if seed==0 else 'NOON')]
with (o/('smoke-order.csv' if small else 'order.csv')).open('x') as out:
 w=csv.writer(out);w.writerow('seed,count,name,arm,wallStart,wallSeconds,exit'.split(','))
 for seed,n,stem,a in sched:
  t=time.monotonic();stamp=now();ee=dict(os.environ,T200_OUTPUT=str(o),T200_STEM=stem,T200_N=str(n),T200_ARM=a,T200_SEED=str(seed))
  run=subprocess.run([u,'-batchmode','-nographics','-noUpm','-projectPath',str(pr),'-executeMethod','UnityT200.Run','-logFile',str(o/(stem+'.log'))],env=ee,timeout=360)
  new=round(time.monotonic()-t,3); w.writerow([seed,n,stem,a,stamp,new,run.returncode]);out.flush();print(stem,run.returncode,new,flush=True)
  if run.returncode or not (o/(stem+'.ok')).is_file():print((o/(stem+'.log')).read_text(errors='ignore')[-4200:]);sys.exit(3)
  rows=list(csv.DictReader((o/(stem+'.csv')).open()));assert len(rows)==240

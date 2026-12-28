"""Report readers only: all inputs synthetic; no product execution, no benchmark."""
import ast,csv,io,sys,copy
from pathlib import Path
import run as p
from tempfile import TemporaryDirectory
def require(v): 
 if not v:raise RuntimeError("validator self-check failed")
def no(fn):
 try:fn()
 except (ValueError,FileNotFoundError,KeyError):return
 raise RuntimeError("negative control unexpectedly accepted")
def fixture():
 result=[]
 for i in range(60,300):
  v={k:'0'for k in p.counts+p.metrics+['alloc_bytes','gc0','gc1','gc2']};v.update(arm='N',kind='audit',n='17689',seed='0',ratio='100',tick=str(i),movers='17689',samples='17689',commands='17689'if i%12==0 else'0',input=f'{i//12:016X}',body='1'*16,observer='2'*16,events='3'*16,checked_entities='17689',rss='1',heap_live='1',samples_ms='1.0',full_ms='1.0',TotalT200NominalCoveredMembers='1',TotalT200RectangleProofPasses='1');result.append(v)
 return result
def main():
 with TemporaryDirectory()as temp:
  path=Path(temp)/'x.csv';bas=fixture()
  def runrows(data):
   with path.open('w')as f:
    w=csv.DictWriter(f,fieldnames=bas[0].keys());w.writeheader();w.writerows(data)
   return p.rows(path,'N',0,100,'audit')
  okrows=runrows(bas);require(len(okrows)==240)
  no(lambda:runrows([]));no(lambda:runrows(bas[:-1]));no(lambda:runrows(bas[::-1]));no(lambda:p.parity([],[],['body']));no(lambda:p.parity(okrows[:1],[],['body']))
  for field,value in [('samples_ms','NaN'),('full_ms','9.0'),('checked_entities','0'),('observer','NA'),('samples','0'),('TotalCenterWrites','1'),('main_class','1')]:
   v=[dict(x)for x in bas];v[3][field]=value;no(lambda:runrows(v))
  v=[dict(x)for x in bas]
  for x in v:x['input']='0'*16
  no(lambda:runrows(v))
  v=[dict(x)for x in okrows];v[9]['body']='4'*16;no(lambda:p.parity(okrows,v,['body']))
  no(lambda:p.safe(Path(temp),'../x.csv'))
 print("Synthetic CSV validator: valid + 15 negative controls; candidate not run")
if __name__=='__main__':main()

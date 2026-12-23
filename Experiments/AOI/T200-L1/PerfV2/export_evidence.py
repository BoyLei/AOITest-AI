"""Collect only functional evidence (no code, bins, tokens or project files) from a Mac campaign; no products launched."""
import argparse,zipfile,platform,subprocess,sys
from pathlib import Path
from gate import gate_evidence,check,hx,PACKS,ARMS,manifest,exactpath,FUNCTION_SHA
def names():
 yield 'campaign.json'
 for pack in PACKS:
  yield pack+'.pass.json';yield pack+'/artifact.json'
  for arm in ARMS:
   for t in ('.tsv','.jsonl','.err'):yield pack+'/'+arm+t
  for v in (['R','candidate','RED']if pack=='lifecycle'else ['R','candidate']):
   for f in ('build.err','build.log'):yield pack+'/'+v+'/'+f
  if pack=='lifecycle':
   for i in range(3):
    for ext in ('.err','.jsonl','.log'):yield pack+'/red'+str(i)+ext
def main():
 ap=argparse.ArgumentParser()
 for n in ('results','bundle','output'):ap.add_argument('--'+n,type=lambda s:Path(s).resolve(),required=True)
 for n in ('function-sha','campaign'):ap.add_argument('--'+n,required=True)
 a=ap.parse_args();check(platform.system()=='Darwin' and not a.output.exists(),'use Mac on original evidence; choose new zip')
 check(a.function_sha==FUNCTION_SHA,'incorrect independent functional suite')
 frozen=manifest(a.bundle,a.bundle/'MANIFEST.sha256',a.function_sha)
 gate_evidence(a.results,a.campaign,a.function_sha)
 subprocess.run([sys.executable,'-I','-B',str(frozen['run.py']),'verify','--suite-sha',a.function_sha,'--results',str(a.results)],check=True)
 with zipfile.ZipFile(a.output,'x',compression=zipfile.ZIP_DEFLATED,compresslevel=5)as z:
  for n in names():z.write(exactpath(a.results,n),n)
 print('Send archive over approved private channel, report SHA and campaign separately:',hx(a.output),a.campaign)
if __name__=='__main__':main()

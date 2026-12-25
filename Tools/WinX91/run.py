from pathlib import Path
import sys, subprocess, shutil, hashlib, os
def sha(p):return hashlib.sha256(p.read_bytes()).hexdigest()
if len(sys.argv)!=5 or sys.argv[1]!='--isolated-all-far':sys.exit("Usage: run.py --isolated-all-far DOTNET_ROOT RELEASE_DLL_DIR NEW_OUTPUT_DIR")
root,src,out=[Path(x).resolve() for x in sys.argv[2:]]
program=Path(__file__).with_name("Program.cs").resolve()
assert sha(program)=='2e9448403f180a2716da575477d67747c2e9841e8fac8fd660ffc0505661fdf7'
out.mkdir(exist_ok=False)
exe=root/'dotnet.exe'
refs=list((root/'packs/Microsoft.NETCore.App.Ref/10.0.0/ref/net10.0').glob('*.dll'))
dll=list(src.glob('WorldSpatial.*.dll'))
assert len(dll)==22 and refs
for p in dll:shutil.copyfile(p,out/p.name)
(out/'Cold.runtimeconfig.json').write_text('{"runtimeOptions":{"tfm":"net10.0","framework":{"name":"Microsoft.NETCore.App","version":"10.0.0"}}}')
subprocess.run([exe,root/'sdk/10.0.100/Roslyn/bincore/csc.dll','/nologo','/optimize+','/target:exe','/out:Cold.dll',*['/r:'+str(p) for p in refs+dll],program],cwd=out,check=True)
for mode,arms in [('timed',[200,500,500,200]),('audit',[200,500]),('negative',[200,500])]:
 for case in (['move','silent'] if mode!='negative' else ['camera']):
  for i,h in enumerate(arms):
   name=f'{case}-{mode}-{i}-{h}'
   with (out/(name+'.csv')).open('wb') as f,(out/(name+'.log')).open('wb') as g:
    p=subprocess.Popen([exe,'Cold.dll',str(h),'17625',case,mode],cwd=out,stdout=f,stderr=g)
    print(name,p.pid,flush=True)
    if p.wait():sys.exit(name+' failed')
   if mode!='negative':
    lines=(out/(name+'.log')).read_text().splitlines()
    assert len(lines)==21
    for line in lines:
     tag,module,ctx,mvid,digest,path=line.split(',',5)
     assert tag=='BIND' and ctx=='Default' and Path(path)==out/(module+'.dll') and sha(src/(module+'.dll'))==digest
print('PASS')
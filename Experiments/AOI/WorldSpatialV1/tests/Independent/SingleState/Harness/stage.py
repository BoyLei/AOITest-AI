"""Serial functional build or replay. Run with: python stage.py ROOT STAGE ARM NAME --dotnet DOTNET.
No benchmark or timing driver is launched. ROOT has clean A/, isolated C/, Evidence/.
Stage is build, run or inputs. ARM is A, C-default, C-legacy, C-direct, ProbeC or ProbeBase.
NAME = A03, A23, A24, Original, Checks, Geometry, Motion, Fixture, T367Trace. Long-running outputs
stay outside source. Original requires the reviewed T367Original/Program.cs. Logs are never overwritten.
"""
import argparse
import hashlib
import json
import os
from pathlib import Path
import subprocess
import sys

def sha(path):
    return hashlib.sha256(path.read_bytes()).hexdigest()

def save(path,value):
    with path.open('x',encoding='utf8',newline='\n') as f:
        json.dump(value,f,ensure_ascii=False,sort_keys=True,indent=2)
        f.write('\n')

def main():
    par=argparse.ArgumentParser(description=__doc__)
    par.add_argument('root',type=Path)
    par.add_argument('stage',choices=['build','run','inputs'])
    par.add_argument('arm',choices=['A','C-default','C-legacy','C-direct','ProbeC','ProbeBase'])
    par.add_argument('name',choices=['A03','A23','A24','Original','Checks','Geometry','Motion','Fixture','T367Trace'])
    par.add_argument('--dotnet',required=True,type=Path)
    par.add_argument('--profile',choices=['release','c2','compat'],default='release')
    par.add_argument('--tag',default='v1')
    par.add_argument('--group',default='')
    opt=par.parse_args()
    assert opt.tag.replace('-','').replace('_','').isalnum()
    root=opt.root.resolve()
    dn=opt.dotnet.resolve(strict=True)
    org=opt.arm in ('A','ProbeBase')
    probe=opt.arm in ('ProbeC','ProbeBase')
    source=opt.arm if probe else 'A' if org else 'C'
    aoi='Experiments/AOI/WorldSpatialV1'
    tests=root/'C'/aoi/'tests/Independent/SingleState'
    live=root/source/aoi
    name=opt.name
    if name=='T367Trace' and (not probe or opt.profile!='release'):
        raise ValueError('isolated release probes only')
    project={'A03':'MovementInput/WorldSpatial.A03.csproj','A23':'Integration/Deadline/WorldSpatial.A23.csproj',
             'A24':'Integration/PublicFacade/WorldSpatial.A24.csproj'}
    if name in project:
        pr=live/project[name]
    else:
        pr=tests/('Harness' if name in ['Checks','Original'] else name)/(name+'.csproj')
    assert pr.is_file(),pr
    profile=source+'-'+opt.profile
    artifacts=root/'Artifacts'/'single-direct'/profile
    if opt.stage=='build':
        out=root/'Evidence'/'build'/profile/name/opt.tag
    else:
        out=root/'Evidence'/opt.stage/opt.arm/opt.profile/name/opt.tag
    out.mkdir(parents=True,exist_ok=False)
    marker=out/'invocation.json'
    env=dict(os.environ,DOTNET_CLI_TELEMETRY_OPTOUT='1',DOTNET_NOLOGO='1',DOTNET_CLI_HOME=str(root/'cli'),
             DOTNET_PROCESSOR_COUNT='2',DOTNET_CLI_WORKLOAD_UPDATE_NOTIFY_DISABLE='true')
    dll=artifacts/'bin'/pr.stem/'release'/(pr.stem+'.dll')
    sourcefiles={str(f.relative_to(tests)):sha(f) for f in sorted(tests.rglob('*')) if f.is_file() and
                 not {'obj','bin'}.intersection(f.relative_to(tests).parts) and f.suffix in {'.cs','.csproj','.targets','.jsonl','.py'}}
    if opt.stage=='build':
        argv=[str(dn),'build',str(pr),'-c','Release','--nologo','--verbosity','quiet','--artifacts-path',str(artifacts),
              '-m:1','-nr:false','-p:NuGetAudit=false','-p:BuildInParallel=false','-p:UseSharedCompilation=false',
              '-p:AoiRoot='+str(live),'-p:Candidate='+str(not org).lower(),'-p:ProbeBuild='+str(probe).lower()]
        if name=='Original':
            orig=root/'Evidence/T367Original/Program.cs'
            assert sha(orig)=='7f128d23692dd6316c54cb8d155f293c0d89025bf384ec0350fb6ac77a13cedb'
            argv+=['-p:OriginalSource='+str(orig)]
        if opt.profile=='c2':
            argv+=['-p:DefineConstants=C2_ATOMIC_TEST%3BC2_STATIC_TEST']
        elif opt.profile=='compat':
            argv+=['-p:DisableImplicitFrameworkDefines=true']
    else:
        assert name not in project and dll.is_file(),dll
        if name=='Original':
            assert opt.stage=='run' and opt.arm=='A'
            argv=[str(dn),str(dll)]
        else:
            arm='inputs' if opt.stage=='inputs' else {'ProbeC':'C-direct','ProbeBase':'A'}.get(opt.arm,opt.arm)
            argv=[str(dn),str(dll),arm,str(out)]
            if opt.group:
                argv+=[opt.group]
        env['SINGLE_STATE_BINDINGS']=str(out/'modules.json')
    save(marker,dict(command=argv,root=str(root),inputFiles=sourcefiles,sdk=subprocess.check_output([str(dn),'--version'],env=env,text=True).strip()))
    with (out/'stdout.txt').open('xb') as stdout,(out/'stderr.txt').open('xb') as stderr:
        proc=subprocess.Popen(argv,stdout=stdout,stderr=stderr,env=env,cwd=root)
        rc=proc.wait()
    log=(out/'stdout.txt').read_text('utf-8',errors='replace')
    err=(out/'stderr.txt').read_text('utf-8',errors='replace')
    record=dict(code=rc,pid=proc.pid,assembly=str(dll),dllSha256=sha(dll) if dll.exists() else None,
                outputs={str(f.relative_to(out)):sha(f) for f in sorted(out.rglob('*')) if f.is_file()})
    if opt.stage!='build':
        assert (out/'modules.json').is_file() or rc, 'Missing binding evidence'
    save(out/'exit.json',record)
    print(out.relative_to(root),rc,record['dllSha256'])
    if name=='Original' and opt.stage=='run':
        original=(root/'Evidence/T367Original/raw.txt').read_text('utf8').strip().splitlines()
        results=tuple(line for line in log.splitlines() if line.startswith('RESULT '))
        known=tuple(line for line in original if line.startswith('RESULT '))
        print('Original controls:',results,'same outcomes',results==known,'identical lines',log.strip().splitlines()==original)
        assert len(results)==8 and results==known and rc==1 and sum(x.endswith(' MISS') for x in results)==4
    elif rc:
        print(log[:1900],err[:950])
    else:
        print(log[-420:])
    return rc
if __name__=='__main__':
    sys.exit(main())

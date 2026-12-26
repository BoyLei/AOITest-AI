"""Freeze or execute the reviewed cases via the normal serial stage runner. Never overwrites an evidence directory."""
from pathlib import Path
import argparse
import hashlib
import json
import os
import subprocess
import sys

def sha(path):
    return hashlib.sha256(path.read_bytes()).hexdigest()

def read(path):
    return json.loads(path.read_bytes())

def main():
    p=argparse.ArgumentParser(description=__doc__)
    p.add_argument('root',type=Path)
    p.add_argument('stage',choices=['inputs','run'])
    p.add_argument('arm',choices=['A','C-direct','C-legacy','C-default','ProbeBase','ProbeC'])
    p.add_argument('name',choices=['Checks'])
    p.add_argument('--tag',required=True)
    p.add_argument('--freeze')
    p.add_argument('--group')
    p.add_argument('--dotnet',type=Path,required=True)
    args=p.parse_args()
    root=args.root.resolve()
    if (root.parent/'exclusive.lock').exists():
        raise RuntimeError('Windows occupied')
    code=Path(__file__).resolve().parent
    source='C' if args.arm.startswith('C-') else args.arm
    canonical='C-direct' if source=='C' else source
    freeze=args.freeze or args.tag
    build=root/'Evidence'/'build'/(source+'-release')/'Checks'/freeze
    files={f.relative_to(code.parent).as_posix():sha(f) for f in
           [code/'Api.cs',code/'Checks.cs',code/'Dispatch.cs',code/'Faults.cs',code/'Checks.csproj',code/'Bindings.cs',
            code/'stage.py',code/'check_cases.py',code.parent/'Directory.Build.targets']}
    if not __debug__:
        raise RuntimeError("assertions required")
    if source in ('ProbeBase','ProbeC'):
        info=root/'Evidence'/('instrumented-'+source+'.json')
        probe=read(info)
        if probe['driver']!=sha(code/'probe.py'):
            raise ValueError('probe source changed')
        for parent,manifest in [(source,'output'),('A' if source=='ProbeBase' else 'C','source')]:
            for path,value in probe[manifest].items():
                if sha(root/parent/path)!=value:
                    raise ValueError('stale instrumented source: '+path)
        for file in ["ProbeTests.cs","AdmissionTests.cs","ClosedWriteTests.cs","DispatchFaultTests.cs","probe.py"]:
            files['Harness/'+file]=sha(code/file)
        print('Probe source',sha(info),flush=True)
    built=read(build/'invocation.json')['inputFiles']
    for path,value in files.items():
        if built[str(Path(path))]!=value:
            raise ValueError('stale build for '+path)
    sig=hashlib.sha256(''.join(h+'  '+f+'\n' for f,h in sorted(files.items())).encode()).hexdigest()
    ev=read(build/'exit.json')
    dll=Path(ev['assembly'])
    assert ev['code']==0 and ev['dllSha256']==sha(dll)
    env=dict(os.environ,SINGLE_CHECK_SOURCE=sig,SINGLE_SESSION_BASE=str(1000000+os.getpid()*10000))
    argv=[sys.executable,'-B','-X','utf8',str(code/'stage.py'),str(root),args.stage,args.arm,
          'Checks','--dotnet',str(args.dotnet),'--tag',args.tag]
    if args.stage=='inputs':
        assert args.arm==canonical and not args.group and freeze==args.tag
    else:
        location=root/'Evidence/inputs'/canonical/'release/Checks'/freeze
        manifest=read(location/'exit.json')
        locked=location/'cases.jsonl'
        assert manifest['outputs']['cases.jsonl']==sha(locked) and manifest['dllSha256']==sha(dll)
        assert all(json.loads(line)['sourceHash']==sig for line in locked.read_text('utf8').splitlines())
        env['SINGLE_CHECK_CASES']=str(locked)
        if args.group:
            argv+=['--group',args.group]
    print('Checks source '+sig,flush=True)
    return subprocess.call(argv,env=env)
if __name__=='__main__':
    sys.exit(main())

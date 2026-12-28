#!/usr/bin/env python3
"""A00 tested-copy only. Requires reviewed Release SDK, frozen source and full suite. No NuGet dependencies or network."""
import argparse, hashlib, json, os, pathlib, platform, re, shutil, subprocess, sys, tempfile
P=pathlib.Path
H=lambda b:hashlib.sha256(b).hexdigest()
ROOTS=['Contracts/CONTRACT.md','Contracts/Ports/SpatialPrimitives.cs','Contracts/Public/IAoiWorld.cs','Contracts/Public/Values.cs','Contracts/WorldSpatial.Contracts.csproj']
FULL='58d270b4ffe2927981e1452e5db315ef279d6cf7f3419cf8da69dafa81689eaf'
FROZEN='9e6a4ba673b2a0cc25fcf8dca3bffd86584b3c8d92653f28e062b40d9dd05749'
def manifest(root,names):
    return ''.join(H((root/k).read_bytes())+'  '+k+'\n' for k in sorted(names)).encode()
def run():
    p=argparse.ArgumentParser()
    p.add_argument('--source',required=True,type=P,help='WorldSpatialV1 root with frozen Contracts/ and Probe/')
    p.add_argument('--lock',required=True,type=P,help='publisher-verified contracts and probe file list')
    p.add_argument('--lock-sha',required=True);p.add_argument('--suite-sha',required=True)
    p.add_argument('--output',required=True,type=P);p.add_argument('--dotnet',default='dotnet')
    a=p.parse_args();base=P(__file__).resolve().parent
    src=a.source.resolve();out=a.output.resolve();out.mkdir(parents=True,exist_ok=False)
    receipt={'status':'FAIL','scope':'A00 consumer, frozen pure conventions, finite script witness; NOT E03/E07 production','os':platform.system(),'arch':platform.machine(),'card':'A00','sdk':None,'contracts':FROZEN,'commands':[]}
    def persist(): (out/'receipt.json').write_text(json.dumps(receipt,indent=2,ensure_ascii=False)+'\n')
    def req(v,msg):
        if not v: raise ValueError(msg)
    def invoke(label,argv,cwd,env=None,success=True):
        r=subprocess.run(argv,cwd=cwd,capture_output=True,env=env,timeout=150)
        (out/(label+'.stdout')).write_bytes(r.stdout);(out/(label+'.stderr')).write_bytes(r.stderr)
        receipt['commands'].append({'label':label,'argv':list(map(str,argv)),'returncode':r.returncode,'stdout_sha':H(r.stdout),'stderr_sha':H(r.stderr)})
        if success: req(r.returncode==0,label+' exited '+str(r.returncode))
        return r
    persist()
    try:
        suite=manifest(base,['Program.cs','Consumer.csproj','run.py','README.md'])
        req(H(suite)==a.suite_sha and (base/'suite.sha256').read_bytes()==suite,'suite digest/contents mismatch')
        req(H(manifest(src,ROOTS))==FROZEN,'frozen contracts mismatch')
        lock=a.lock.read_bytes();req(H(lock)==a.lock_sha==FULL and (src/'Contracts/CANDIDATE.sha256').read_bytes()==lock,'candidate manifest mismatch')
        names=[]
        for l in lock.decode().splitlines():
            sha,part=l.split('  ',1);pp=P(part)
            req(re.fullmatch('[a-f0-9]{64}',sha) and str(pp)==part and not pp.is_absolute() and '..' not in pp.parts and pp.parts[0]=='Contracts' and part not in names,'unsafe/duplicate path')
            q=src/pp
            req(q.resolve().is_relative_to(src) and q.is_file() and not q.is_symlink() and H(q.read_bytes())==sha,'wrong frozen source '+part)
            names.append(part)
        req(len(names)==16 and set(ROOTS)<=set(names) and 'Contracts/Probe/ContractProbe.csproj' in names,'missing actual project/fixture')
        req(lock==manifest(src,names),'noncanonical lock')
        receipt.update(source_lock_sha=a.lock_sha,suite_sha=a.suite_sha)
        dot=shutil.which(a.dotnet);req(dot,'missing .NET SDK')
        with tempfile.TemporaryDirectory(prefix='c00-') as temp:
            work=P(temp);s=work/'tests/Independent/A00';s.mkdir(parents=True)
            for part in names:
                dest=work/part;dest.parent.mkdir(parents=True,exist_ok=True);shutil.copyfile(src/part,dest)
            for part in ('Program.cs','Consumer.csproj'): shutil.copyfile(base/part,s/part)
            (work/'global.json').write_text('{"sdk":{"version":"10.0.100","rollForward":"latestPatch","allowPrerelease":false}}')
            (work/'NuGet.Config').write_text('<configuration><packageSources><clear /></packageSources></configuration>')
            env=os.environ.copy();env.update(DOTNET_ROOT=str(P(dot).resolve().parent),MSBUILDDISABLENODEREUSE='1',DOTNET_PROCESSOR_COUNT='2',DOTNET_NOLOGO='1',DOTNET_CLI_TELEMETRY_OPTOUT='1',DOTNET_SKIP_FIRST_TIME_EXPERIENCE='1',DOTNET_CLI_HOME=str(work/'home'),NUGET_PACKAGES=str(work/'packages'),DOTNET_CLI_UI_LANGUAGE='en-US')
            receipt['sdk']=invoke('sdk',[dot,'--version'],work,env).stdout.decode().strip()
            req(re.fullmatch(r'10\.0\.1\d\d',receipt['sdk']),'unexpected SDK feature band')
            def build(label,proj,success=True):
                return invoke(label,[dot,'build',str(proj),'-c','Release','--nologo','--disable-build-servers','-m:1','-p:UseSharedCompilation=false','-p:NuGetAudit=false','-v:normal'],work,env,success)
            build('positive-compile',s/'Consumer.csproj')
            dll=s/'bin/Release/net10.0/Consumer.dll'
            pos=invoke('contract-script',[dot,str(dll)],work,env)
            rows=[json.loads(l) for l in pos.stdout.decode().splitlines() if l.startswith('{')]
            must={'api.borrowReachable','motion.runningSampleIsNotProof','pose.orientation','grid.negativeUnderflow','value.sumCollision','grid.closedNegative','time.earliest.4','id.hitFirst','id.rebornHandle','life.wrongWorld','life.staleNoMove','bulk.shortGuard','batch.copyStable','time.noVersionDrift','queue.noDoubleDue'}
            req(len(rows)==97 and len({r['id'] for r in rows})==len(rows) and must<={r['id'] for r in rows} and all(r['pass'] is True for r in rows) and b'C00_CONTRACT_ONLY;E03_E07_PRODUCT=NOT_TESTED' in pos.stdout,'incomplete positive witness')
            receipt['runtime_assertions']=len(rows)
            bads=[
                ('handle-type','static void Test(IAoiWorld w, ObserverHandle o) { _=w.Remove(o); }','CS1503'),
                ('readonly-write','static void Test(ObserverHandle o,long v,ReadOnlySpan<ZoneChange> b) { b[0]=default; }','CS8331'),
                ('borrow-escape','static Action Test(ReadOnlySpan<ZoneChange> b) { return () => Console.WriteLine(b.Length); }','CS9108'),
                ('missing-call','static void Test(IAoiWorld w) { _=w.FindByIdOrZero(42); }','CS1061')]
            nr=work/'neg';nr.mkdir();np=nr/'Red.csproj'
            np.write_text('<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup><ItemGroup><ProjectReference Include="../Contracts/WorldSpatial.Contracts.csproj" /></ItemGroup></Project>')
            for label,method,diagnostic in bads:
                (nr/'Wrong.cs').write_text('using System;using WorldSpatial.V1.Contracts;public static class Wrong {'+method+'}')
                r=build('red-'+label,np,False)
                req(r.returncode!=0 and re.search(rb'Wrong\.cs\([0-9,]+\): error '+diagnostic.encode(),r.stdout+r.stderr),'wrong compile-red cause: '+label)
            # A semantically wrong but still compilable isolated contract; challenge deterministic golden tests.
            prim=work/'Contracts/Ports/SpatialPrimitives.cs';before=prim.read_text()
            for label,old,new,firstred in [('grid','Math.Floor(quotient)','Math.Truncate(quotient)','grid.point.0'),('due','deadlineSubticks / subticksPerTick','(deadlineSubticks + subticksPerTick - 1) / subticksPerTick','time.earliest.1')]:
                req(before.count(old)==1,'unrecognized frozen math')
                prim.write_text(before.replace(old,new));build('red-'+label+'-build',s/'Consumer.csproj')
                fail=invoke('red-'+label,[dot,str(dll)],work,env,False)
                req(fail.returncode!=0 and any(row.get('pass') is False and row['id']==firstred for row in [json.loads(l) for l in fail.stdout.decode().splitlines() if l.startswith('{')]),'semantic mutant survived: '+label)
                prim.write_text(before)
            # Wrong-but-compiling fixture mutants must fail a live/old/read-only positive, not merely fail at build.
            fake=work/'Contracts/Probe/ScriptWorld.cs';plain=fake.read_text()
            for label,old,new,firstred in [('empty-id','return handle != default;','return false;','id.hitFirst'),('stale-generation','handle != default && handle == staged.Entity','handle != default && handle.Owner == staged.Entity.Owner && handle.Slot == staged.Entity.Slot','life.staleWrite')]:
                req(plain.count(old)==1,'unrecognized frozen fixture '+label)
                fake.write_text(plain.replace(old,new));build('red-'+label+'-build',s/'Consumer.csproj')
                res=invoke('red-'+label,[dot,str(dll)],work,env,False)
                req(res.returncode!=0 and any(row.get('pass') is False and row['id']==firstred for row in [json.loads(l) for l in res.stdout.decode().splitlines() if l.startswith('{')]),'fixture negative failed: '+label)
                fake.write_text(plain)
            receipt['negative_fixture']=2
            receipt['negative_compile']=len(bads);receipt['negative_math']=2
        receipt['status']='PASS_CONTRACT_ONLY'
    except Exception as e:
        receipt['reason']=str(e);persist();print(str(e),file=sys.stderr);return 1
    persist();print(json.dumps({k:receipt[k] for k in ('status','runtime_assertions','negative_compile','negative_math','negative_fixture','source_lock_sha','suite_sha','sdk')}));return 0
if __name__=='__main__': sys.exit(run())

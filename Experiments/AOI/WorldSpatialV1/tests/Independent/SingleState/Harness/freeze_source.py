"""Freeze a clean 4c AOI checkout and the reviewed original inputs. Usage: python freeze_source.py WORKSPACE [--candidate]. Standard library only. Never executes tests."""
import argparse
import hashlib
import json
import subprocess
from pathlib import Path

REV = '4c443b6769c65c562cf34c212f95857d6273c1e6'
TREE = '5675475c22bbc85c43fc635e783ffbce812d91d1'
PLAN = '0ec302047b2c81a82dd6958ceb0f83db72449705efef33168b1deddc05703db7'
CASES = 'e5d918de4672cc7c63487a7e138721bf82c3fa88d75feef9494571db22e4a40c'
AOI = 'Experiments/AOI/WorldSpatialV1/'
ALLOWED = {
    AOI+'MovementInput/MovementInputStore.cs',
    AOI+'Integration/Deadline/DeadlineAoiHost.cs',
    *(AOI+'Integration/PublicFacade/'+x+'.cs' for x in ('PublicAoiWorld','PublicFacadeBatch','PublicFacadeTypes')),
}
sha = lambda b: hashlib.sha256(b).hexdigest()

def git(directory, *args):
    return subprocess.check_output(['git', '-C', str(directory), *args])

def verify_files(a, c, candidate):
    head = git(a,'rev-parse','HEAD').decode().strip()
    tree = git(a,'rev-parse','HEAD^{tree}').decode().strip()
    assert (head,tree)==(REV,TREE)
    assert not git(a, 'status', '--porcelain', '--untracked-files=no')
    subprocess.check_call(['git','-C',str(c),'merge-base','--is-ancestor',REV,'HEAD'])
    index = git(a,'ls-tree','-rz',REV).split(b'\0')[:-1]
    manifest = []
    for row in index:
        meta, file_name = row.split(b'\t',1)
        mode, kind, blob = meta.decode().split()
        assert kind=='blob'
        path = file_name.decode()
        old = (a / path).read_bytes()
        obj = hashlib.sha1(b'blob '+str(len(old)).encode()+b'\0'+old).hexdigest()
        assert blob==obj, path
        new = (c / path).read_bytes()
        assert (old==new or (candidate and path in ALLOWED)),path
        manifest.append(dict(path=path, mode=mode, gitBlob=blob, bytes=len(old), sha256=sha(old), candidateSha256=sha(new)))
    changed = set(x['path'] for x in manifest if x['sha256']!=x['candidateSha256'])
    assert not changed or changed<=ALLOWED
    for name in git(c,'diff','--name-only','-z',REV).split(b'\0'):
        if name:
            path = name.decode()
            assert path in ALLOWED or path.startswith(AOI+'tests/Independent/SingleState/'),path
    return manifest,sorted(changed)

def main():
    p = argparse.ArgumentParser(description=__doc__)
    p.add_argument('workspace',type=Path)
    p.add_argument('--candidate',action='store_true')
    args=p.parse_args()
    root=args.workspace.resolve()
    a,c,e = root/'A',root/'C',root/'Evidence'
    ms,delta=verify_files(a,c,args.candidate)
    cases=json.loads((e/'T1.2.seq3.json').read_bytes())
    assert len(cases)==18 and all(sha(b['markdown'].encode())==b['hash'] for b in cases)
    assert sha(''.join(b['hash']+'\n' for b in cases).encode())==CASES
    plan=(root/'spec.v2-plan2.json').read_bytes()
    assert sha(plan)=='49a6e27c4a4d2b9c90dd6fe81fae111740fe955b67512f119fbe18c3199e00e9'
    assert sha(json.dumps(json.loads(plan)['plan'],ensure_ascii=False,sort_keys=True,separators=(',',':')).encode())==PLAN
    checks=[
        (e/'T367Original/Program.cs','7f128d23692dd6316c54cb8d155f293c0d89025bf384ec0350fb6ac77a13cedb'),
        (e/'T367Original/raw.txt','d9d78674159050b52b46d59d7833ac8d6a416159dc2bac2f8ba63aaf90f328bc'),
        (root.parent/'X100/Move.cs','644d64de94557213bff3c14e2f016228413312c5941cd9261bd579e19a768812'),
        (root.parent/'CoordX100-4c/replay/Cross71.cs','b5e69c4fea2b465c15955102ae297a3854d54feb895b04ffb280abff569e8e5d'),
        (a/AOI/'Benchmarks/Cloud/BenchmarkFixture.cs','d2b1aa41724c8a93e033e938638d9909caa874a23ba269830857e7f4b64da38b'),
        (a/AOI/'Benchmarks/Cloud/A22Canon.cs','3fb708ea35170e7853bbc2e6cebc70c9c98e25a9ed366012555476722ee88f1e')]
    inputs={}
    for f,expected in checks:
        payload=f.read_bytes()
        assert sha(payload)==expected,(f,sha(payload),expected)
        inputs[f.name]=dict(sha256=expected,bytes=len(payload))
    met=dict(revision=REV,tree=TREE,plan=PLAN,cases=CASES,input=inputs,changed=delta,tracked=len(ms))
    j=e/('F01.candidate.json' if args.candidate else 'F01.baseline.json')
    b=(json.dumps(dict(**met,files=ms),separators=(',',':'),ensure_ascii=False)+'\n').encode()
    if j.exists() and j.read_bytes()!=b:
        j=j.with_name(j.stem+'.'+sha(b)[:16]+'.json')
    if not j.exists():
        with j.open('xb') as f:
            f.write(b)
    assert j.read_bytes()==b
    print(json.dumps(dict(**met,manifest=j.name,sha256=sha(b))))
if __name__=='__main__':
    main()

"""Build two independent, instrumented source copies. No hooks or generated code enter a product tree."""
import argparse
import hashlib
import json
from pathlib import Path
import subprocess
from xml.etree import ElementTree

BASE='4c443b6769c65c562cf34c212f95857d6273c1e6'
CHANGES={
    'DeadlineAoiHost.cs':'6a9608bb6944cd62bfff6958e0c5158b07df6f2b8fdc7c76fce501f22eda82a9',
    'PublicAoiWorld.cs':'ddc3518497186a8a564ad434b9a67dbecb4bcdbb27a1e5123c7e4b01e5bb4607',
    'PublicFacadeBatch.cs':'5980febaee84f277b3b84dfb2c85ed1e0d5264d2585b80297a2042040392563f',
    'PublicFacadeTypes.cs':'35d83b1124ede8a347b82877462ec4311e2b91dc8d4b45942ed2453f7bee47ac',
    'MovementInputStore.cs':'ad743e729dd9be0011cceaa766262195e9efc9ba494b913468422b2815d83831'}
HOOK='global::WorldSpatial.V1.Contracts.FaultProbe.'
HELPER="""namespace WorldSpatial.V1.Contracts;

/// <summary>隔离测试副本专用的同步观测及单点失效。未订阅时没有业务动作。</summary>
public static class FaultProbe
{
    public static System.Action<string>? OnHit { get; set; }
    public static string? Mutation { get; set; }

    public static void Hit(string label)
    {
        OnHit?.Invoke(label);
    }

    public static bool Mutate(string label)
    {
        if (Mutation != label)
        {
            return false;
        }
        Hit("mutant." + label);
        return true;
    }
}
"""

def sha(data):
    return hashlib.sha256(data).hexdigest()

def gather(project,files):
    project=project.resolve()
    if project in files:
        return
    files.add(project)
    for e in ElementTree.parse(project).iter():
        if e.tag=='ProjectReference':
            gather(project.parent/e.attrib['Include'],files)
        if e.tag=='Compile':
            items=list(project.parent.glob(e.attrib['Include']))
            assert items
            for f in items:
                files.add(f.resolve(strict=True))

def instrument(source,candidate):
    # Numbers are signed: negative immediately before, positive immediately after.
    edits={}
    marks=[]
    def put(name,line,body,label):
        path,content=source[name]
        text=content.decode('utf8')
        lines=text.splitlines()
        anchor=lines[abs(line)-1]
        assert anchor.strip(),(name,line)
        indent=' '*(len(anchor)-len(anchor.lstrip())+(4 if anchor.strip()=='{' else 0))
        edits.setdefault(name,[]).append((abs(line)-(line<0),indent+body))
        marks.append(dict(file=path,line=abs(line),side='after' if line>0 else 'before',label=label,anchor=anchor.strip()))
    def hit(name,n,label):
        put(name,n,HOOK+'Hit("'+label+'");',label)
    def either(name,a,c,label):
        hit(name,c if candidate else a,label)
    def entry(name,signature,label):
        lines=source[name][1].decode('utf8').splitlines()
        matches=[i for i,line in enumerate(lines) if signature in line]
        assert len(matches)==1,(name,signature,matches)
        opening=next(i for i in range(matches[0],matches[0]+10) if lines[i].strip()=='{')
        hit(name,opening+1,label)
    W='PublicAoiWorld.cs'
    H='DeadlineAoiHost.cs'
    B='PublicFacadeBatch.cs'
    M='MovementInputStore.cs'
    S='PublicFacadeStatic.cs'
    A='DeadlineAtomicCommit.cs'
    for name,sig,label in [
        ('EntityHandleStore.cs','public void Commit()','id.commit'),
        ('EntityHandleStore.cs','public void AbortPending()','id.abort'),
        (M,'public void BeginTransaction()','store.begin'),
        (M,'public void EndTransaction()','store.end'),
        (M,'public void Commit()','store.commit'),
        (M,'private void RecordPending(','store.maintenance'),
        (A,'private void BeginHostCommitScope()','host.begin'),
        (A,'private void InstallHostIdentity()','host.identity'),
        (A,'private void RollbackHostCommitScope()','host.rollback'),
        (H,'private WriteStatus SetPositionCore(','position.core'),
        (H,'private void OnMemberFlow(','flow.reduce'),
        (B,'private bool ValidateBatchGeometry(','batch.validate'),
        (B,'private bool ProcessDueItems(','due.process'),
        (B,'private bool PublishBatchState(','publication.start'),
        (B,'private bool SyncBatchObservers(','sync.start'),
        (W,'private void DispatchNewBatches()','dispatch.before'),
        (W,'public TickStatus Tick(','tick.entry'),
        (W,'public WriteStatus SetPosition(','legacy.queue'),
        (S,'private StaticCommitStatus BeginStaticDomain()','static.begin'),
        ('FatRegionBackend.cs','public FatRegionResult ApplyActual(','fat.apply'),
        ('DeadlineLayerPrecision.cs','private bool SyncRouterFromA08(','route.sync'),
        ('SpatialPublication.cs','private PublishStatus PublishDirect(','cell.publish'),
        ('SpatialPublication.cs','internal void BeginCommitScope()','cell.begin'),
        ('StaticObserverTransaction.cs','internal void Begin()','static.prepare'),
        ('ObserverSubscriptionRegistry.cs','public WriteStatus ApplyMemberChanges(','subscription.apply'),
        ('ObserverChangeDispatcher.cs','internal MemberDispatchStatus ApplyVersionCore(','observer.apply')]:
        entry(name,sig,label)
    either(M,403,458,'store.authority')
    if candidate:
        hit(M,465,'store.mirror')
    else:
        put(M,408,'if (transactionMode) { '+HOOK+'Hit("store.mirror"); }','store.mirror')
    for name,number,label in [
        ('EntityDueBook.cs',458,'due.consume'),('EntityDueBook.cs',956,'due.dispose'),
        ('EntityDueBook.cs',964,'wheel.clear'),('ObserverSubscriptionRegistry.cs',765,'reservation.released'),
        ('SpatialPublication.cs',237,'cell.working'),('SpatialPublication.cs',239,'cell.committed'),
        ('SpatialPublication.cs',241,'cell.history'),('SpatialPublication.cs',247,'cell.version'),
        ('StaticObserverTransaction.cs',121,'static.installing'),
        ('PublicFacadeStatic.cs',189,'static.borrowed'),('PublicFacadeStatic.cs',211,'static.released')]:
        hit(name,number,label)
    put('SafetyWindowBook.cs',554,HOOK+'Hit(exactPath ? "safety.exact" : "safety.other");','safety.path')
    if candidate:
        for name,number,label in [
            (W,284,'import.staged'),(W,292,'import.queued'),(W,314,'unload.staged'),(W,317,'unload.queued'),
            (W,369,'create.reserved'),(W,374,'create.capacity'),(W,382,'create.queued'),(W,388,'create.transform'),
            (W,-417,'remove.reserved'),(W,417,'remove.queued'),(W,418,'remove.transform'),
            (W,687,'observer.reserved'),(W,698,'observer.transferred'),(W,700,'observer.mapped'),(W,706,'observer.queued'),
            (W,1280,'position.added'),(W,1283,'position.queued'),(W,473,'position.marker'),
            (W,1297,'motion.added'),(W,1300,'motion.queued'),(W,1355,'validation.marker'),
            (W,1495,'rectangle.added'),(W,769,'observer.removing'),(W,771,'observer.removed'),
            (W,544,'orientation.mapped'),(W,584,'shape.mapped'),(W,649,'invalidate.mapped'),
            (W,917,'position.validated'),(W,-857,'position.ready'),(W,970,'static.installed'),(W,972,'static.collected'),
            (W,978,'static.finished'),(W,1787,'static.cancelled'),(W,1796,'static.discarded'),
            (W,-1549,'dispatch.dynamic'),(W,-1551,'dispatch.static'),(W,1574,'dynamic.borrowed'),
            (W,1608,'dynamic.released'),(W,1558,'dispatch.drained'),
            (W,-1746,'cleanup.before'),(W,1751,'cleanup.callbacks'),(W,-1760,'discard.local'),
            (W,-1767,'discard.registered'),(W,1771,'cleanup.reservations'),(W,1800,'cleanup.pending'),
            (W,-1809,'cleanup.host'),(W,1810,'cleanup.hostDone'),(W,-1820,'cleanup.last'),(W,1823,'cleanup.complete'),
            (H,919,'host.detached'),(H,926,'host.publicationDiscarded'),(H,930,'host.queues'),
            (H,940,'host.wheel'),(H,949,'host.complete'),(H,1200,'cell.staged'),
            (B,-360,'notice.before'),(B,360,'notice.publication'),(B,361,'notice.subscription'),(B,362,'notice.open'),
            (B,365,'clock.advanced'),(B,-375,'due.before'),(B,375,'due.drained'),(B,-380,'due.after'),
            (B,-387,'publication.done'),(B,-392,'sync.done'),(B,398,'flush.publication'),
            (B,399,'flush.subscription'),(B,400,'flush.dispatch')]:
            hit(name,number,label)
        put(H,-541,'if ('+HOOK+'Mutate("write-code")) { return WriteStatus.Conflict; }','write-code')
        put(W,-1721,'if ('+HOOK+'Mutate("no-lock")) { return; }','no-lock')
        put(H,939,'if ('+HOOK+'Mutate("repeat-dispose")) { dueBook.Dispose(); }','repeat-dispose')
        put(W,-853,'if ('+HOOK+'Mutate("old-generation")) { handles = new[] { handles[0] with { Generation = handles[0].Generation + 1 } }; }','old-generation')
    for name,operations in edits.items():
        path,raw=source[name]
        end='\r\n' if b'\r\n' in raw else '\n'
        lines=raw.decode('utf8').splitlines(keepends=True)
        for at,body in sorted(operations,reverse=True):
            lines.insert(at,body+end)
        source[name]=(path,''.join(lines).encode('utf8'))
    return marks

def copy(root,candidate):
    arm='ProbeC' if candidate else 'ProbeBase'
    live=root/('C' if candidate else 'A')
    target=root/arm
    aoi=Path('Experiments/AOI/WorldSpatialV1')
    files=set()
    gather(live/aoi/'Integration/PublicFacade/WorldSpatial.A24.csproj',files)
    assert len(files)==143
    tree=subprocess.check_output(['git','-C',str(live),'ls-tree','-rz',BASE]).split(b'\0')
    blobs={item.split(b'\t')[1].decode():item.split(b'\t')[0].split()[2].decode() for item in tree if item}
    source={}
    original={}
    for f in sorted(files):
        rel=f.relative_to(live).as_posix()
        raw=f.read_bytes()
        original[rel]=sha(raw)
        if candidate and f.name in CHANGES:
            assert sha(raw)==CHANGES[f.name],rel
        else:
            assert hashlib.sha1(b'blob '+str(len(raw)).encode()+b'\0'+raw).hexdigest()==blobs[rel],rel
        assert f.name not in source,f
        source[f.name]=rel,raw
    marks=instrument(source,candidate)
    source['FaultProbe.cs']=((aoi/'Contracts/Public/FaultProbe.cs').as_posix(),HELPER.encode('utf8'))
    outputs={}
    for rel,raw in source.values():
        path=target/rel
        assert path.resolve().is_relative_to(target)
        path.parent.mkdir(parents=True,exist_ok=True)
        if not path.exists():
            with path.open('xb') as w:
                w.write(raw)
        assert path.read_bytes()==raw,rel
        outputs[rel]=sha(raw)
    summary=dict(source=original,output=outputs,hooks=marks,base=BASE,driver=sha(Path(__file__).read_bytes()))
    info=root/'Evidence'/('instrumented-'+arm+'.json')
    data=json.dumps(summary,sort_keys=True,ensure_ascii=False,indent=2).encode('utf8')
    if not info.exists():
        with info.open('xb') as w:
            w.write(data)
    assert info.read_bytes()==data
    print(arm,len(marks),sha(data))

if __name__=='__main__':
    parser=argparse.ArgumentParser(description=__doc__)
    parser.add_argument('root',type=Path)
    opt=parser.parse_args()
    root=opt.root.resolve()
    if (root.parent/'exclusive.lock').exists():
        raise RuntimeError('Timing slot occupied')
    for direct in (True,False):
        copy(root,direct)

using System;
using System.Collections.Generic;
using System.Text.Json;
using WorldSpatial.V1.Contracts;
using WorldSpatial.V1.Storage.Handles;

namespace Independent.A01;

/// <summary>真实产品接口上的可撤故障注入；正常入口直接走候选程序集，不用假表代替。</summary>
internal sealed class Subject
{
    private readonly EntityHandleStore live;
    private readonly WorldSession owner;
    private readonly string fault;
    private readonly Dictionary<long, EntityHandle> first = new();
    private readonly List<EntityHandle> seen = new();
    public Subject(WorldSession owner, long cap, string fault)
    {
        this.owner = owner;
        this.fault = fault;
        live = new EntityHandleStore(owner, 1, cap);
    }
    public int Count => live.Count;
    public EntityHandle Create(long id, int row)
    {
        EntityHandle result = live.StageCreate(id, row);
        if (result == default) { return result; }
        seen.Add(result);
        if (fault == "retire-wrap" && id == 909 && first.TryGetValue(id, out EntityHandle retired)) { return retired; }
        first.TryAdd(id, result);
        return result;
    }
    public bool Remove(EntityHandle h) => live.StageRemove(h);
    public bool Remap(EntityHandle h, int row) => fault == "forget-remap" || live.StageRemap(h, row);
    public void Commit() => live.Commit();
    public void Abort() { if (fault == "abort-commits") { live.Commit(); } else { live.AbortPending(); } }
    public bool Lookup(long id, out EntityHandle h)
    {
        if (fault == "always-empty") { h = default; return false; }
        bool ok = live.TryFindById(id, out h);
        if (fault == "stale-lookup" && ok && first.TryGetValue(id, out EntityHandle old)) { h = old; }
        return ok;
    }
    public bool Read(EntityHandle h, out int row)
    {
        if (fault == "ignore-world") { h = h with { Owner = new WorldSession(owner.WorldId, h.Owner.SessionId) }; }
        if (fault == "ignore-session") { h = h with { Owner = new WorldSession(h.Owner.WorldId, owner.SessionId) }; }
        if (fault == "only-slot" || fault == "summed-pair")
        {
            foreach (EntityHandle local in seen)
            {
                bool match = fault == "only-slot" ? local.Slot == h.Slot : (long)local.Slot + local.Generation == (long)h.Slot + h.Generation;
                if (local.Owner == h.Owner && match && live.TryResolveCommitted(local, out row)) { return true; }
            }
        }
        return live.TryResolveCommitted(h, out row);
    }
    public bool Writable(EntityHandle h, out int row) => live.TryResolveWritable(h, out row);
}

/// <summary>独立消费者；金标为外部业务身份、行号及帧可见性；不复用产品分配策略。</summary>
internal static class Program
{
    private static int checks;
    private static int errors;
    private static string fault = "none";
    private static void Check<T>(string id, T expected, T actual)
    {
        bool ok = EqualityComparer<T>.Default.Equals(expected, actual);
        checks++;
        if (!ok) { errors++; }
        Console.WriteLine(JsonSerializer.Serialize(new { kind="assert", id, expected, actual, ok }));
    }
    private static void Scope(Subject s, EntityHandle handle, string name, int expectedRow)
    {
        bool resolved = s.Read(handle, out int row);
        Check(name+".present",true,resolved);
        if (resolved) { Check(name+".row",expectedRow,row); }
    }
    private static void Id(Subject s, long id, EntityHandle expected, string label)
    {
        bool ok = s.Lookup(id,out EntityHandle actual);
        Check(label + ".exists", expected != default, ok);
        Check(label + ".value", expected, actual);
    }
    public static int Main(string[] args)
    {
        if (args.Length != 1) { return 64; }
        fault = args[0];
        WorldSession w = new(501,17);
        Subject s = new(w,100,fault);
        EntityHandle a=s.Create(10,0), b=s.Create(20,1), c=s.Create(30,2);
        Check("created.distinct",true,a!=b&&a!=c&&b!=c&&a!=default&&b!=default&&c!=default);
        Check("precommit.count",0,s.Count);
        Id(s,10,default,"precommit.id");
        Check("precommit.writable",true,s.Writable(a,out int row0)&&row0==0);
        s.Commit();
        Id(s,10,a,"commit.a"); Id(s,20,b,"commit.b"); Id(s,30,c,"commit.c"); Id(s,999,default,"absent");
        Check("commit.count",3,s.Count);
        Scope(s,c,"tail.old",2);
        Check("remove.middle",true,s.Remove(b));
        Check("stage.remap",true,s.Remap(c,1));
        Scope(s,b,"beforePublish.oldMiddle",1); Scope(s,c,"beforePublish.oldTail",2);
        Check("writable.middle.gone",false,s.Writable(b,out _));
        s.Commit();
        Check("tail.newRow",true,s.Read(c,out int row1)&&row1==1);
        Id(s,30,c,"tail.lookup"); Id(s,20,default,"dead.lookup");
        Check("dead.read",false,s.Read(b,out _)); Check("dead.remove",false,s.Remove(b));
        Check("dead.remap",false,s.Remap(b,55)); Check("delete.count",2,s.Count);
        EntityHandle b2=s.Create(20,2); s.Commit();
        Check("reusedID.fresh",true,b2!=default && b2!=b); Id(s,20,b2,"reusedID.lookup");
        Check("stale.sample.reject",false,s.Read(b,out _));
        Check("stale.cancel.reject",false,s.Remove(b)); Scope(s,b2,"reusedID.survives",2);
        EntityHandle hwrong=b2 with { Generation=b2.Generation+100 };
        Check("forged.generation",false,s.Read(hwrong,out _));
        // Choose an impossible pair with the same sum; cannot be valid (negative slot).
        EntityHandle forged=b2 with { Slot=-1, Generation=(long)b2.Slot+b2.Generation+1 };
        Check("pair.not.sum",false,s.Read(forged,out _));
        Check("reject.default",false,s.Read(default,out _));
        Subject otherWorld=new(new WorldSession(502,17),100,fault), otherSession=new(new WorldSession(501,18),100,fault);
        EntityHandle foreign=otherWorld.Create(10,0), former=otherSession.Create(10,0);
        otherWorld.Commit(); otherSession.Commit();
        // Force equal local fields independent of free-list implementation, use owner's deliberately different origin.
        EntityHandle sameLocalForeign=a with { Owner=foreign.Owner }, sameLocalSession=a with { Owner=former.Owner };
        Check("scope.world",false,s.Read(sameLocalForeign,out _)); Check("scope.session",false,s.Read(sameLocalSession,out _));
        Id(otherWorld,10,foreign,"external.other"); Id(otherSession,10,former,"external.session"); Id(s,10,a,"external.original");
        Check("foreign.remap",false,s.Remap(sameLocalSession,70)); Check("foreign.remove",false,s.Remove(sameLocalForeign));
        EntityHandle transient=s.Create(99,3); s.Remove(a); s.Abort();
        Check("abort.count",3,s.Count); Scope(s,a,"abort.restored",0); Id(s,99,default,"abort.pending");
        EntityHandle replacement=s.Create(99,3); s.Commit();
        Check("abort.handle.never.reissued",true,transient!=replacement&&!s.Read(transient,out _));
        Subject tiny=new(w,1,fault); EntityHandle old=tiny.Create(909,0);tiny.Commit();tiny.Remove(old);tiny.Commit();
        EntityHandle newer=tiny.Create(909,0);tiny.Commit();
        Check("retire.no.alias",true,newer!=default && newer!=old && newer.Slot!=old.Slot&&!tiny.Read(old,out _));
        Scope(tiny,newer,"postRetire.new",0);
        Subject pair=new(w,2,fault); var oldHandles=new HashSet<EntityHandle>();
        for(int n=0;n<24;n++)
        {
            EntityHandle h=pair.Create(909+n,0);pair.Commit();
            bool unique=h!=default&&h.Generation>0&&h.Generation<=2&&oldHandles.Add(h);
            Check("exhaust.unique."+n,true,unique);
            Scope(pair,h,"exhaust.live."+n,0);
            pair.Remove(h);pair.Commit();
            foreach(EntityHandle stale in oldHandles) { if(pair.Read(stale,out _)) { Check("exhaust.stale."+n,false,true); break; } }
        }
        Console.WriteLine(JsonSerializer.Serialize(new { kind="result",suite="A01",fault,checks,errors }));
        return errors==0 ? 0:3;
    }
}

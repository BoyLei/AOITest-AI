using System;
using System.Collections.Generic;
using WorldSpatial.V1.Contracts;
using WorldSpatial.V1.Storage.Handles;

/// <summary>A01 开发侧回归；不是独立验收。</summary>
internal static class Program
{
    private static int asserts;

    /// <summary>运行边界与随机顺序事务后报告断言数。</summary>
    private static void Main()
    {
        Lifecycle();
        AbortRelocation();
        RemapAcrossGenerations();
        RemoveMiddleThenTail();
        Exhaustion();
        Replay(17689);
        Console.WriteLine($"A01 developer self-test PASS: {asserts} assertions; replaySeed=17689");
    }

    private static void Check(bool ok, string msg)
    {
        asserts++;
        if (!ok)
        {
            throw new InvalidOperationException(msg);
        }
    }

    private static void Lifecycle()
    {
        WorldSession w = new(7, 1);
        EntityHandleStore s = new(w, 0, 4);
        var a = s.StageCreate(41, 0);
        var b = s.StageCreate(42, 1);
        var c = s.StageCreate(43, 2);
        Check(s.Count == 0 && !s.TryResolveCommitted(a, out _) && s.TryResolveWritable(a, out var row) && row == 0, "pending");
        Check(!s.TryFindById(41, out var none) && none == default && s.StageCreate(41, 100) == default, "private pending map");
        s.Commit();
        Check(s.TryFindById(43, out var cc) && cc == c && s.Count == 3, "published");
        StageRelocation(s, b, c);
        s.Commit();
        Check(!s.StageRemap(b, 3), "reject remap after removal commit");
        CheckGone(s, b);
        Check(s.TryResolveWritable(c, out row) && row == 1, "tail writable after commit");
        Check(s.TryResolveCommitted(c, out row) && row == 1 && s.Count == 2 && !s.TryFindById(42, out _), "tail remap");
        var d = s.StageCreate(42, 2);
        Check(d.Slot == b.Slot && d.Generation > b.Generation && !s.StageRemove(b) && !s.TryResolveWritable(b, out _), "old slot");
        s.AbortPending();
        var d2 = s.StageCreate(42, 2);
        Check(d2 != d && !s.TryResolveWritable(d, out _) && s.TryResolveWritable(d2, out row) && row == 2, "abort leaked handle");
        s.Commit();
        Check(s.StageRemove(d2), "stage removal");
        var next = s.StageCreate(42, 2);
        Check(next != default && next != d2 && s.TryFindById(42, out var old) && old == d2 && !s.TryResolveWritable(d2, out _), "same batch rebirth");
        s.AbortPending();
        Check(s.TryFindById(42, out old) && old == d2 && !s.TryResolveWritable(next, out _), "abort rebirth");
        EntityHandleStore foreign = new(new WorldSession(8, 1));
        EntityHandleStore newSession = new(new WorldSession(7, 2));
        var f = foreign.StageCreate(41, 0);
        var e = newSession.StageCreate(41, 0);
        foreign.Commit();
        newSession.Commit();
        Check(f.Slot == a.Slot && f.Generation == a.Generation && e.Generation == a.Generation, "force alias");
        Check(!s.StageRemove(f) && !s.StageRemap(e, 5) && !newSession.TryResolveCommitted(a, out _) && !foreign.TryResolveWritable(a, out _), "bound owner");
        Check(s.StageCreate(99, -1) == default && !s.StageRemap(a, -1) && !s.StageRemove(new EntityHandle(w, -1, 3)), "invalid row/slot");
    }

    /// <summary>登记行供同批密集尾换定位，不能因此恢复旧柄的业务写权限。</summary>
    private static void StageRelocation(EntityHandleStore s, EntityHandle b, EntityHandle c)
    {
        Check(s.StageRemove(b), "remove middle");
        Check(s.StageRemap(c, 1), "move tail");
        Check(s.StageRemap(b, 3), "record removed middle");
        Check(!s.StageRemove(b), "reject duplicate removal");
        CheckRelocation(s, b, c);
    }

    private static void CheckRelocation(EntityHandleStore s, EntityHandle b, EntityHandle c)
    {
        Check(s.TryResolveRecordedRow(b, out int row) && row == 3, "middle recorded row");
        Check(s.TryResolveCommitted(b, out row) && row == 1, "middle committed row");
        Check(!s.TryResolveWritable(b, out row) && row == -1, "removed middle cannot write");
        Check(s.Count == 3 && s.TryFindById(42, out var old) && old == b, "published middle unchanged");
        Check(s.TryResolveRecordedRow(c, out row) && row == 1, "tail recorded row");
        Check(s.TryResolveCommitted(c, out row) && row == 2 && s.TryResolveWritable(c, out row) && row == 1, "two row views");
    }

    private static void CheckGone(EntityHandleStore s, EntityHandle handle)
    {
        Check(!s.TryResolveCommitted(handle, out int row) && row == -1, "dead committed row");
        Check(!s.TryResolveWritable(handle, out row) && row == -1, "dead writable row");
        Check(!s.TryResolveRecordedRow(handle, out row) && row == -1, "dead recorded row");
    }

    private static EntityHandleStore PublishThree(out EntityHandle a, out EntityHandle b, out EntityHandle c)
    {
        EntityHandleStore s = new(new WorldSession(7, 1), 0, 4);
        a = s.StageCreate(41, 0);
        b = s.StageCreate(42, 1);
        c = s.StageCreate(43, 2);
        s.Commit();
        Check(s.Count == 3 && s.TryFindById(42, out var found) && found == b, "three published");
        return s;
    }

    /// <summary>非法行或身份不能改变已受理的维护记录，撤批后恢复原来的行和写权限。</summary>
    private static void AbortRelocation()
    {
        EntityHandleStore s = PublishThree(out _, out var b, out var c);
        StageRelocation(s, b, c);
        Check(!s.StageRemap(b, -1), "reject negative history row");
        CheckRelocation(s, b, c);
        EntityHandle[] invalid =
        {
            default,
            new EntityHandle(new WorldSession(8, 1), b.Slot, b.Generation),
            new EntityHandle(new WorldSession(7, 2), b.Slot, b.Generation),
            new EntityHandle(b.Owner, b.Slot, b.Generation + 1)
        };
        foreach (EntityHandle handle in invalid)
        {
            Check(!s.StageRemap(handle, 4) && !s.TryResolveRecordedRow(handle, out _), "reject unregistered identity");
            CheckRelocation(s, b, c);
        }

        s.AbortPending();
        Check(s.Count == 3 && s.TryFindById(42, out var found) && found == b, "abort retains middle");
        Check(s.TryResolveRecordedRow(b, out int row) && row == 1 && s.TryResolveRecordedRow(c, out row) && row == 2, "abort restores records");
        Check(s.TryResolveCommitted(b, out row) && row == 1 && s.TryResolveCommitted(c, out row) && row == 2, "abort preserves publication");
        Check(s.TryResolveWritable(b, out row) && row == 1 && s.TryResolveWritable(c, out row) && row == 2, "abort restores writes");
    }

    /// <summary>旧代的行维护按完整句柄登记，同槽新代的工作行和发布行必须保持独立。</summary>
    private static void RemapAcrossGenerations()
    {
        EntityHandleStore s = PublishThree(out _, out var b, out _);
        Check(s.StageRemove(b), "remove before rebirth");
        EntityHandle next = s.StageCreate(42, 4);
        Check(next.Slot == b.Slot && next.Generation > b.Generation, "reuse slot with fresh generation");
        Check(s.StageRemap(b, 3) && s.TryResolveRecordedRow(b, out int row) && row == 3, "old generation record");
        Check(s.TryResolveCommitted(b, out row) && row == 1 && !s.TryResolveWritable(b, out row) && row == -1, "old generation read only");
        Check(s.TryFindById(42, out var found) && found == b && !s.TryResolveCommitted(next, out _), "new generation private");
        Check(s.TryResolveRecordedRow(next, out row) && row == 4 && s.TryResolveWritable(next, out row) && row == 4, "new generation untouched");
        s.Commit();
        Check(!s.StageRemap(b, 3), "reject retired generation");
        CheckGone(s, b);
        Check(s.Count == 3 && s.TryFindById(42, out found) && found == next && s.TryResolveCommitted(next, out row) && row == 4, "publish new generation");
        Check(s.TryResolveWritable(next, out row) && row == 4 && s.TryResolveRecordedRow(next, out row) && row == 4, "new generation retains row");
    }

    /// <summary>先删中行再删尾行时，尾柄已不可写，第二删仍须通过登记行找到换位后的尾柄。</summary>
    private static void RemoveMiddleThenTail()
    {
        EntityHandleStore s = PublishThree(out var a, out var b, out var c);
        Check(s.StageRemove(b) && s.StageRemove(c), "queue both removals");
        Check(!s.TryResolveWritable(b, out _) && !s.TryResolveWritable(c, out _), "both removals block writes");
        Check(s.TryResolveRecordedRow(b, out int middle) && middle == 1 && s.TryResolveRecordedRow(c, out int row) && row == 2, "rows before swap");
        Check(s.StageRemap(c, middle), "remap pending tail");
        Check(s.TryResolveRecordedRow(c, out row) && row == 1, "second removal uses moved row");
        Check(s.TryResolveCommitted(c, out row) && row == 2 && !s.TryResolveWritable(c, out _), "moved tail remains read only");
        s.Commit();
        CheckGone(s, b);
        CheckGone(s, c);
        Check(s.Count == 1 && s.TryFindById(41, out var found) && found == a && s.TryResolveCommitted(a, out row) && row == 0, "only first survives");
        Check(!s.TryFindById(42, out _) && !s.TryFindById(43, out _), "both deleted IDs gone");
    }

    private static void Exhaustion()
    {
        EntityHandleStore s = new(new WorldSession(2, 1), 1, 2);
        var h1 = s.StageCreate(300, 0);
        s.Commit();
        Check(s.StageRemove(h1), "remove1");
        var h2 = s.StageCreate(300, 0);
        Check(h2.Slot == h1.Slot && h2.Generation != h1.Generation, "same slot last gen");
        s.AbortPending();
        Check(!s.StageRemove(h2) && s.StageRemove(h1), "aborted generation burned");
        var h3 = s.StageCreate(300, 0);
        Check(h3.Slot != h1.Slot, "retired slot");
        s.Commit();
        Check(s.Count == 1 && s.TryFindById(300, out var found) && found == h3 && !s.StageRemove(h1) && !s.StageRemove(h2), "new binding after retire");
    }

    private static void Replay(int seed)
    {
        var rnd = new Random(seed);
        EntityHandleStore s = new(new WorldSession(3, 1), 0, 3);
        var committed = new Dictionary<long, (EntityHandle H, int Row)>();
        var issued = new HashSet<EntityHandle>();
        for (int batch = 0; batch < 500; batch++)
        {
            var pending = new Dictionary<long, (EntityHandle H, int Row)>(committed);
            for (int op = 0; op < 12; op++)
            {
                long key = rnd.Next(12);
                int row = rnd.Next(1024);
                bool live = pending.TryGetValue(key, out var a);
                switch (rnd.Next(3))
                {
                    case 0:
                        var h = s.StageCreate(key, row);
                        Check(live ? h == default : h != default && issued.Add(h), "duplicate/recycled tuple");
                        if (!live)
                        {
                            pending[key] = (h, row);
                        }
                        break;
                    case 1:
                        Check(s.StageRemove(a.H) == live, "remove");
                        pending.Remove(key);
                        break;
                    default:
                        Check(s.StageRemap(a.H, row) == live, "remap");
                        if (live)
                        {
                            pending[key] = (a.H, row);
                        }
                        break;
                }
                bool foundId = s.TryFindById(key, out var stable);
                Check(s.Count == committed.Count && foundId == committed.ContainsKey(key), "transaction visibility");
                if (committed.TryGetValue(key, out var prev))
                {
                    Check(stable == prev.H && s.TryResolveCommitted(stable, out var oldrow) && oldrow == prev.Row, "committed row/id");
                }
                if (pending.TryGetValue(key, out var cur))
                {
                    Check(s.TryResolveWritable(cur.H, out int newrow) && newrow == cur.Row, "effective row");
                }
            }
            if (rnd.Next(4) == 0)
            {
                s.AbortPending();
            }
            else
            {
                s.Commit();
                committed = pending;
            }
            foreach (var kv in committed)
            {
                Check(s.TryFindById(kv.Key, out var h) && h == kv.Value.H && s.TryResolveCommitted(h, out var x) && x == kv.Value.Row, "batch final identity");
            }
        }
    }
}

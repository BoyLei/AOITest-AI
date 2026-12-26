#if AOI_INTEREST_R2
using System;
using System.Collections.Generic;
using WorldSpatial.V1.Contracts;
using WorldSpatial.V1.Integration.Deadline;
using WorldSpatial.V1.ObserverSubscriptions;
using WorldSpatial.V1.Ports;

namespace WorldSpatial.V1.Integration.PublicFacade;

/// <summary>对象身份即本批唯一戳。撤批或重试不以相同的整数批号重新认领。</summary>
internal sealed class AuthorityPacket
{
    internal AuthorityFrame Frame;
    internal int Fresh;
    internal int Repeated;
    internal int Samples;
    internal int Confirmed;
}

internal sealed class AuthorityChannel
{
    internal AuthoritySource Key;
    internal long Sequence;
    internal long DirectoryVersion;
    internal int Removed;
    internal AuthorityPacket Packet;
    internal AuthorityProof Proof;
    internal readonly HashSet<EntityHandle> Members = new();
    internal readonly List<AuthorityEntry> Exits = new();
    internal int Live => Members.Count - Removed;
}

internal sealed class AuthorityEntry
{
    internal EntityHandle Entity;
    internal AuthorityChannel Channel;
    // 原身份库允许同批删后立即复用该槽。提交前旧代仍可读，撤销时按反序解开。
    internal AuthorityEntry Previous;
    internal Position AcceptedPoint;
    internal AuthorityPacket Seen;
    internal AuthorityPacket Written;
    internal bool Active = true;
    internal bool Born = true;
    internal bool Removing;
    internal bool Releasing;
    internal Position Initial;
    internal MotionPlan? LastPlan;
    internal Position Anchor;
    internal long PlanTick;
    internal long SourceTick;
    internal bool Valid;

    internal bool EffectiveAt(long tick) => Valid && LastPlan.HasValue &&
        LastPlan.Value.Trust == MotionTrust.GuaranteedLinear && tick < LastPlan.Value.ValidUntilTick;

    internal void MarkFresh(bool sample, Position point = default)
    {
        AuthorityPacket packet = Channel.Packet;
        if (Seen != packet)
        {
            Seen = packet;
            packet.Fresh++;
        }
        else
        {
            packet.Repeated++;
        }
        if (sample)
        {
            Written = packet;
            AcceptedPoint = point;
            packet.Samples++;
        }
        else
        {
            packet.Confirmed++;
        }
    }

    internal void Plan(MotionPlan plan, Position anchor, long tick)
    {
        LastPlan = plan;
        Anchor = anchor;
        SourceTick = PlanTick = tick;
        Valid = plan.Trust == MotionTrust.GuaranteedLinear && plan.ValidUntilTick > tick;
    }

    internal void Cancel(long tick)
    {
        Valid = false;
        SourceTick = tick;
    }

    // 仅核对真实落点能否沿用已有依据。不得把此处算出的期望值提交为实点。
    internal void CheckSample(in Position p, long tick, long rate)
    {
        if (!Valid)
        {
            return;
        }
        if (!EffectiveAt(tick))
        {
            Cancel(tick);
            return;
        }
        if (!OnTrajectory(in p, tick, rate))
        {
            Cancel(tick);
        }
    }

    /// <summary>真实位置写入与显式静止确认共用相同锚点、三轴误差与时基。</summary>
    internal bool OnTrajectory(in Position p, long tick, long rate) =>
        OnTrajectory(in p, tick, rate, in Anchor, LastPlan.Value.VelocityPerSecond, PlanTick);

    internal static bool OnTrajectory(in Position p, long tick, long rate, in Position anchor, Position v, long planTick)
    {
        double seconds = (tick - planTick) / (double)rate;
        return Math.Abs(p.X - (anchor.X + v.X * seconds)) <= 1e-6 &&
            Math.Abs(p.Y - (anchor.Y + v.Y * seconds)) <= 1e-6 &&
            Math.Abs(p.Z - (anchor.Z + v.Z * seconds)) <= 1e-6;
    }
}

/// <summary>以完整柄绑定槽，按来源维护生命集合，仅有缺口时才枚举有关来源。</summary>
internal sealed class AuthorityLedger
{
    private readonly PublicAoiWorld world;
    private readonly DeadlineAoiHost host;
    private readonly IAuthorityReader reader;
    private readonly Dictionary<long, AuthorityChannel> channels = new();
    private readonly List<AuthorityEntry> additions = new();
    private readonly List<AuthorityEntry> removals = new();
    private readonly Dictionary<ObserverHandle, AuthorityView> views = new();
    private AuthorityEntry[] slots = Array.Empty<AuthorityEntry>();
    private AuthorityDirectory directory;
    private int queued;
    private int members;
    private bool checking;
    internal readonly long MaxInterval;
    internal readonly double MaxSpeed;
    internal readonly List<AuthorityBackup> Recoveries = new();
    internal readonly List<AuthorityEntry> Deviations = new();

    internal AuthorityLedger(PublicAoiWorld world, DeadlineAoiHost host, IAuthorityReader reader,
        double maximumSpeed, long maximumInterval)
    {
        this.world = world;
        this.host = host;
        this.reader = reader;
        MaxSpeed = maximumSpeed;
        MaxInterval = maximumInterval;
    }

    internal bool CanCreate(AuthoritySource key) => key.Id > 0 && key.Generation > 0 &&
        (!channels.TryGetValue(key.Id, out AuthorityChannel c) || c.Key == key ||
            (c.Members.Count == 0 && c.Packet == null && key.Generation > c.Key.Generation));

    internal void Add(EntityHandle h, Position point, AuthoritySource key)
    {
        if (!channels.TryGetValue(key.Id, out AuthorityChannel c) || c.Key != key)
        {
            channels[key.Id] = c = new AuthorityChannel { Key = key };
        }
        if (slots.Length <= h.Slot)
        {
            Array.Resize(ref slots, Math.Max(h.Slot + 1, Math.Max(16, slots.Length * 2)));
        }
        var entry = new AuthorityEntry { Entity = h, Channel = c, Initial = point, Previous = slots[h.Slot] };
        slots[h.Slot] = entry;
        c.Members.Add(h);
        additions.Add(entry);
        members++;
    }

    private AuthorityEntry Get(EntityHandle h)
    {
        AuthorityEntry e = (uint)h.Slot < (uint)slots.Length ? slots[h.Slot] : null;
        while (e != null && e.Entity != h)
        {
            e = e.Previous;
        }
        return e;
    }

    internal AuthorityEntry Active(EntityHandle h)
    {
        AuthorityEntry e = Get(h);
        return e != null && e.Active ? e : null;
    }

    internal bool Published(EntityHandle h, out AuthorityEntry e)
    {
        e = Get(h);
        return e != null && !e.Born;
    }

    internal void Release(AuthorityEntry e)
    {
        e.Releasing = true;
        e.Channel.Exits.Add(e);
    }

    internal void Removing(EntityHandle h)
    {
        AuthorityEntry e = Get(h);
        if (e == null)
        {
            return;
        }
        e.Removing = true;
        removals.Add(e);
        if (e.Active)
        {
            e.Channel.Removed++;
            if (e.Seen != null && e.Seen == e.Channel.Packet)
            {
                e.Seen.Fresh--;
            }
        }
    }

    internal WriteStatus Open(AuthorityFrame f, bool hasTicked)
    {
        if (!channels.TryGetValue(f.Source.Id, out AuthorityChannel c) || c.Key != f.Source || c.Members.Count == 0)
        {
            return WriteStatus.InvalidHandle;
        }
        if (c.Packet != null)
        {
            return WriteStatus.Conflict;
        }
        if (f.Clock.World != world.Owner || f.Clock.Published != world.PublishedVersion ||
            f.Clock.Previous != world.NowTick || f.Clock.Target < world.NowTick ||
            (hasTicked && f.Clock.Target == world.NowTick) || c.Sequence == long.MaxValue ||
            f.Sequence != c.Sequence + 1 || f.DirectoryVersion <= 0 || f.DirectoryVersion < c.DirectoryVersion ||
            f.Ticket == null || f.Ticket.Claimed || f.Ticket.Revoked)
        {
            return WriteStatus.InvalidInput;
        }
        f.Ticket.Claimed = true;
        c.Packet = new AuthorityPacket { Frame = f };
        return WriteStatus.Queued;
    }

    internal void Finish(bool committed)
    {
        if (committed)
        {
            foreach (AuthorityEntry e in additions)
            {
                e.Born = false;
                e.Previous = null;
            }
            foreach (AuthorityBackup recovered in Recoveries)
            {
                AuthorityEntry e = Active(recovered.Entity);
                e.Channel.Members.Remove(e.Entity);
                e.Active = false;
                members--;
            }
            foreach (AuthorityEntry e in removals)
            {
                if (e.Active)
                {
                    e.Channel.Members.Remove(e.Entity);
                    members--;
                }
                if (slots[e.Entity.Slot] == e)
                {
                    slots[e.Entity.Slot] = null;
                }
            }
        }
        else
        {
            for (int i = additions.Count - 1; i >= 0; i--)
            {
                AuthorityEntry e = additions[i];
                e.Channel.Members.Remove(e.Entity);
                members--;
                slots[e.Entity.Slot] = e.Previous;
            }
            foreach (AuthorityEntry e in removals)
            {
                e.Removing = false;
            }
        }
        foreach (AuthorityChannel c in channels.Values)
        {
            if (committed && c.Packet != null)
            {
                c.Sequence = c.Packet.Frame.Sequence;
                c.DirectoryVersion = c.Packet.Frame.DirectoryVersion;
            }
            foreach (AuthorityEntry e in c.Exits)
            {
                e.Releasing = false;
            }
            c.Packet = null;
            c.Proof = default;
            c.Exits.Clear();
            c.Removed = 0;
        }
        checking = false;
        additions.Clear();
        removals.Clear();
        Deviations.Clear();
        Recoveries.Clear();
        views.Clear();
        directory = default;
    }

    internal static void Require(bool condition, string error)
    {
        if (!condition)
        {
            throw new AuthorityRejectedException(error);
        }
    }

    internal void Prepare(long target)
    {
        checking = members != 0;
        if (!checking)
        {
            return;
        }
        Recoveries.Clear();
        views.Clear();
        queued = world.PendingStagedCount;
        var clock = new AuthorityClock(world.Owner, world.PublishedVersion, world.NowTick, target);
        foreach (AuthorityChannel c in channels.Values)
        {
            Require(c.Packet == null || c.Packet.Frame.Clock == clock, "Authority frame target changed");
        }
        try
        {
            directory = reader.ReadDirectory(clock);
            Require(directory.Clock == clock && directory.Version > 0 && directory.ObserverGeneration > 0 &&
                directory.InputRevision > 0 && directory.Seal != null && !directory.Seal.Revoked, "Authority directory unavailable");
            ReadViews(true);
            foreach (AuthorityChannel c in channels.Values)
            {
                if (c.Members.Count == 0)
                {
                    continue;
                }
                c.Proof = reader.ReadSource(directory, c.Key);
                Require(c.Proof.Seal != null && !c.Proof.Seal.Revoked && c.Proof.Frame.Clock == clock &&
                    c.Proof.Frame.Source == c.Key, "Stale source directory");
                AuthorityPacket packet = c.Packet;
                if (packet != null)
                {
                    Require(c.Proof.Available && c.Proof.Frame == packet.Frame && c.Proof.LiveCount == c.Live &&
                        packet.Fresh <= c.Live, "Changed stream or roster");
                }
#if W1_SCOPE
                Scope?.Source(c);
#endif
                if (packet == null || packet.Fresh != c.Live || target - clock.Previous > MaxInterval)
                {
                    foreach (EntityHandle h in c.Members)
                    {
#if W1_SCOPE
                        if (Scope != null) Scope.Located++;
#endif
                        AuthorityEntry e = Active(h);
                        if (!e.Removing && (packet == null || e.Seen != packet || e.Releasing ||
                            target - clock.Previous > MaxInterval))
                        {
                            Recover(e);
                        }
                    }
                }
                else
                {
                    foreach (AuthorityEntry e in c.Exits)
                    {
                        if (!e.Removing)
                        {
                            Recover(e);
                        }
                    }
                }
            }
            if (Recoveries.Count != 0)
            {
                world.VerifyRecoveryPlans(Recoveries, target);
            }
            foreach (AuthorityChannel c in channels.Values)
            {
                if (c.Members.Count != 0)
                {
                    Require(reader.ReadSource(directory, c.Key) == c.Proof, "Source changed during external read");
                }
            }
            ReadViews(false);
            Require(reader.ReadDirectory(clock) == directory, "Directory changed during external read");
            CheckSeals();
        }
        catch (AuthorityRejectedException)
        {
            throw;
        }
        catch (Exception e)
        {
            throw new AuthorityRejectedException("Authority preflight failed", e);
        }
    }

    private static bool SamePoint(Position a, Position b) =>
        BitConverter.DoubleToInt64Bits(a.X) == BitConverter.DoubleToInt64Bits(b.X) &&
        BitConverter.DoubleToInt64Bits(a.Y) == BitConverter.DoubleToInt64Bits(b.Y) &&
        BitConverter.DoubleToInt64Bits(a.Z) == BitConverter.DoubleToInt64Bits(b.Z);

    private void Recover(AuthorityEntry e)
    {
        EntityHandle h = e.Entity;
        AuthoritySource key = e.Channel.Key;
#if W1_SCOPE
        if (Scope != null) Scope.DirectoryReads++;
#endif
        Require(reader.TryReadBackup(directory, key, h, out AuthorityBackup backup) &&
            backup.Clock == directory.Clock && backup.Entity == h && backup.Source == key,
            "Missing independent current authority");
        Position previous = e.Initial;
        if (!e.Born)
        {
            Require(host.ReadAuthority(h, out previous, out _, out _, out _), "Missing previous identity");
        }
        if (e.Written != null && e.Written == e.Channel.Packet)
        {
            previous = e.AcceptedPoint;
        }
        Require(host.PublicCanPlace(backup.Point, Unit, Rotation.Identity) &&
            (!backup.Hold || SamePoint(previous, backup.Point)), "Unproved hold or invalid actual position");
        if (backup.Plan is MotionPlan plan)
        {
            Require(PublicAoiWorld.ValidSourcePlan(plan) && plan.Trust == MotionTrust.GuaranteedLinear &&
                plan.ValidUntilTick > directory.Clock.Target,
                "Invalid recovery plan");
        }
        Recoveries.Add(backup);
    }

    private static readonly ShapeConfig Unit = new(ShapeKind.Box, default, new Position(1, 1, 1), 0, 0);

    private static bool Same(IReadOnlyList<CellKey> a, IReadOnlyList<CellKey> b)
    {
        if (a.Count != b.Count) return false;
        for (int i = 0; i < a.Count; i++)
        {
            if (a[i] != b[i]) return false;
        }
        return true;
    }

    private void ReadViews(bool capture)
    {
        AuthorityView[] input = reader.ReadObservers(directory);
        Require(input != null && (capture || input.Length == views.Count), "Incomplete observation proof");
        var seen = new HashSet<ObserverHandle>();
        foreach (AuthorityView v in input)
        {
            Require(v.Visible != null && v.PreloadOnly != null && seen.Add(v.Observer), "Invalid observer set");
            if (capture)
            {
                views.Add(v.Observer, new AuthorityView(v.Observer, (CellKey[])v.Visible.Clone(), (CellKey[])v.PreloadOnly.Clone()));
            }
            else
            {
                Require(views.TryGetValue(v.Observer, out AuthorityView saved) && Same(saved.Visible, v.Visible) &&
                    Same(saved.PreloadOnly, v.PreloadOnly), "Observer changed during external read");
            }
        }
    }

    internal void CheckSeals()
    {
        if (!checking) return;
        Require(!directory.Seal.Revoked && queued == world.PendingStagedCount &&
            directory.Clock.World == world.Owner && directory.Clock.Published == world.PublishedVersion &&
            directory.Clock.Previous == world.NowTick, "Unstable authority cut");
        foreach (AuthorityChannel c in channels.Values)
        {
            Require(c.Members.Count == 0 || (!c.Proof.Seal.Revoked &&
                (c.Packet == null || !c.Packet.Frame.Ticket.Revoked)), "Revoked source epoch");
        }
    }

    internal void VerifyObservers(Dictionary<ObserverHandle, SubscriptionCellSet> old,
        Dictionary<ObserverHandle, SubscriptionCellSet> updates, List<ObserverHandle> removed)
    {
        if (!checking) return;
        CheckSeals();
        int count = 0;
        foreach (var pair in old)
        {
            if (removed?.Contains(pair.Key) == true || updates?.ContainsKey(pair.Key) == true) continue;
            CheckView(pair.Key, pair.Value);
            count++;
        }
        if (updates != null)
        {
            foreach (var pair in updates)
            {
                CheckView(pair.Key, pair.Value);
                count++;
            }
        }
        Require(count == views.Count, "Incomplete final observer set");
    }

    private void CheckView(ObserverHandle h, SubscriptionCellSet set)
    {
        Require(views.TryGetValue(h, out AuthorityView v) && Same(v.Visible, set.VisibleCells) &&
            Same(v.PreloadOnly, set.PreloadOnlyCells), "Final observed cells or generation differ");
    }

#if W1_SCOPE
    internal AuthorityScope Scope = new();
#endif
}
#endif

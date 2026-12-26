#if AOI_INTEREST_R2 && W1_SCOPE
using System;
using System.Collections.Generic;
using System.Reflection;
using WorldSpatial.V1.Contracts;
using WorldSpatial.V1.Deadline.EntityDue;

namespace WorldSpatial.V1.Integration.PublicFacade;

/// <summary>仅独立功能诊断使用。逐拍记录实际路径，不通过结果差额推算工作量。</summary>
public sealed class AuthorityScope
{
    public List<EntityDue> PreDrain { get; } = new();
    public List<int> FiredSlots { get; } = new();
    public List<EntityDue> Drained { get; } = new();
    public List<EntityDue> Accepted { get; } = new();

    // 仅验证版。只读原轮已触发的槽和输入应用后仍有效的旧预约，不调用外部观察代码。
    internal void Capture(EntityDueBook book, long now)
    {
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
        object Read(string n) => typeof(EntityDueBook).GetField(n, flags).GetValue(book);
        var fired = (List<int>)Read("fired");
        if (fired.Count == 0)
        {
            return;
        }
        var appointments = (System.Collections.IDictionary)Read("appointments");
        long through = (long)Read("firedThrough");
        foreach (int slot in fired)
        {
            FiredSlots.Add(slot);
            object record = appointments[slot];
            if (record == null)
            {
                continue;
            }
            EntityHandle h = (EntityHandle)record.GetType().GetProperty("Entity").GetValue(record);
            if (book.TryGetAppointment(h, out var a) && a.HasProviderTicket && a.AppointmentRevision <= through && a.DueTick <= now)
            {
                PreDrain.Add(new EntityDue(h, a.MotionRevision, a.AppointmentRevision, a.DueTick));
            }
        }
    }

    public List<int> Expanded { get; } = new();
    public List<EntityHandle> Woke { get; } = new();
    public List<EntityHandle> Parked { get; } = new();
    public List<EntityHandle> HandedBack { get; } = new();
    public List<EntityHandle> ColdHandedBack { get; } = new();
    public List<int[]> Sources { get; } = new();
    public List<string> Steps { get; } = new();
    public int Located { get; internal set; }
    public int DirectoryReads { get; internal set; }
    public int ReconcileVisits { get; internal set; }
    public int NearChecks { get; internal set; }
    public int ColdRows { get; internal set; }
    public int CompactBeforeCommit { get; internal set; }
    public int CompactRuns { get; internal set; }
    public int AuthorityPlans { get; internal set; }
    public int HotMotionCalls { get; internal set; }

    internal void Source(AuthorityChannel c)
    {
        AuthorityPacket p = c.Packet;
        Sources.Add(new[] { checked((int)c.Key.Id), c.Live, p?.Fresh ?? 0, p?.Repeated ?? 0,
            p?.Samples ?? 0, p?.Confirmed ?? 0, c.Live - (p?.Fresh ?? 0) });
    }
}

public sealed partial class PublicAoiWorld
{
    public IReadOnlyList<EntityDue> ActualConsumed => host.ScopeDue;
    public AuthorityScope LastAuthorityScope { get; private set; }
}
#endif

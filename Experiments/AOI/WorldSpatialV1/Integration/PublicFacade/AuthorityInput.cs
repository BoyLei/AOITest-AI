#if AOI_INTEREST_R2
using System;
using System.Collections.Generic;
using WorldSpatial.V1.Contracts;
using WorldSpatial.V1.Integration.Deadline;
using WorldSpatial.V1.Ports;

namespace WorldSpatial.V1.Integration.PublicFacade;

/// <summary>同一世界内的独立来源。代次不可由槽号或业务编号推断。</summary>
public readonly record struct AuthoritySource(long Id, long Generation);

/// <summary>只对一次目标时刻有效。基准版相同时仍须核验当前时钟。</summary>
public readonly record struct AuthorityClock(WorldSession World, long Published, long Previous, long Target);

/// <summary>当拍独立来源。一次开批只接受下一个序号。</summary>
public readonly record struct AuthorityFrame(AuthorityClock Clock, AuthoritySource Source, long Sequence, long DirectoryVersion, AuthoritySeal Ticket);

/// <summary>读期间来源必须在改变任一承诺值之前撤销此前发出的封口。不可复位。</summary>
public sealed class AuthoritySeal
{
    internal bool Claimed;
    public bool Revoked { get; private set; }

    public void Revoke() => Revoked = true;
}

/// <summary>调用方持有的同一目录快照。版号覆盖真实成员、顺序和全部观察条件。</summary>
public readonly record struct AuthorityDirectory(AuthorityClock Clock, long Version, long ObserverGeneration,
    long InputRevision, AuthoritySeal Seal);

/// <summary>覆盖真实完整集合的声明。传输失联时该来源的所有未证明成员均须交接。</summary>
public readonly record struct AuthorityProof(AuthorityFrame Frame, int LiveCount, bool Available, AuthoritySeal Seal);

/// <summary>包含本世界全部公开查询域。两组格的交集必须为空。</summary>
public readonly record struct AuthorityView(ObserverHandle Observer, CellKey[] Visible, CellKey[] PreloadOnly);

/// <summary>同代独立目录给出的当前实态。保持不写位置时，必须与此前权威点逐位一致。</summary>
public readonly record struct AuthorityBackup(AuthorityClock Clock, AuthoritySource Source, EntityHandle Entity,
    Position Point, bool Hold, MotionPlan? Plan);

/// <summary>外部位置、生命及计划的责任方。快照在本次同步预读全程保持不变，封闭后不再回调。</summary>
public interface IAuthorityReader
{
    AuthorityDirectory ReadDirectory(AuthorityClock clock);
    AuthorityView[] ReadObservers(AuthorityDirectory directory);
    AuthorityProof ReadSource(AuthorityDirectory directory, AuthoritySource source);
    /// <summary>缺失、未知或仅有旧缓存时返回 false。true 表示独立目录已确证本拍全部实态。
    /// Plan 为空明确表示当前无有效计划，有值表示以 Point 和本拍目标时刻重新确证的计划。</summary>
    bool TryReadBackup(AuthorityDirectory directory, AuthoritySource source, EntityHandle entity, out AuthorityBackup value);
}

/// <summary>拒绝本次推进。原时钟、发布与待办仍有效，补证后可在原时刻重试。</summary>
public sealed class AuthorityRejectedException : InvalidOperationException
{
    internal AuthorityRejectedException(string reason, Exception inner = null) : base(reason, inner) { }
}

/// <summary>上次输入的原始计划与当前效力分离。交还自主后只读最后的来源记录。</summary>
public readonly record struct AuthorityPlan(AuthoritySource Source, bool External, MotionPlan? LastPlan,
    Position Anchor, long PlanTick, long SourceTick, bool Effective, long PublishedVersion);

public sealed partial class PublicAoiWorld
{
    private AuthorityLedger authority;

    /// <summary>只在声明完整观察者、逐实体实点和独立后备的单位盒实验使用。需先启用原 R2。</summary>
    public bool EnableAuthority(IAuthorityReader reader, bool completeObservers, double maximumSpeed, long maximumIntervalTicks)
    {
        ThrowIfDisposed();
        if (externalReadDepth != 0 || dispatchDepth != 0 || !completeObservers || reader == null ||
            authority != null || pendingMeasured == null || hasTicked || acceptedBeforeClear || PendingStagedCount != 0 ||
            !host.AcceptsAuthority(maximumSpeed, maximumIntervalTicks))
        {
            return false;
        }
        authority = new AuthorityLedger(this, host, reader, maximumSpeed, maximumIntervalTicks);
        host.Authority = authority;
        return true;
    }

    /// <summary>仅创建时可选。旧实测、普通柄不能通过位置写或帧头获得授权。</summary>
    public EntityHandle CreateAuthority(long id, Position point, AuthoritySource source)
    {
        ThrowIfDisposed();
        if (externalReadDepth != 0 || authority == null || !authority.CanCreate(source))
        {
            return default;
        }
        EntityHandle h;
        compatibilityCreate=true;
        try { h=CreateMeasured(id,point); }
        finally { compatibilityCreate=false; }
        if (h != default)
        {
            authority.Add(h, point, source);
        }
        return h;
    }

    /// <summary>锁定单一来源的目标时刻和序号。只拷贝值，仍由 Tick 一次提交本世界。</summary>
    public WriteStatus OpenAuthorityFrame(AuthorityFrame frame)
    {
        ThrowIfDisposed();
        if (externalReadDepth != 0 || authority == null)
        {
            return WriteStatus.Conflict;
        }
        return authority.Open(frame, hasTicked);
    }

    /// <summary>提交当前真实位置，重复输入沿用原合并和版本合同。</summary>
    public WriteStatus SetAuthorityPosition(AuthorityFrame frame, EntityHandle h, Position point)
    {
        WriteStatus status = CheckAuthority(frame, h, out AuthorityEntry entry);
        if (status == WriteStatus.Queued)
        {
            status = QueueMeasuredPosition(h, point);
            if (status == WriteStatus.Queued)
            {
                entry.MarkFresh(true, point);
            }
        }
        return status;
    }

    /// <summary>调用方显式确认本拍最后实点未变。不得用缺包或组心跳代替。</summary>
    public WriteStatus ConfirmAuthorityPosition(AuthorityFrame frame, EntityHandle h)
    {
        WriteStatus status = CheckAuthority(frame, h, out AuthorityEntry entry);
        if (status == WriteStatus.Queued)
        {
            // 静止确认也是本拍实点证据，仅在原受理遍历中记录偏轨，不触碰已发布计划。
            if (entry.Seen != entry.Channel.Packet && entry.EffectiveAt(frame.Clock.Target) &&
                frame.Clock.Target - frame.Clock.Previous <= authority.MaxInterval)
            {
                if (!host.ReadAuthority(h, out Position point, out _, out _, out _))
                {
                    return WriteStatus.Conflict;
                }
                if (!host.ConfirmsTrajectory(entry, in point, frame.Clock.Target))
                {
                    authority.Deviations.Add(entry);
                }
            }
            entry.MarkFresh(false);
        }
        return status;
    }

    /// <summary>单独写计划不能证明实点新鲜。保留原计划屏障、同修订写和错误优先级。</summary>
    public WriteStatus SetAuthorityMotion(AuthorityFrame frame, EntityHandle h, MotionPlan plan)
    {
        WriteStatus status = CheckAuthority(frame, h, out AuthorityEntry _);
        return status == WriteStatus.Queued ? QueueAuthorizedMotion(h, plan) : status;
    }

    /// <summary>撤销当前效力，保留上一次原始来源计划，可据真实新输入重新建立。</summary>
    public WriteStatus InvalidateAuthorityMotion(AuthorityFrame frame, EntityHandle h)
    {
        WriteStatus status = CheckAuthority(frame, h, out AuthorityEntry _);
        return status == WriteStatus.Queued ? QueueAuthorizedInvalidation(h) : status;
    }

    /// <summary>封口时读取独立目录并交回自主。此后同一柄不能再次加入权威流。</summary>
    public WriteStatus ReleaseAuthority(AuthorityFrame frame, EntityHandle h)
    {
        WriteStatus status = CheckAuthority(frame, h, out AuthorityEntry entry);
        if (status == WriteStatus.Queued)
        {
            authority.Release(entry);
        }
        return status;
    }

    /// <summary>与已发布姿态同版读取，不返回预留代、待提交点或待提交计划。</summary>
    public bool TryReadAuthorityPlan(EntityHandle h, out AuthorityPlan result)
    {
        ThrowIfDisposed();
        result = default;
        if (authority == null || !authority.Published(h, out AuthorityEntry entry))
        {
            return false;
        }
        result = new AuthorityPlan(entry.Channel.Key, entry.Active, entry.LastPlan, entry.Anchor, entry.PlanTick,
            entry.SourceTick, entry.Active && entry.EffectiveAt(NowTick), PublishedVersion);
        return true;
    }

    /// <summary>接管前只读本批受理顺序。只对待交接的完整柄核对计划及后续实际落点。</summary>
    internal void VerifyRecoveryPlans(List<AuthorityBackup> backups, long target)
    {
        const int Unchanged = -2;
        const int Invalidated = -1;
        var last = new Dictionary<EntityHandle, (int Motion, int Point, int Anchor, bool Deviated)>(backups.Count);
        foreach (AuthorityBackup backup in backups)
        {
            last.Add(backup.Entity, (Unchanged, -1, -1, false));
        }
        foreach (PublicBatchSlot slot in pending)
        {
            // 成功计划受理前已按原序还原冷段。位置只看真实提交槽的末值，忽略被合并的中间写。
            if (slot.Kind == PublicBatchKind.SetPosition)
            {
                PublicPositionWrite sample = positionOperations[slot.PositionIndex];
                if (!last.TryGetValue(sample.Entity, out var row))
                {
                    continue;
                }
                if (row.Motion >= 0 && !row.Deviated)
                {
                    MotionPlan plan = motionOperations[row.Motion].Plan;
                    if (plan.Trust == MotionTrust.GuaranteedLinear && plan.ValidUntilTick > target)
                    {
                        Position anchor = RecoveryAnchor(sample.Entity, row.Anchor);
                        row.Deviated = !AuthorityEntry.OnTrajectory(sample.Position, target, ticksPerSecond,
                            in anchor, plan.VelocityPerSecond, target);
                    }
                }
                row.Point = slot.PositionIndex;
                last[sample.Entity] = row;
            }
            else if (slot.Kind == PublicBatchKind.SetMotion)
            {
                EntityHandle h = motionOperations[slot.MotionIndex].Entity;
                if (last.TryGetValue(h, out var row))
                {
                    last[h] = (slot.MotionIndex, row.Point, row.Point, false);
                }
            }
            else if (slot.Kind == PublicBatchKind.InvalidateMotion && last.TryGetValue(slot.Command.Entity, out var prior))
            {
                last[slot.Command.Entity] = (Invalidated, prior.Point, -1, false);
            }
        }
        foreach (AuthorityBackup backup in backups)
        {
            var row = last[backup.Entity];
            int index = row.Motion;
            if (index == Unchanged)
            {
                AuthorityEntry entry = authority.Active(backup.Entity);
                AuthorityLedger.Require(!(backup.Plan is MotionPlan prior && entry.EffectiveAt(target) &&
                    prior.Revision < entry.LastPlan.Value.Revision), "Invalid recovery plan");
                continue;
            }
            MotionPlan? expected = null;
            if (index != Invalidated)
            {
                MotionPlan plan = motionOperations[index].Plan;
                if (plan.Trust == MotionTrust.GuaranteedLinear && plan.ValidUntilTick > target)
                {
                    expected = plan;
                }
            }
            // 偏轨已使原锚失效。独立目录可明确无计划，或以当前实点和本拍时刻重新确证同值计划。
            AuthorityLedger.Require(backup.Plan == expected || (row.Deviated && !backup.Plan.HasValue),
                "Recovery conflicts with accepted motion");
        }
    }

    private Position RecoveryAnchor(EntityHandle h, int index)
    {
        if (index >= 0)
        {
            return positionOperations[index].Position;
        }
        AuthorityEntry entry = authority.Active(h);
        if (entry.Born)
        {
            return entry.Initial;
        }
        AuthorityLedger.Require(host.ReadAuthority(h, out Position point, out _, out _, out _), "Missing previous identity");
        return point;
    }

    private WriteStatus CheckAuthority(AuthorityFrame frame, EntityHandle h, out AuthorityEntry entry)
    {
        ThrowIfDisposed();
        entry = null;
        if (externalReadDepth != 0 || authority == null)
        {
            return WriteStatus.Conflict;
        }
        entry = authority.Active(h);
        if (entry == null || entry.Removing)
        {
            return WriteStatus.InvalidHandle;
        }
        if (entry.Releasing || entry.Channel.Packet == null || entry.Channel.Packet.Frame != frame)
        {
            return WriteStatus.Conflict;
        }
        return WriteStatus.Queued;
    }
}
#endif

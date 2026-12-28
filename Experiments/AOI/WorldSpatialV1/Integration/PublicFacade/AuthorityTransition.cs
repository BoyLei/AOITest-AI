#if AOI_INTEREST_R2
using System;
using System.Collections.Generic;
using WorldSpatial.V1.Contracts;
using WorldSpatial.V1.Integration.PublicFacade;
using WorldSpatial.V1.MovementInput;
using WorldSpatial.V1.Ports;

namespace WorldSpatial.V1.Integration.Deadline;

public sealed partial class DeadlineAoiHost
{
    internal AuthorityLedger Authority;

    /// <summary>按当前世界的真实时基核对已确认的静止点。</summary>
    internal bool ConfirmsTrajectory(AuthorityEntry entry, in Position point, long tick) =>
        entry.OnTrajectory(in point, tick, options.TicksPerSecond);

    internal bool AcceptsAuthority(double speed, long ticks) => interest != null && interest.HasGuard &&
        double.IsFinite(speed) && speed >= 0 && ticks > 0 && speed * ticks <= settings.TicksPerSecond;

    private sealed partial class InterestPartition
    {
        internal bool HasGuard => !PointFirst && width == 1;

        internal void CheckObservers(PreparedObserverBatch batch)
        {
            host.Authority?.VerifyObservers(observers, batch?.Cells, batch?.Removals);
        }

        // 没有可继续使用的真实计划时，恢复成员即可。严禁给冷期间补签历史票。
        private bool RestorePlan(EntityHandle h)
        {
            AuthorityEntry e = host.Authority?.Active(h);
            return e == null || !e.EffectiveAt(host.NowTick) ||
                host.PublicSetMotion(h, e.LastPlan.Value) == WriteStatus.Queued;
        }

        internal WriteStatus SetPlan(EntityHandle h, MotionPlan plan)
        {
            AuthorityEntry e = host.Authority?.Active(h);
            if (e == null)
            {
                return host.PublicSetMotion(h, plan);
            }
            int slot = h.Slot;
            ref Entry entry = ref entries[slot];
            Position v = plan.VelocityPerSecond;
            double max = host.Authority.MaxSpeed;
            if (Math.Sqrt(v.X * v.X + v.Y * v.Y + v.Z * v.Z) > max)
            {
                if (entry.Cold && !Wake(h, ref entry))
                {
                    return WriteStatus.Conflict;
                }
                entry.Pinned = true;
            }
            Position anchor;
            if (entry.Cold)
            {
                anchor = points[slot];
            }
            else
            {
                if (!host.movement.TryGetLatest(h, out EntitySnapshot current))
                {
                    return WriteStatus.Conflict;
                }
                anchor = current.Position;
            }
            e.Plan(plan, anchor, host.NowTick);
#if W1_SCOPE
            host.Authority.Scope.AuthorityPlans++;
#endif
            return entry.Cold ? WriteStatus.Queued : host.PublicSetMotion(h, plan);
        }

        internal WriteStatus InvalidatePlan(EntityHandle h)
        {
            AuthorityEntry e = host.Authority?.Active(h);
            if (e != null)
            {
                e.Cancel(host.NowTick);
                if (IsCold(h))
                {
                    return WriteStatus.Queued;
                }
            }
            return host.PublicInvalidateMotion(h);
        }

        // 交接读在预检时完成。这里是冻结输入的尾段，在实际 Apply 之后、Reconcile 和领票之前。
        internal bool Recover(ref bool changed)
        {
            // 只处理本批明确确认偏轨的完整柄。实写、删柄、接管、新计划及显式失效以原序结果为准。
            foreach (AuthorityEntry entry in host.Authority.Deviations)
            {
                if (entry.Removing || entry.Releasing || entry.Written == entry.Channel.Packet ||
                    entry.PlanTick == host.NowTick || !entry.EffectiveAt(host.NowTick))
                {
                    continue;
                }
                if (InvalidatePlan(entry.Entity) != WriteStatus.Queued)
                {
                    return false;
                }
                changed = true;
            }
            foreach (AuthorityBackup backup in host.Authority.Recoveries)
            {
                EntityHandle h = backup.Entity;
                AuthorityEntry e = host.Authority.Active(h);
                int slot = h.Slot;
                ref Entry entry = ref entries[slot];
                bool wasCold = entry.Cold;
                if (wasCold && !Wake(h, ref entry))
                {
                    return false;
                }
                if (!backup.Hold && host.SetPositionCore(h, backup.Point, 1) != WriteStatus.Queued)
                {
                    return false;
                }
                if (!host.movement.TryGetLatest(h, out EntitySnapshot state))
                {
                    return false;
                }
                if (backup.Plan is MotionPlan plan)
                {
                    bool setMotion = !state.HasMotionPlan || state.MotionPlan != plan;
                    long now = host.NowTick;
                    // 无输入的可信保持沿用原票。组内其他实体的输入不能证明本柄有新实点。
                    if (!setMotion && !wasCold &&
                        (!backup.Hold || (e.Seen != null && ReferenceEquals(e.Seen, e.Channel.Packet)) ||
                            (e.PlanTick == now && e.EffectiveAt(now) && e.LastPlan == plan)) &&
                        host.safety.TryGetWorkingCertificate(h, out var certificate) &&
                        certificate.Entity == h && certificate.Plan == plan &&
                        certificate.IssuedTick <= now && now < certificate.ExpiresTick)
                    {
                        // 独立来源以当前实点重新承诺，旧证仅在同一物理轨点上才能直接沿用。
                        double seconds = (now - certificate.IssuedTick) / (double)host.options.TicksPerSecond;
                        Position start = certificate.StartPosition;
                        Position velocity = certificate.VelocityPerSecond;
                        setMotion = state.Position.X != start.X + velocity.X * seconds ||
                            state.Position.Y != start.Y + velocity.Y * seconds ||
                            state.Position.Z != start.Z + velocity.Z * seconds;
                    }
                    if (setMotion && host.PublicSetMotion(h, plan) != WriteStatus.Queued)
                    {
                        return false;
                    }
                    e.Plan(plan, backup.Point, host.NowTick);
                }
                else
                {
                    if (state.HasMotionPlan && host.PublicInvalidateMotion(h) != WriteStatus.Queued)
                    {
                        return false;
                    }
                    e.Cancel(host.NowTick);
                }
#if W1_SCOPE
                host.Authority.Scope.HandedBack.Add(h);
                if (wasCold) host.Authority.Scope.ColdHandedBack.Add(h);
#endif
                Forget(h);
                changed = true;
            }
            return true;
        }

        // 将真实热端保留的格序和坐标码逐格比对。不可表示时留在热链。
        private bool Retainable(EntityHandle h, int slot)
        {
            ReadOnlySpan<CellKey> actual = host.backend.ReadRegisteredCells(h);
            CellKey[] expected = MeasuredGrid.Expand(codes[slot], host.settings.Layer);
            return actual.SequenceEqual(expected);
        }

        private bool BeforePark(EntityHandle h, ref Entry entry)
        {
            if (!host.movement.TryGetLatest(h, out EntitySnapshot state))
            {
                return false;
            }
            if (state.HasMotionPlan && host.PublicInvalidateMotion(h) != WriteStatus.Queued)
            {
                return false;
            }
            if (!Retainable(h, h.Slot))
            {
                entry.Pinned = true;
                return !state.HasMotionPlan || RestorePlan(h);
            }
            return true;
        }
    }
}
#endif

using System;
using WorldSpatial.V1.Contracts;

namespace WorldSpatial.V1.TestHarness.Replay;

/// <summary>独立检查回放轨迹在普通帧与续签帧上的连续性；只豁免标注的瞬移、出生和重生。</summary>
public static class ContinuityOracle
{
    /// <summary>指定时刻对该实体是否存在显式位移例外。</summary>
    public static bool IsExplicitJump(ReplayScript script, EntityHandle entity, long tick)
    {
        if (script == null)
        {
            throw new ArgumentNullException(nameof(script));
        }

        ReadOnlySpan<ReplayEvent> events = script.EventsAt(tick);
        for (int index = 0; index < events.Length; index++)
        {
            ReplayEvent value = events[index];
            if (value.Entity == entity && (value.Kind == ReplayEventKind.Teleport || value.Kind == ReplayEventKind.Spawn))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// 比较相邻帧真实位置：非例外迁移的位移不得超过该实体最大速度乘帧时长。
    /// 返回首个违例说明，连续时返回 null。此检查用于识别把新指令起点写回出生点等跳变。
    /// </summary>
    public static string? FindFirstDiscontinuity(ReplayScript script, EntityHandle entity, Func<long, Position> positionAt)
    {
        if (script == null)
        {
            throw new ArgumentNullException(nameof(script));
        }

        if (positionAt == null)
        {
            throw new ArgumentNullException(nameof(positionAt));
        }

        if (!ReplayIdentity.IsValidEntityHandle(entity))
        {
            throw new ArgumentOutOfRangeException(nameof(entity));
        }

        double maxSpeed = 0;
        ReadOnlySpan<ReplayEvent> allEvents = script.Events.Span;
        for (int index = 0; index < allEvents.Length; index++)
        {
            ReplayEvent value = allEvents[index];
            if (value.Kind == ReplayEventKind.Motion && value.Entity == entity && value.SpeedPerSecond > maxSpeed)
            {
                maxSpeed = value.SpeedPerSecond;
            }
        }

        bool[] alive = new bool[script.FrameCount];
        bool initialAlive = false;
        ReadOnlySpan<ReplayEntitySeed> entities = script.InitialEntities.Span;
        for (int index = 0; index < entities.Length; index++)
        {
            if (entities[index].Handle == entity)
            {
                initialAlive = true;
                break;
            }
        }

        bool aliveNow = initialAlive;
        for (int tick = 0; tick < script.FrameCount; tick++)
        {
            ReadOnlySpan<ReplayEvent> events = script.EventsAt(tick);
            for (int index = 0; index < events.Length; index++)
            {
                ReplayEvent value = events[index];
                if (value.Entity != entity)
                {
                    continue;
                }

                if (value.Kind == ReplayEventKind.Spawn)
                {
                    aliveNow = true;
                }
                else if (value.Kind == ReplayEventKind.Death)
                {
                    aliveNow = false;
                }
            }

            alive[tick] = aliveNow;
        }

        double maxStep = maxSpeed / script.TicksPerSecond;
        const double Tolerance = 1e-9;
        for (int tick = 1; tick < script.FrameCount; tick++)
        {
            if (!alive[tick - 1] || !alive[tick] || IsExplicitJump(script, entity, tick))
            {
                continue;
            }

            Position previous = positionAt(tick - 1);
            Position current = positionAt(tick);
            if (!ReplayValidation.IsFinite(previous) || !ReplayValidation.IsFinite(current))
            {
                return "non-finite position at tick " + tick;
            }

            double dx = current.X - previous.X;
            double dy = current.Y - previous.Y;
            double dz = current.Z - previous.Z;
            double displacement = Math.Sqrt(dx * dx + dy * dy + dz * dz);
            if (displacement > maxStep + Tolerance)
            {
                return "tick " + tick + ": displacement " + displacement.ToString("R") +
                    " exceeds per-frame bound " + maxStep.ToString("R");
            }
        }

        return null;
    }
}

using System;
using System.Collections.Generic;
using System.IO;
using WorldSpatial.V1.Benchmarks.Cloud;
using WorldSpatial.V1.Contracts;
using WorldSpatial.V1.Geometry;
using WorldSpatial.V1.Ports;
using static WorldSpatial.V1.Tests.SingleState.Fixture.FrozenInputs;
using static WorldSpatial.V1.Tests.SingleState.Fixture.Program;

namespace WorldSpatial.V1.Tests.SingleState.Fixture
{
    /// <summary>从原始命令推演生命周期、占格、观察者净变化和需实际消费的预约，完全独立于公开世界读回。</summary>
    internal sealed class ExpectedWorld
    {
        /// <summary>前后两拍某观察者对同一逻辑实体的一项净变化。</summary>
        internal readonly record struct Change(int Observer, int Index, Zone Old, Zone New);

        /// <summary>以格号表示的闭矩形，包含最大端点所在格。</summary>
        internal readonly record struct Range(int Left, int Top, int Right, int Bottom)
        {
            internal int Count => (Right - Left + 1) * (Bottom - Top + 1);

            internal bool Contains(CellKey key)
            {
                return key.Layer == IndexLayer.Coarse && key.X >= Left && key.X <= Right
                    && key.Z >= Top && key.Z <= Bottom;
            }

            internal bool Intersects(ViewRect view)
            {
                return Left <= Math.Floor(view.MaxX / 8) && Right >= Math.Floor(view.MinX / 8)
                    && Top <= Math.Floor(view.MaxZ / 8) && Bottom >= Math.Floor(view.MinZ / 8);
            }
        }

        private readonly SortedSet<int> available = new();
        private readonly long[] generations = new long[Total];
        private readonly int observers;
        private readonly Zone[,] zones;
        private readonly bool tenPercent;
        private readonly bool simultaneous;
        private int nextSlot;
        private long sequence;

        internal ExpectedWorld(BenchmarkFixture fixture)
        {
            observers = fixture.Spec.ObserverCount;
            tenPercent = fixture.Spec.Movement == FixtureMovement.Ten;
            simultaneous = fixture.Spec.Due == DuePattern.Simultaneous;
            zones = new Zone[observers, Total];
        }

        internal ExpectedEntity[] Entities { get; } = new ExpectedEntity[Total];
        internal List<int> Live { get; } = new(EntityCount);
        internal HashSet<int> Due { get; } = new();
        internal List<Change> Events { get; } = new();
        internal Dictionary<CellKey, List<int>> Members { get; } = new();
        internal HashSet<CellKey> ReadCells { get; } = new();
        internal int Positions { get; private set; }
        internal int Plans { get; private set; }
        internal int PoseOnly { get; private set; }
        internal int ActiveTickets { get; private set; }
        internal int MembershipCount { get; private set; }

        internal Zone GetZone(int observer, int index) => zones[observer, index];

        internal static Range Grid(WorldBounds bounds)
        {
            return new Range((int)Math.Floor(bounds.MinX / 8), (int)Math.Floor(bounds.MinZ / 8),
                (int)Math.Floor(bounds.MaxX / 8), (int)Math.Floor(bounds.MaxZ / 8));
        }

        internal void Step(BenchmarkFramePlan frame)
        {
            long tick = frame.Tick;
            Positions = 0;
            Plans = 0;
            PoseOnly = 0;
            Due.Clear();
            Events.Clear();
            foreach (BenchmarkScriptOp op in frame.Operations)
            {
                int i = op.Index;
                switch (op.Kind)
                {
                    case ScriptOpKind.CreateEntity:
                        // A01 始终先取已释放的最低可用槽，代序按实际槽独立递增。
                        int slot = available.Count == 0 ? nextSlot++ : available.Min;
                        available.Remove(slot);
                        Require(Entities[i] == null, $"T{tick} duplicate create {i}");
                        Entities[i] = new ExpectedEntity(slot, ++generations[slot], op.EntityId, op.Position, op.Shape, tick);
                        break;
                    case ScriptOpKind.RemoveEntity:
                        Require(Entities[i].Alive && available.Add(Entities[i].Slot), $"T{tick} invalid removal {i}");
                        Entities[i].Remove();
                        break;
                    case ScriptOpKind.SetMotion:
                        Plans++;
                        Entities[i].SetPlan(tick, op.Plan, ++sequence);
                        break;
                    case ScriptOpKind.SetPosition:
                        Positions++;
                        if (Entities[i].Move(tick, op.Position))
                        {
                            PoseOnly++;
                        }
                        break;
                    case ScriptOpKind.RegisterObserver:
                    case ScriptOpKind.UpdateObserver:
                        break;
                    default:
                        throw new InvalidDataException($"T{tick} unexpected operation {op.Kind}");
                }
            }
            Collect(tick);
            Project(tick);
            CheckSchedule(frame);
        }

        private void Collect(long tick)
        {
            ReadCells.Clear();
            ReadCells.UnionWith(Members.Keys);
            Members.Clear();
            MembershipCount = 0;
            Live.Clear();
            ActiveTickets = 0;
            for (int i = 0; i < Total; i++)
            {
                ExpectedEntity entity = Entities[i];
                if (entity == null || !entity.Alive)
                {
                    continue;
                }
                Live.Add(i);
                if (entity.Active && entity.Due <= tick)
                {
                    Due.Add(i);
                    entity.Consume(tick);
                }
                if (entity.Active)
                {
                    ActiveTickets++;
                }

                Range range = Grid(entity.Fat);
                // 本轨迹离边界足够远，保守外盒和当前真盒覆盖相同。此条件只应用于本夹具。
                if (Grid(entity.Body) != range)
                {
                    throw new InvalidDataException($"T{tick} geometry assumption at {i}: {entity.Body} vs {entity.Fat}");
                }
                for (int x = range.Left; x <= range.Right; x++)
                {
                    for (int z = range.Top; z <= range.Bottom; z++)
                    {
                        var cell = new CellKey(IndexLayer.Coarse, x, z);
                        if (!Members.TryGetValue(cell, out List<int>? indices))
                        {
                            indices = new List<int>(1);
                            Members.Add(cell, indices);
                        }
                        indices.Add(i);
                        MembershipCount++;
                    }
                }
            }
            ReadCells.UnionWith(Members.Keys);
        }

        private void Project(long tick)
        {
            for (int o = 0; o < observers; o++)
            {
                ViewSpec view = View(o, tick);
                for (int i = 0; i < Total; i++)
                {
                    Zone old = tick == 0 ? Zone.Hidden : zones[o, i];
                    Zone current = Zone.Hidden;
                    if (Entities[i] is { Alive: true } entity)
                    {
                        Range range = Grid(entity.Fat);
                        current = range.Intersects(view.Visible) ? Zone.Visible
                            : range.Intersects(view.Preload) ? Zone.Preload : Zone.Hidden;
                    }
                    zones[o, i] = current;
                    if (tick != 0 && old != current)
                    {
                        Events.Add(new Change(o, i, old, current));
                    }
                }
            }
            Events.Sort((a, b) =>
            {
                int order = a.Observer.CompareTo(b.Observer);
                if (order != 0)
                {
                    return order;
                }
                ExpectedEntity left = Entities[a.Index];
                ExpectedEntity right = Entities[b.Index];
                order = left.Slot.CompareTo(right.Slot);
                return order != 0 ? order : left.Generation.CompareTo(right.Generation);
            });
        }

        private void CheckSchedule(BenchmarkFramePlan frame)
        {
            long tick = frame.Tick;
            int moves = tenPercent ? 1763 : SurvivorCount;
            int plans = tick == 20 ? (tenPercent ? 1769 : EntityCount) : tick == 100 ? moves : 0;
            int mixed = tick switch
            {
                0 => EntityCount + observers,
                60 => BirthCount * 2,
                100 => observers,
                _ => 0
            };
            Require(tick == frame.FrameIndex * 20 && Live.Count == EntityCount && Plans == plans
                && frame.Operations.Length == mixed + plans + Positions && Due.Count == frame.ExpectedDue,
                $"T{tick} live={Live.Count} plans={Plans}/{plans} ops={frame.Operations.Length} due={Due.Count}/{frame.ExpectedDue}");
            if (tick is 60 or 100)
            {
                Require(Positions == moves, $"T{tick} expected {moves} moves, actual {Positions}");
            }
            if ((tick is 80 or 180) && simultaneous)
            {
                Require(Positions == 0 && Due.Count == SurvivorCount, $"T{tick} expected due-only frame");
            }
            if (tick == 80 && !simultaneous)
            {
                Require(Positions == (tenPercent ? 1322 : 15421) && Due.Count == (tenPercent ? 441 : 2204),
                    $"T80 observed {Positions} samples and {Due.Count} due");
            }
        }

        internal static void WriteExpectations(BenchmarkFixture fixture, string folder)
        {
            var truth = new ExpectedWorld(fixture);
            using StreamWriter frames = Open(folder, "frames.tsv");
            using StreamWriter expected = Open(folder, "expected.tsv.gz");
            using StreamWriter events = Open(folder, "events.tsv");
            frames.WriteLine("tick\tversion\tops\tpositions\tplans\tposeOnly\tdue\tactive\tlive\tstates\tvisibleCalls\tpreloadCalls\tcells\tmembers\tevents");
            events.WriteLine("tick\tversion\tordinal\tobserver\tlogicalIndex\tslot\tgeneration\told\tnew");
            expected.WriteLine("tick\tindex\tid\tslot\tgen\tpose\tpositionBits\tplanRevision\tplanEnd\tanchorBits\treservation\tdue\tticketRevision\tconsume\tminX\tminZ\tmaxX\tmaxZ\tzones");
            int observers = fixture.Spec.ObserverCount;
            foreach (BenchmarkFramePlan frame in fixture.Frames)
            {
                truth.Step(frame);
                int version = frame.FrameIndex + 1;
                frames.WriteLine($"{frame.Tick}\t{version}\t{frame.Operations.Length}\t{truth.Positions}\t{truth.Plans}\t{truth.PoseOnly}\t{truth.Due.Count}\t{truth.ActiveTickets}\t{truth.Live.Count}\t{truth.Live.Count * observers}\t{observers}\t{observers}\t{truth.ReadCells.Count}\t{truth.MembershipCount}\t{truth.Events.Count}");
                int ordinal = 0;
                foreach (Change change in truth.Events)
                {
                    ExpectedEntity e = truth.Entities[change.Index];
                    events.WriteLine($"{frame.Tick}\t{version}\t{ordinal++}\t{change.Observer}\t{change.Index}\t{e.Slot}\t{e.Generation}\t{change.Old}\t{change.New}");
                }
                foreach (int i in truth.Live)
                {
                    ExpectedEntity e = truth.Entities[i];
                    Range range = Grid(e.Body);
                    expected.Write($"{frame.Tick}\t{i}\t{e.BusinessId}\t{e.Slot}\t{e.Generation}\t{e.PoseVersion}\t{Bits(e.Position)}\t{e.Plan.Revision}\t{e.Plan.ValidUntilTick}\t{Bits(e.Anchor)}\t{e.Reservation}\t{e.Due}\t{e.TicketRevision}\t{(truth.Due.Contains(i) ? 1 : 0)}\t{range.Left}\t{range.Top}\t{range.Right}\t{range.Bottom}\t");
                    for (int o = 0; o < observers; o++)
                    {
                        expected.Write((int)truth.GetZone(o, i));
                    }
                    expected.WriteLine();
                }
            }
        }

        internal static string Bits(Position p)
        {
            return $"{BitConverter.DoubleToInt64Bits(p.X):x16},{BitConverter.DoubleToInt64Bits(p.Y):x16},{BitConverter.DoubleToInt64Bits(p.Z):x16}";
        }
    }
}

using System;
using System.Collections.Generic;
using System.Linq;

namespace WorldSpatial.V1.Tests.Independent.SingleState.Motion
{
    /// <summary>证书锚点使用独立坐标和相对初始版本，预期物理票序号仅在本世界比较。</summary>
    internal sealed record Window(long Issued, long End, Point Anchor, int PoseWrites, Bounds Sweep, int? Ticket);

    /// <summary>区分权威真盒、后端上一次实际重核盒、保守登记区域、显式发布覆盖及路由成员。</summary>
    internal sealed record EntityTruth(int Id, Point Position, Facing Orientation, Body Shape, Prediction? Plan,
        int PoseWrites, int ShapeWrites, Bounds TrueB, Bounds LastCheckedB, Bounds FatA, Cell[] RegisteredG,
        Cell[] Published, string Route, Cell[] Routed, int ReservationDelta, long Due, Window? Certificate);

    /// <summary>从独立视域和几何计算粗态、精判及两组互斥名单。</summary>
    internal sealed record Relation(int Observer, int Entity, string Zone, bool InVisible, bool InPreload)
    {
        public string ExactZone => InVisible ? "Visible" : InPreload ? "Preload" : "Hidden";
    }

    /// <summary>净变化按完整观察者和实体柄的顺序交付。</summary>
    internal sealed record Change(int Observer, int Entity, string Old, string New);

    /// <summary>单拍的独立预期。版本按创建读回值加写入次数，票序按首票递增。</summary>
    internal sealed record Truth(long Tick, bool Published, int WorldVersionDelta, int DueDelta, int PoseOnlyDelta,
        int RouterDelta, bool? ExactPath, bool? OnPath, EntityTruth[] Entities, Dictionary<int, Watch> Observers,
        Relation[] Relations, Change[] Changes)
    {
        /// <summary>仅从冻结命令和手定窗口推导，不调用产品，不从 A/C 输出生成期望。</summary>
        internal static Truth[] Build(Scenario scenario)
        {
            var entities = new SortedDictionary<int, EntityTruth>();
            var views = new Dictionary<int, Watch>();
            var frames = new List<Truth>();
            Relation[] previous = [];
            int worldDelta = -1;
            int tickets = 0;
            foreach (Step step in scenario.Steps)
            {
                Input input = step.Input;
                int routes = 0;
                foreach (Command c in input.Commands)
                {
                    switch (c.Op)
                    {
                        case "RegisterObserver":
                        case "UpdateObserver":
                            views[c.Id] = c.View!.Value;
                            break;
                        case "RemoveObserver":
                            views.Remove(c.Id);
                            break;
                        case "Create":
                            entities.Add(c.Id, Initial(c, input.Tick, scenario.Settings));
                            routes++;
                            break;
                        default:
                            EntityTruth old = entities[c.Id];
                            EntityTruth next = Apply(old, c, step, scenario.Settings);
                            routes += old.Route != next.Route || !old.Routed.SequenceEqual(next.Routed) ? 1 : 0;
                            entities[c.Id] = next;
                            break;
                    }
                }

                if (step.Consume)
                {
                    EntityTruth old = entities[1];
                    if (old.Certificate?.Ticket == null || old.Due > input.Tick)
                    {
                        throw new InvalidOperationException($"Invalid due oracle {scenario.Id}");
                    }
                    EntityTruth next = Recheck(old, input.Tick, scenario.Settings, 1);
                    routes += old.Route != next.Route || !old.Routed.SequenceEqual(next.Routed) ? 1 : 0;
                    entities[1] = next;
                }
                if (step.IssueUntil is long end)
                {
                    EntityTruth e = entities[1];
                    Prediction plan = e.Plan!.Value;
                    bool parked = plan.Velocity.X == 0 && plan.Velocity.Z == 0;
                    int? ticket = parked ? null : step.Turn || input.InjectWrongReservation ? e.Certificate!.Ticket : ++tickets;
                    var window = new Window(input.Tick, end, e.Position, e.PoseWrites,
                        e.TrueB.Sweep(plan.Velocity, end - input.Tick), ticket);
                    if (end <= input.Tick || end > plan.End || end != e.Due || !e.FatA.Contains(window.Sweep))
                    {
                        throw new InvalidOperationException($"Invalid window oracle {scenario.Id} {input.Tick}");
                    }
                    entities[1] = e with { Certificate = window };
                }

                Relation[] current = views.SelectMany(v => entities.Values.Select(e => new Relation(
                    v.Key, e.Id, Coarse(e.Published, v.Value), e.TrueB.Hits(v.Value.Visible, v.Value, e.Shape),
                    e.TrueB.Hits(v.Value.Preload, v.Value, e.Shape)))).ToArray();
                Change[] net = (from p in previous
                                join n in current on (p.Observer, p.Entity) equals (n.Observer, n.Entity)
                                where p.Zone != n.Zone
                                orderby p.Observer, p.Entity
                                select new Change(p.Observer, p.Entity, p.Zone, n.Zone)).ToArray();
                bool publish = step.Consume || (input.Commands.Length > 0 && !step.CancelSubscription);
                if (publish)
                {
                    worldDelta++;
                }
                frames.Add(new Truth(input.Tick, publish, worldDelta, step.Consume ? 1 : 0, step.PoseOnly ? 1 : 0,
                    routes, step.ExactPath, step.OnPath, entities.Values.ToArray(), new Dictionary<int, Watch>(views),
                    current, net));
                previous = current;
            }
            return frames.ToArray();
        }

        internal static string Coarse(Cell[] cells, Watch view) =>
            cells.Any(view.Visible.Includes) ? "Visible" : cells.Any(view.Preload.Includes) ? "Preload" : "Hidden";

        private static EntityTruth Initial(Command c, long tick, Settings settings)
        {
            Point p = c.Position!.Value;
            Body body = c.Shape!.Value;
            Bounds b = Bounds.At(p, Facing.Identity, body);
            Bounds a = b.Inflate(settings.SafetyMargin);
            Cell[] cells = a.Cells();
            return new EntityTruth(c.Id, p, Facing.Identity, body, null, 0, 0, b, b, a, cells, cells,
                "Fine", cells, 0, tick, null);
        }

        /// <summary>只按本组已获审的转向、过期和重核分支推进，不从执行结果猜测走了哪条路。</summary>
        private static EntityTruth Apply(EntityTruth e, Command c, Step step, Settings settings)
        {
            long t = step.Input.Tick;
            switch (c.Op)
            {
                case "SetPosition":
                    Point p = c.Position!.Value;
                    e = e with
                    {
                        Position = p,
                        PoseWrites = e.PoseWrites + 1,
                        TrueB = Bounds.At(p, e.Orientation, e.Shape)
                    };
                    if (step.PoseOnly)
                    {
                        return Route(e, e.RegisteredG, settings);
                    }
                    if (step.Input.InjectWrongReservation)
                    {
                        // 错修订迫使 A10 重核。未到期且真盒仍在 A 内，A08 仅刷新紧盒并沿用登记和预约。
                        if (t >= e.Due || !e.FatA.Contains(e.TrueB))
                        {
                            throw new InvalidOperationException("Wrong-revision fixture must stay inside its active region");
                        }
                        return Route(e with { LastCheckedB = e.TrueB }, e.RegisteredG, settings);
                    }
                    if (step.IssueUntil.HasValue)
                    {
                        return Recheck(e, t, settings, 1);
                    }
                    break;
                case "SetShape":
                    Body body = c.Shape!.Value;
                    e = e with
                    {
                        Shape = body,
                        ShapeWrites = e.ShapeWrites + 1,
                        TrueB = Bounds.At(e.Position, e.Orientation, body)
                    };
                    break;
                case "SetOrientation":
                    Facing facing = c.Rotation!.Value;
                    e = e with
                    {
                        Orientation = facing,
                        PoseWrites = e.PoseWrites + 1,
                        TrueB = Bounds.At(e.Position, facing, e.Shape)
                    };
                    break;
                case "SetMotion":
                    e = e with { Plan = c.Plan };
                    return step.Turn ? e with { LastCheckedB = e.TrueB } : Recheck(e, t, settings, 3);
                case "InvalidateMotion":
                    break;
                case "UpdateLayerCoverage":
                    return Route(e, c.Coverage!, settings);
                default:
                    throw new InvalidOperationException(c.Op);
            }
            return Recheck(e with { Plan = null }, t, settings, 2);
        }

        /// <summary>本组没有需要截断的扫掠。旧 G 足以容纳真盒时沿用 G，越界时按余量重建。</summary>
        private static EntityTruth Recheck(EntityTruth e, long t, Settings settings, int revisions)
        {
            Bounds a = e.TrueB.Inflate(settings.SafetyMargin);
            Cell[] g = e.RegisteredG;
            if (e.TrueB.Cells().Except(g).Any())
            {
                g = a.Cells();
            }
            else if (a.Cells().Except(g).Any())
            {
                a = e.FatA.Contains(e.TrueB) ? e.FatA : e.TrueB;
            }
            long remaining = e.Plan is Prediction plan ? Math.Max(0, plan.End - t) : 0;
            e = e with
            {
                FatA = a,
                LastCheckedB = e.TrueB,
                RegisteredG = g,
                Certificate = null,
                ReservationDelta = e.ReservationDelta + revisions,
                Due = checked(t + Math.Min(settings.PredictionLimitTicks, remaining))
            };
            return Route(e, g, settings);
        }

        private static EntityTruth Route(EntityTruth e, Cell[] coverage, Settings settings)
        {
            Cell[] grid = coverage.OrderBy(c => c.X).ThenBy(c => c.Z).ToArray();
            if (grid.Length <= settings.FineCellLimit)
            {
                return e with { Published = grid, Route = "Fine", Routed = grid };
            }
            Cell[] coarse = grid.Select(c => new Cell((int)Math.Floor((double)c.X / settings.CoarseRatio),
                (int)Math.Floor((double)c.Z / settings.CoarseRatio))).Distinct().ToArray();
            return coarse.Length <= settings.CoarseCellLimit
                ? e with { Published = grid, Route = "Coarse", Routed = coarse }
                : e with { Published = grid, Route = "Large", Routed = [new Cell(0, 0)] };
        }
    }
}

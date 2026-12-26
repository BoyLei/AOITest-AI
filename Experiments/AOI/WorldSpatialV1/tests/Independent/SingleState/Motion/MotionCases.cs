using System;
using System.Collections.Generic;
using System.Linq;

namespace WorldSpatial.V1.Tests.Independent.SingleState.Motion
{
    /// <summary>按 T1.2 逐例固定命令与关键预期，生成数据时不加载业务宿主。</summary>
    internal static class MotionCases
    {
        private static readonly Settings defaults = new(0, 300, 500, 64);
        private static readonly Settings windows = new(0, 200, 200, 64);

        internal static Scenario[] Build()
        {
            Scenario[] cases = Geometry().Concat(Observers()).Concat(Deadlines()).ToArray();
            if (cases.Select(c => c.Id).Distinct().Count() != cases.Length)
            {
                throw new InvalidOperationException("Duplicate case id");
            }
            return cases;
        }

        private static Step At(long tick, params Command[] commands) => new(new Input(tick, commands));

        private static Command Create(double x = 4, double z = 4, int id = 1) =>
            new("Create", id, new Point(x, 0, z), Body.Unit);

        private static Command Move(double x, double z = 4, int id = 1) =>
            new("SetPosition", id, new Point(x, 0, z));

        private static Command Plan(double x = .125, long end = 1000, long revision = 1, double y = 0, double z = 0) =>
            new("SetMotion", Plan: new Prediction(new Point(x, y, z), end, revision));

        private static Command View(int v, int u, int id = 1, bool update = false) =>
            new(update ? "UpdateObserver" : "RegisterObserver", id, View: new Watch(Rect.At(v), Rect.At(u)));

        private static Command Cover(params Cell[] cells) => new("UpdateLayerCoverage", Coverage: cells);

        private static IEnumerable<Scenario> Geometry()
        {
            yield return new Scenario("G01-base", defaults,
            [
                At(0, Create(2), Create(7.25, id: 2), Create(-8, -8, 3), View(0, 1)),
                At(20, Move(2), Move(7.5, id: 2), Move(-7.5, -8, 3)),
                At(40, Move(12), Move(-8.5, id: 2), Move(4, 4, 3))
            ]);
            foreach ((string label, double x) in new (string, double)[]
            {
                ("negative-line", -8), ("positive-zero", 0d), ("negative-zero", -0d),
                ("negative-touch", -8.5), ("negative-minus-ulp", Math.BitDecrement(-8.5)),
                ("negative-plus-ulp", Math.BitIncrement(-8.5)), ("positive-touch", 7.5),
                ("positive-minus-ulp", Math.BitDecrement(7.5)), ("positive-plus-ulp", Math.BitIncrement(7.5)),
                ("line-minus-ulp", Math.BitDecrement(8)), ("line-plus-ulp", Math.BitIncrement(8)),
                ("zero-minus-ulp", Math.BitDecrement(0)), ("zero-plus-ulp", Math.BitIncrement(0))
            })
            {
                yield return new Scenario($"G01-{label}", defaults, [At(0, Create(20)), At(20, Move(x))]);
            }

            yield return new Scenario("G01-shapes", defaults,
            [
                At(0, Create(7.4), View(1, 0)),
                At(20, new Command("SetShape", Shape: Body.Sphere)),
                At(40, new Command("SetShape", Shape: new Body("Capsule", default, default, .375, 2))),
                At(60, new Command("SetShape", Shape: new Body("Box", new Point(.5, 0, 0), new Point(2, 1, .5), 0, 0))),
                At(80, new Command("SetOrientation", Rotation: Facing.Yaw90)),
                At(100, Move(12))
            ]);

            foreach ((string label, Cell[] cells) in new (string, Cell[])[]
            {
                ("coarse", [new Cell(0, 0), new Cell(1, 0)]),
                ("large", Enumerable.Range(-8, 17).Select(i => new Cell(i * 2, 0)).ToArray())
            })
            {
                yield return new Scenario($"G01-layer-{label}", defaults with { FineCellLimit = 1 },
                [
                    At(0, Create(), View(1, 0)), At(20, Cover(cells)), At(40, Move(4.1))
                ]);
            }

            Step initial = At(0, Create(), Plan(), View(1, 0)) with { IssueUntil = 200 };
            Step explicitLayer = At(20, Cover(new Cell(1, 0)));
            foreach ((string label, Step last) in new (string, Step)[]
            {
                ("pose", At(40, Move(4.005)) with { PoseOnly = true, ExactPath = true, OnPath = true }),
                ("shape", At(40, new Command("SetShape", Shape: Body.Sphere))),
                ("yaw", At(40, new Command("SetOrientation", Rotation: Facing.Yaw90))),
                ("plan", At(40, Plan(.25, 1000, 2)) with { IssueUntil = 240 }),
                ("invalidate", At(40, new Command("InvalidateMotion"))),
                ("due", At(200) with { Consume = true, IssueUntil = 400 })
            })
            {
                yield return new Scenario($"G01-explicit-{label}", defaults, [initial, explicitLayer, last]);
            }
        }

        private static IEnumerable<Scenario> Observers()
        {
            yield return new Scenario("G02-static", defaults,
            [
                At(0, Create(20), View(0, 1)), At(20, Move(12)), At(40, Move(4)),
                At(60, Move(12)), At(80, Move(20)), At(100, Move(20))
            ]);
            yield return new Scenario("G02-moving", defaults,
            [
                At(0, Create(), View(2, 1)), At(20, View(1, 0, update: true)), At(40, View(0, 1, update: true)),
                At(60, View(1, 0, update: true)), At(80, View(2, 1, update: true))
            ]);
            yield return new Scenario("G02-reverse", defaults,
            [
                At(0, Create(20), View(0, 1), View(2, 1, 2)), At(20, Move(12)), At(40, Move(4))
            ]);
            yield return new Scenario("G02-register-withdraw", defaults,
            [
                At(0, Create()), At(20, View(0, 1), new Command("RemoveObserver")) with { CancelSubscription = true },
                At(40, View(0, 1, 2)), At(60, Move(12))
            ]);
            yield return new Scenario("G02-remove", defaults,
            [
                At(0, Create(), View(0, 1)), At(20, new Command("RemoveObserver")), At(40, Move(12))
            ]);
            yield return new Scenario("G02-recreate", defaults,
            [
                At(0, Create(), View(0, 1)), At(20, new Command("RemoveObserver")),
                At(40, View(0, 1, 2)), At(60, Move(12)), At(80, Move(20))
            ]);
            yield return new Scenario("G02-same-frame-net", defaults,
            [
                At(0, Create(20), View(0, 1)), At(20, View(2, 1, update: true), View(0, 1, update: true)),
                At(40, Move(4), View(2, 1, update: true))
            ]);
        }

        private static IEnumerable<Scenario> Deadlines()
        {
            Step initial = At(0, Create(), Plan()) with { IssueUntil = 200 };
            foreach (bool sample in new[] { false, true })
            {
                string kind = sample ? "sample" : "silent";
                foreach (int t in new[] { 199, 200, 201 })
                {
                    Step step = sample ? At(t, Move(4 + .125 * t / 1000)) with { ExactPath = true, OnPath = true } : At(t);
                    Step[] steps = t == 199
                        ? [initial, step with { PoseOnly = sample }, At(200) with { Consume = true, IssueUntil = 400 }]
                        : [initial, step with { Consume = !sample, IssueUntil = t + 200 }];
                    yield return new Scenario($"G03-{kind}-{t}", windows, steps);
                }
                yield return new Scenario($"G03-short-{kind}", windows,
                [
                    At(0, Create(), Plan(end: 250)) with { IssueUntil = 200 },
                    At(200, Move(4.025)) with { IssueUntil = 250, ExactPath = true, OnPath = true },
                    sample ? At(250, Move(4.03125)) : At(250) with { Consume = true }
                ]);
            }

            Step forward = At(0, Create(), Plan(1, 200)) with { IssueUntil = 200 };
            Step turn = At(50, Move(4.05), Plan(-1, 200, 2)) with
            {
                PoseOnly = true, Turn = true, IssueUntil = 200, ExactPath = true, OnPath = true
            };
            double exact = 4.05 - .025;
            if (BitConverter.DoubleToInt64Bits(exact) != 0x4010199999999999 ||
                BitConverter.DoubleToInt64Bits(4.025) != 0x401019999999999A)
            {
                throw new InvalidOperationException("T75 binary64");
            }
            yield return new Scenario("G03-turn-exact", windows,
            [
                forward, turn,
                At(75, Move(exact)) with { PoseOnly = true, ExactPath = true, OnPath = true },
                At(100, Move((4.05 - .05) + .0000005)) with { PoseOnly = true, ExactPath = false, OnPath = true },
                At(150, Move((4.05 - .1) + .000002)) with { ExactPath = false, OnPath = false }
            ]);
            yield return new Scenario("G03-turn-literal-control", windows,
            [
                forward, turn, At(75, Move(4.025)) with { PoseOnly = true, ExactPath = false, OnPath = true }
            ]);
            foreach ((string label, Command next, long expiry) in new (string, Command, long)[]
            {
                ("speed", Plan(-.5, 200, 2), 200),
                ("axis-z", Plan(0, 200, 2, z: 1), 200),
                ("end-300", Plan(-1, 300, 2), 250)
            })
            {
                yield return new Scenario($"G03-turn-{label}", windows,
                [
                    forward, At(50, Move(4.05), next) with { PoseOnly = true, IssueUntil = expiry },
                    At(expiry) with { Consume = true, IssueUntil = expiry == 250 ? 300 : null }
                ]);
            }
            yield return new Scenario("G03-turn-no-position", windows,
            [
                forward, At(50, Plan(-1, 200, 2)) with { IssueUntil = 200 }, At(200) with { Consume = true }
            ]);

            foreach ((string label, Command command) in new (string, Command)[]
            {
                ("drift", Move(4.0125 + .0000011)), ("teleport", Move(100)),
                ("sphere", new Command("SetShape", Shape: Body.Sphere)),
                ("yaw", new Command("SetOrientation", Rotation: Facing.Yaw90)),
                ("invalidate", new Command("InvalidateMotion"))
            })
            {
                yield return new Scenario($"G03-{label}", windows, [initial, At(100, command), At(200)]);
            }
            yield return new Scenario("G03-wrong-revision", windows,
            [
                initial, new Step(new Input(100, [Move(4.0125)], true), IssueUntil: 200, ExactPath: true, OnPath: true),
                At(200) with { Consume = true, IssueUntil = 400 }
            ]);
            foreach (double y in new[] { 0, .125 })
            {
                yield return new Scenario(y == 0 ? "G03-park" : "G03-vertical", windows,
                [
                    At(0, Create(), Plan(0, y: y)) with { IssueUntil = 200 }, At(199), At(200), At(201)
                ]);
            }

            foreach ((string label, long start, long end) in new (string, long, long)[]
            {
                ("min", 0, 1),
                ("wheel-wrap", (long)uint.MaxValue - 99, (long)uint.MaxValue + 101),
                ("max", long.MaxValue - 200, long.MaxValue)
            })
            {
                Step first = At(start, Create(), Plan(end: end)) with { IssueUntil = end };
                Step last = At(end) with { Consume = true };
                Step[] steps = start == 0 ? [first, last, At(2)] : [first, At(end - 1), last];
                yield return new Scenario($"G03-clock-{label}", windows with { StartTick = start }, steps);
            }
        }
    }
}

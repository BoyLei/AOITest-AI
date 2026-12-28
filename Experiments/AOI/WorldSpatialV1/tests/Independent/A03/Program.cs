using System;
using System.Collections.Generic;
using System.Text.Json;
using WorldSpatial.V1.Contracts;
using WorldSpatial.V1.MovementInput;

namespace Independent.A03
{
    /// <summary>A03 独立外部真值测试；按命令流自算权威快照与批内待办，经可撤故障边界驱动真实 MovementInputStore。</summary>
    internal static class Program
    {
        private static readonly HashSet<string> faults = new HashSet<string>
        {
            "none",
            "raw-sequence",
            "position-clears-plan",
            "motion-writes-pose",
            "ignore-invalidate",
            "latest-reason",
            "merge-generations",
            "swallow-roundtrip",
            "swallow-cross-boundary",
            "abort-commits",
            "publish-staged-early"
        };

        private static int checks;
        private static int errors;
        private static string fault = "none";

        private static void Check<T>(string id, T expected, T actual)
        {
            bool ok = EqualityComparer<T>.Default.Equals(expected, actual);
            checks++;
            if (!ok)
            {
                errors++;
            }

            Console.WriteLine(JsonSerializer.Serialize(new
            {
                kind = "assert",
                id,
                expected,
                actual,
                ok
            }));
        }

        public static int Main(string[] args)
        {
            if (args.Length > 1 || (args.Length == 1 && !faults.Contains(args[0])))
            {
                Console.Error.WriteLine("Usage: [none|raw-sequence|position-clears-plan|motion-writes-pose|ignore-invalidate|latest-reason|merge-generations|swallow-roundtrip|swallow-cross-boundary|abort-commits|publish-staged-early]");
                return 64;
            }

            fault = args.Length == 1 ? args[0] : "none";
            try
            {
                MergeAndIdle();
                PositionVersusMotion();
                ReasonPriorityAndLifecycle();
                SameSlotTwoGenerations();
                RoundTripBoundaryAndAbort();
                ValidationAndReadBoundaries();
            }
            catch (Exception exception)
            {
                Console.Error.WriteLine(exception);
                checks++;
                errors++;
                Console.WriteLine(JsonSerializer.Serialize(new
                {
                    kind = "assert",
                    id = "unexpected.exception",
                    expected = "no exception",
                    actual = exception.GetType().Name,
                    ok = false
                }));
            }

            Console.WriteLine(JsonSerializer.Serialize(new
            {
                kind = "result",
                suite = "A03",
                fault,
                checks,
                errors
            }));
            return errors == 0 ? 0 : 3;
        }

        private static ShapeConfig Box()
        {
            return new ShapeConfig(ShapeKind.Box, default, new Position(1, 1, 1), 0, 0);
        }

        private static ShapeConfig BigBox()
        {
            return new ShapeConfig(ShapeKind.Box, new Position(0.5, 0, 0), new Position(4, 2, 4), 0, 0);
        }

        private static Rotation QuarterTurnY()
        {
            double half = Math.Sqrt(0.5);
            return new Rotation(0, half, 0, half);
        }

        private static MotionPlan PlanOne()
        {
            return new MotionPlan(new Position(5, 0, -2), 80, 11, MotionTrust.GuaranteedLinear);
        }

        private static MotionPlan PlanTwo()
        {
            return new MotionPlan(new Position(-3, 0, 4), 120, 12, MotionTrust.InstantaneousOnly);
        }

        private static void AssertPending(Subject subject, Oracle oracle, EntityHandle handle, string id)
        {
            bool hasExpected = oracle.HasPending(handle);
            bool hasActual = subject.TryGetPending(handle, out PendingMaintenance actual);
            Check(id + ".present", hasExpected, hasActual);
            if (!hasExpected)
            {
                return;
            }

            ExpectedPendingItem expected = oracle.GetPending(handle);
            Check(id + ".reason", expected.Reason, actual.Reason);
            Check(id + ".alive", expected.Alive, actual.Alive);
            Check(id + ".state", expected.State, actual.State);
        }

        private static void AssertPublished(Subject subject, Oracle oracle, EntityHandle handle, string id)
        {
            bool hasExpected = oracle.HasCommitted(handle);
            bool hasActual = subject.TryGetPublished(handle, out EntitySnapshot actual);
            Check(id + ".present", hasExpected, hasActual);
            if (hasExpected)
            {
                Check(id + ".state", oracle.GetCommitted(handle), actual);
            }
        }

        private static void AssertLatest(Subject subject, Oracle oracle, EntityHandle handle, string id)
        {
            bool hasExpected = oracle.HasStaged(handle);
            bool hasActual = subject.TryGetLatest(handle, out EntitySnapshot actual);
            Check(id + ".present", hasExpected, hasActual);
            if (hasExpected)
            {
                Check(id + ".state", oracle.GetStaged(handle), actual);
            }
        }

        private static void AssertBatchView(Subject subject, Oracle oracle, string id)
        {
            Check(id + ".count", oracle.PendingCount, subject.PendingCount);
            if (oracle.PendingCount == 0)
            {
                return;
            }

            for (int i = 0; i < oracle.PendingCount; i++)
            {
                EntityHandle expected = oracle.Order[i];
                PendingMaintenance actual = subject.GetPending(i);
                Check(id + ".order." + i, expected, actual.Entity);
                Check(id + ".order.reason." + i, oracle.GetPending(expected).Reason, actual.Reason);
                Check(id + ".order.state." + i, oracle.GetPending(expected).State, actual.State);
            }
        }

        private static void Commit(Subject subject, Oracle oracle, string id)
        {
            subject.Commit();
            oracle.OnCommit();
            Check(id + ".pending.cleared", 0, subject.PendingCount);
        }

        private static void MergeAndIdle()
        {
            Subject subject = new Subject(new WorldSession(701, 13), fault);
            Oracle oracle = new Oracle();
            EntityHandle moved = subject.Create(101, new Position(1, 0, 1), Box());
            EntityHandle idle = subject.Create(102, new Position(9, 0, 9), Box());
            oracle.OnCreate(moved, 101, new Position(1, 0, 1), Box());
            oracle.OnCreate(idle, 102, new Position(9, 0, 9), Box());
            Check("create.a.valid", true, moved != default);
            Check("create.distinct", true, moved != default && idle != default && moved != idle);
            Check("create.pending.count", 2, subject.PendingCount);
            AssertPending(subject, oracle, moved, "create.moved");
            AssertPending(subject, oracle, idle, "create.idle");
            Check("create.published.absent", false, subject.TryFindById(101, out _));
            AssertLatest(subject, oracle, moved, "create.latest");
            Commit(subject, oracle, "create.commit");
            AssertPublished(subject, oracle, moved, "create.published.moved");
            AssertPublished(subject, oracle, idle, "create.published.idle");
            Check("create.lookup.moved", true, subject.TryFindById(101, out EntityHandle foundMoved) && foundMoved == moved);
            Check("create.lookup.idle", true, subject.TryFindById(102, out EntityHandle foundIdle) && foundIdle == idle);

            Check("write.first", WriteStatus.Queued, subject.SetPosition(moved, new Position(2, 0, 1)));
            oracle.OnSetPosition(moved, new Position(2, 0, 1));
            Check("write.second", WriteStatus.Queued, subject.SetPosition(moved, new Position(3, 0, 1)));
            oracle.OnSetPosition(moved, new Position(3, 0, 1));
            Check("write.third", WriteStatus.Queued, subject.SetPosition(moved, new Position(4, 0, 1)));
            oracle.OnSetPosition(moved, new Position(4, 0, 1));
            Check("merge.three.one", 1, subject.PendingCount);
            AssertPending(subject, oracle, moved, "merge.moved");
            Check("merge.idle.absent", false, subject.TryGetPending(idle, out _));
            AssertPublished(subject, oracle, moved, "merge.published.unchanged");
            AssertLatest(subject, oracle, moved, "merge.latest");

            PendingMaintenance[] empty = new PendingMaintenance[0];
            Check("copy.empty.capacity", false, subject.TryCopyPending(empty, out int required));
            Check("copy.empty.required", 1, required);
            PendingMaintenance[] exact = new PendingMaintenance[1];
            Check("copy.exact", true, subject.TryCopyPending(exact, out required));
            Check("copy.exact.required", 1, required);
            Check("copy.exact.value", subject.GetPending(0), exact[0]);
            bool threw = false;
            try
            {
                subject.GetPending(1);
            }
            catch (ArgumentOutOfRangeException)
            {
                threw = true;
            }

            Check("pending.index.out.of.range", true, threw);
            Commit(subject, oracle, "merge.commit");
            AssertPublished(subject, oracle, moved, "merge.published.final");
            AssertPublished(subject, oracle, idle, "merge.published.idle.final");
            AssertBatchView(subject, oracle, "merge.batch.view");

            Check("idle.frame.no.pending", 0, subject.PendingCount);
            Commit(subject, oracle, "idle.commit");
            AssertPublished(subject, oracle, moved, "idle.published.moved");
            AssertPublished(subject, oracle, idle, "idle.published.idle");
        }

        private static void PositionVersusMotion()
        {
            Subject subject = new Subject(new WorldSession(702, 13), fault);
            Oracle oracle = new Oracle();
            EntityHandle handle = subject.Create(150, new Position(4, 0, 1), Box());
            oracle.OnCreate(handle, 150, new Position(4, 0, 1), Box());
            Commit(subject, oracle, "distinct.create");

            Check("distinct.motion.queued", WriteStatus.Queued, subject.SetMotion(handle, PlanOne()));
            oracle.OnSetMotion(handle, PlanOne());
            Check("distinct.motion.reason", MaintenanceReason.Motion, subject.GetPending(0).Reason);
            Check("distinct.motion.keeps.pose", new Position(4, 0, 1), subject.GetPending(0).State.Position);
            Check("distinct.motion.pose.version", 1L, subject.GetPending(0).State.PoseVersion);
            Check("distinct.motion.plan", PlanOne(), subject.GetPending(0).State.MotionPlan);
            Check("distinct.position.queued", WriteStatus.Queued, subject.SetPosition(handle, new Position(6, 0, 1)));
            oracle.OnSetPosition(handle, new Position(6, 0, 1));
            PendingMaintenance merged = subject.GetPending(0);
            Check("distinct.position.count", 1, subject.PendingCount);
            Check("distinct.position.keeps.plan", true, merged.State.HasMotionPlan && merged.State.MotionPlan == PlanOne());
            Check("distinct.position.reason", MaintenanceReason.Motion, merged.Reason);
            Check("distinct.position.value", new Position(6, 0, 1), merged.State.Position);
            Check("distinct.position.pose.version", 2L, merged.State.PoseVersion);
            Check("distinct.position.shape.version", 1L, merged.State.ShapeVersion);
            Commit(subject, oracle, "distinct.commit.one");
            AssertPublished(subject, oracle, handle, "distinct.published.one");

            Check("distinct.plain.queued", WriteStatus.Queued, subject.SetPosition(handle, new Position(7, 0, 1)));
            oracle.OnSetPosition(handle, new Position(7, 0, 1));
            Check("distinct.plain.reason", MaintenanceReason.Position, subject.GetPending(0).Reason);
            Check("distinct.plain.keeps.plan", PlanOne(), subject.GetPending(0).State.MotionPlan);
            Commit(subject, oracle, "distinct.commit.two");
            AssertPublished(subject, oracle, handle, "distinct.published.two");

            Check("distinct.replace.queued", WriteStatus.Queued, subject.SetMotion(handle, PlanTwo()));
            oracle.OnSetMotion(handle, PlanTwo());
            Check("distinct.replace.reason", MaintenanceReason.Motion, subject.GetPending(0).Reason);
            Check("distinct.replace.keeps.pose", new Position(7, 0, 1), subject.GetPending(0).State.Position);
            Check("distinct.replace.pose.version", 3L, subject.GetPending(0).State.PoseVersion);
            Check("distinct.replace.plan", PlanTwo(), subject.GetPending(0).State.MotionPlan);
            Commit(subject, oracle, "distinct.commit.three");
            AssertPublished(subject, oracle, handle, "distinct.published.three");

            Check("forced.invalidate.queued", WriteStatus.Queued, subject.InvalidateMotion(handle));
            oracle.OnInvalidateMotion(handle);
            bool hasForced = subject.TryGetPending(handle, out PendingMaintenance forcedPending);
            Check("forced.plan.cleared", true, hasForced && !forcedPending.State.HasMotionPlan);
            Check("forced.reason", MaintenanceReason.ForcedChange, hasForced ? forcedPending.Reason : MaintenanceReason.None);
            Check("forced.pose.kept", new Position(7, 0, 1), hasForced ? forcedPending.State.Position : default);
            Check("forced.move.queued", WriteStatus.Queued, subject.SetPosition(handle, new Position(8, 0, 1)));
            oracle.OnSetPosition(handle, new Position(8, 0, 1));
            Check("forced.reason.kept", MaintenanceReason.ForcedChange, subject.GetPending(0).Reason);
            Check("forced.no.plan.restore", false, subject.GetPending(0).State.HasMotionPlan);
            Check("forced.moved.value", new Position(8, 0, 1), subject.GetPending(0).State.Position);
            Commit(subject, oracle, "forced.commit");
            AssertPublished(subject, oracle, handle, "forced.published");

            Check("distinct.noplan.move", WriteStatus.Queued, subject.SetPosition(handle, new Position(9, 0, 1)));
            oracle.OnSetPosition(handle, new Position(9, 0, 1));
            Check("distinct.noplan.reason", MaintenanceReason.Position, subject.GetPending(0).Reason);
            Check("distinct.noplan.stays.empty", false, subject.GetPending(0).State.HasMotionPlan);
            Commit(subject, oracle, "distinct.commit.four");
            AssertPublished(subject, oracle, handle, "distinct.published.four");
        }

        private static void ReasonPriorityAndLifecycle()
        {
            Subject subject = new Subject(new WorldSession(703, 13), fault);
            Oracle oracle = new Oracle();
            EntityHandle handle = subject.Create(201, new Position(1, 0, 1), Box());
            oracle.OnCreate(handle, 201, new Position(1, 0, 1), Box());
            Commit(subject, oracle, "priority.create");

            Check("priority.p1", WriteStatus.Queued, subject.SetPosition(handle, new Position(2, 0, 1)));
            oracle.OnSetPosition(handle, new Position(2, 0, 1));
            Check("priority.p1.reason", MaintenanceReason.Position, subject.GetPending(0).Reason);
            Check("priority.p2", WriteStatus.Queued, subject.SetShape(handle, BigBox()));
            oracle.OnSetShape(handle, BigBox());
            Check("priority.p2.reason", MaintenanceReason.Shape, subject.GetPending(0).Reason);
            Check("priority.p3", WriteStatus.Queued, subject.SetPosition(handle, new Position(3, 0, 1)));
            oracle.OnSetPosition(handle, new Position(3, 0, 1));
            Check("priority.p3.reason", MaintenanceReason.Shape, subject.GetPending(0).Reason);
            Check("priority.p4", WriteStatus.Queued, subject.SetOrientation(handle, QuarterTurnY()));
            oracle.OnSetOrientation(handle, QuarterTurnY());
            Check("priority.p4.reason", MaintenanceReason.Shape, subject.GetPending(0).Reason);
            Check("priority.p5", WriteStatus.Queued, subject.SetPosition(handle, new Position(4, 0, 1)));
            oracle.OnSetPosition(handle, new Position(4, 0, 1));
            Check("priority.p5.reason", MaintenanceReason.Shape, subject.GetPending(0).Reason);
            Check("priority.p6", WriteStatus.Queued, subject.InvalidateMotion(handle));
            oracle.OnInvalidateMotion(handle);
            Check("priority.p6.reason", MaintenanceReason.ForcedChange, subject.GetPending(0).Reason);
            Check("priority.p7", WriteStatus.Queued, subject.SetShape(handle, Box()));
            oracle.OnSetShape(handle, Box());
            Check("priority.p7.reason", MaintenanceReason.ForcedChange, subject.GetPending(0).Reason);
            Check("priority.p8", WriteStatus.Queued, subject.SetMotion(handle, PlanOne()));
            oracle.OnSetMotion(handle, PlanOne());
            Check("priority.p8.reason", MaintenanceReason.ForcedChange, subject.GetPending(0).Reason);
            Check("priority.p9", WriteStatus.Queued, subject.SetPosition(handle, new Position(5, 0, 1)));
            oracle.OnSetPosition(handle, new Position(5, 0, 1));
            Check("priority.forced.final", MaintenanceReason.ForcedChange, subject.GetPending(0).Reason);
            AssertPending(subject, oracle, handle, "priority.escalated");
            Commit(subject, oracle, "priority.escalated.commit");
            AssertPublished(subject, oracle, handle, "priority.escalated.published");

            Check("priority.desc.shape", WriteStatus.Queued, subject.SetShape(handle, BigBox()));
            oracle.OnSetShape(handle, BigBox());
            Check("priority.desc.forced", WriteStatus.Queued, subject.InvalidateMotion(handle));
            oracle.OnInvalidateMotion(handle);
            Check("priority.desc.move", WriteStatus.Queued, subject.SetPosition(handle, new Position(6, 0, 1)));
            oracle.OnSetPosition(handle, new Position(6, 0, 1));
            Check("priority.desc.reason", MaintenanceReason.ForcedChange, subject.GetPending(0).Reason);
            Commit(subject, oracle, "priority.desc.commit");
            AssertPublished(subject, oracle, handle, "priority.desc.published");

            EntityHandle spawned = subject.Create(202, new Position(0, 0, 0), Box());
            oracle.OnCreate(spawned, 202, new Position(0, 0, 0), Box());
            Check("priority.created.move", WriteStatus.Queued, subject.SetPosition(spawned, new Position(1, 0, 2)));
            oracle.OnSetPosition(spawned, new Position(1, 0, 2));
            Check("priority.created.kept", MaintenanceReason.Created, subject.GetPending(0).Reason);
            Check("priority.created.queued", WriteStatus.Queued, subject.SetPosition(handle, new Position(7, 0, 1)));
            oracle.OnSetPosition(handle, new Position(7, 0, 1));
            AssertBatchView(subject, oracle, "priority.lifecycle.batch");
            Commit(subject, oracle, "priority.lifecycle.create.commit");
            AssertPublished(subject, oracle, spawned, "priority.lifecycle.create.published");
            AssertPublished(subject, oracle, handle, "priority.lifecycle.create.survivor");

            Check("lifecycle.remove", WriteStatus.Queued, subject.Remove(spawned));
            oracle.OnRemove(spawned);
            AssertPending(subject, oracle, spawned, "lifecycle.removed");
            Check("lifecycle.dead.position", WriteStatus.InvalidHandle, subject.SetPosition(spawned, default));
            Check("lifecycle.dead.orientation", WriteStatus.InvalidHandle, subject.SetOrientation(spawned, Rotation.Identity));
            Check("lifecycle.dead.shape", WriteStatus.InvalidHandle, subject.SetShape(spawned, Box()));
            Check("lifecycle.dead.motion", WriteStatus.InvalidHandle, subject.SetMotion(spawned, PlanOne()));
            Check("lifecycle.dead.invalidate", WriteStatus.InvalidHandle, subject.InvalidateMotion(spawned));
            Check("lifecycle.dead.remove", WriteStatus.InvalidHandle, subject.Remove(spawned));
            AssertPending(subject, oracle, spawned, "lifecycle.dead.unchanged");
            bool foundBefore = subject.TryFindById(202, out EntityHandle stillFound);
            Check("lifecycle.lookup.before.commit.exists", true, foundBefore);
            Check("lifecycle.lookup.before.commit", spawned, stillFound);
            Commit(subject, oracle, "lifecycle.commit");
            Check("lifecycle.lookup.after.commit", false, subject.TryFindById(202, out _));
            Check("lifecycle.published.absent", false, subject.TryGetPublished(spawned, out _));
            Check("lifecycle.latest.absent", false, subject.TryGetLatest(spawned, out _));
            AssertPublished(subject, oracle, handle, "lifecycle.published.survivor");
        }

        private static void SameSlotTwoGenerations()
        {
            Subject subject = new Subject(new WorldSession(704, 13), fault);
            Oracle oracle = new Oracle();
            EntityHandle first = subject.Create(301, new Position(1, 0, 0), Box());
            oracle.OnCreate(first, 301, new Position(1, 0, 0), Box());
            Commit(subject, oracle, "gen.create");
            Check("gen.first.move", WriteStatus.Queued, subject.SetPosition(first, new Position(2, 0, 0)));
            oracle.OnSetPosition(first, new Position(2, 0, 0));
            Commit(subject, oracle, "gen.first.move.commit");

            Check("gen.remove.first", WriteStatus.Queued, subject.Remove(first));
            oracle.OnRemove(first);
            EntityHandle second = subject.Create(301, new Position(8, 0, 0), Box());
            oracle.OnCreate(second, 301, new Position(8, 0, 0), Box());
            Check("gen.same.slot", true, second != default && second != first && second.Slot == first.Slot && second.Generation > first.Generation);
            Check("gen.pending.count", 2, subject.PendingCount);
            AssertPending(subject, oracle, first, "gen.old.pending");
            AssertPending(subject, oracle, second, "gen.new.pending");
            Check("gen.new.move", WriteStatus.Queued, subject.SetPosition(second, new Position(9, 0, 0)));
            oracle.OnSetPosition(second, new Position(9, 0, 0));
            Check("gen.pending.count.after.move", 2, subject.PendingCount);
            AssertPending(subject, oracle, first, "gen.old.pending.unmoved");
            AssertPending(subject, oracle, second, "gen.new.pending.moved");

            Check("gen.old.setposition", WriteStatus.InvalidHandle, subject.SetPosition(first, new Position(5, 0, 0)));
            Check("gen.old.setorientation", WriteStatus.InvalidHandle, subject.SetOrientation(first, Rotation.Identity));
            Check("gen.old.setshape", WriteStatus.InvalidHandle, subject.SetShape(first, Box()));
            Check("gen.old.setmotion", WriteStatus.InvalidHandle, subject.SetMotion(first, PlanOne()));
            Check("gen.old.invalidate", WriteStatus.InvalidHandle, subject.InvalidateMotion(first));
            Check("gen.old.remove", WriteStatus.InvalidHandle, subject.Remove(first));
            AssertPending(subject, oracle, first, "gen.old.pending.still.removed");
            Check("gen.lookup.before.commit", true, subject.TryFindById(301, out EntityHandle oldFound) && oldFound == first);
            AssertPublished(subject, oracle, first, "gen.old.published");
            Check("gen.new.published.absent", false, subject.TryGetPublished(second, out _));
            AssertLatest(subject, oracle, second, "gen.new.latest");
            Check("gen.old.latest.absent", false, subject.TryGetLatest(first, out _));
            Commit(subject, oracle, "gen.commit");
            Check("gen.lookup.after.commit", true, subject.TryFindById(301, out EntityHandle newFound) && newFound == second);
            Check("gen.old.published.gone", false, subject.TryGetPublished(first, out _));
            Check("gen.old.pending.gone", false, subject.TryGetPending(first, out _));
            AssertPublished(subject, oracle, second, "gen.new.published");
            Check("gen.old.write.after.commit", WriteStatus.InvalidHandle, subject.SetPosition(first, new Position(11, 0, 0)));
            Check("gen.new.write.after.commit", WriteStatus.Queued, subject.SetPosition(second, new Position(10, 0, 0)));
            oracle.OnSetPosition(second, new Position(10, 0, 0));
            Commit(subject, oracle, "gen.new.move.commit");
            AssertPublished(subject, oracle, second, "gen.new.published.moved");

            Subject foreignWorld = new Subject(new WorldSession(804, 13), fault);
            Subject foreignSession = new Subject(new WorldSession(704, 14), fault);
            EntityHandle foreignHandle = foreignWorld.Create(301, default, Box());
            EntityHandle sessionHandle = foreignSession.Create(301, default, Box());
            foreignWorld.Commit();
            foreignSession.Commit();
            Check("gen.scope.world", WriteStatus.InvalidHandle, subject.SetPosition(foreignHandle, default));
            Check("gen.scope.session", WriteStatus.InvalidHandle, subject.SetPosition(sessionHandle, default));
            Check("gen.scope.default", WriteStatus.InvalidHandle, subject.SetPosition(default, default));
            Check("gen.scope.forged", WriteStatus.InvalidHandle, subject.SetPosition(second with { Generation = second.Generation + 500 }, default));
        }

        private static void RoundTripBoundaryAndAbort()
        {
            Subject subject = new Subject(new WorldSession(705, 13), fault);
            Oracle oracle = new Oracle();
            EntityHandle handle = subject.Create(401, new Position(1, 0, 0), Box());
            oracle.OnCreate(handle, 401, new Position(1, 0, 0), Box());
            Commit(subject, oracle, "roundtrip.create");

            Check("roundtrip.out", WriteStatus.Queued, subject.SetPosition(handle, new Position(2, 0, 0)));
            oracle.OnSetPosition(handle, new Position(2, 0, 0));
            Check("roundtrip.back", WriteStatus.Queued, subject.SetPosition(handle, new Position(1, 0, 0)));
            oracle.OnSetPosition(handle, new Position(1, 0, 0));
            Check("roundtrip.pending.count", 1, subject.PendingCount);
            AssertPending(subject, oracle, handle, "roundtrip.pending");
            AssertPublished(subject, oracle, handle, "roundtrip.before.commit");
            Commit(subject, oracle, "roundtrip.commit");
            AssertPublished(subject, oracle, handle, "roundtrip.published");
            Check("roundtrip.published.version", 3L, subject.TryGetPublished(handle, out EntitySnapshot afterRoundTrip) ? afterRoundTrip.PoseVersion : -1L);

            Check("boundary.samevalue.write", WriteStatus.Queued, subject.SetPosition(handle, new Position(1, 0, 0)));
            oracle.OnSetPosition(handle, new Position(1, 0, 0));
            Check("boundary.samevalue.pending", 1, subject.PendingCount);
            Check("boundary.samevalue.version", 4L, subject.GetPending(0).State.PoseVersion);
            Commit(subject, oracle, "boundary.samevalue.commit");
            AssertPublished(subject, oracle, handle, "boundary.first.published");
            Check("boundary.first.published.version", 4L, subject.TryGetPublished(handle, out EntitySnapshot afterBoundary) ? afterBoundary.PoseVersion : -1L);

            Check("boundary.next.batch", WriteStatus.Queued, subject.SetPosition(handle, new Position(3, 0, 0)));
            oracle.OnSetPosition(handle, new Position(3, 0, 0));
            Commit(subject, oracle, "boundary.next.commit");
            AssertPublished(subject, oracle, handle, "boundary.next.published");
            Check("boundary.shape.write", WriteStatus.Queued, subject.SetShape(handle, BigBox()));
            oracle.OnSetShape(handle, BigBox());
            Check("boundary.move.write", WriteStatus.Queued, subject.SetPosition(handle, new Position(4, 0, 0)));
            oracle.OnSetPosition(handle, new Position(4, 0, 0));
            Commit(subject, oracle, "boundary.continuous.commit");
            AssertPublished(subject, oracle, handle, "boundary.continuous.published");

            Check("abort.move", WriteStatus.Queued, subject.SetPosition(handle, new Position(9, 0, 0)));
            oracle.OnSetPosition(handle, new Position(9, 0, 0));
            Check("abort.shape", WriteStatus.Queued, subject.SetShape(handle, Box()));
            oracle.OnSetShape(handle, Box());
            Check("abort.motion", WriteStatus.Queued, subject.SetMotion(handle, PlanTwo()));
            oracle.OnSetMotion(handle, PlanTwo());
            EntityHandle transient = subject.Create(402, new Position(0, 0, 0), Box());
            oracle.OnCreate(transient, 402, new Position(0, 0, 0), Box());
            Check("abort.transient.valid", true, transient != default);
            AssertLatest(subject, oracle, handle, "abort.staged");
            subject.AbortPending();
            oracle.OnAbort();
            Check("abort.pending.cleared", 0, subject.PendingCount);
            AssertLatest(subject, oracle, handle, "abort.restored");
            Check("abort.restored.position", new Position(4, 0, 0), subject.TryGetLatest(handle, out EntitySnapshot restored) ? restored.Position : default);
            Check("abort.restored.versions", true, restored.PoseVersion == 6 && restored.ShapeVersion == 2 && !restored.HasMotionPlan);
            AssertPublished(subject, oracle, handle, "abort.published.unchanged");
            Check("abort.transient.dead", false, subject.TryGetLatest(transient, out _));
            Check("abort.transient.unwritable", WriteStatus.InvalidHandle, subject.SetPosition(transient, default));
            Check("abort.lookup.absent", false, subject.TryFindById(402, out _));
            EntityHandle respawn = subject.Create(402, new Position(1, 0, 1), Box());
            oracle.OnCreate(respawn, 402, new Position(1, 0, 1), Box());
            Check("abort.generation.not.reissued", true, respawn != default && respawn.Generation > transient.Generation);
            Commit(subject, oracle, "abort.respawn.commit");
            Check("abort.lookup.respawn", true, subject.TryFindById(402, out EntityHandle foundRespawn) && foundRespawn == respawn);
            Check("abort.old.transient.still.dead", WriteStatus.InvalidHandle, subject.SetPosition(transient, default));
        }

        private static void ValidationAndReadBoundaries()
        {
            Subject subject = new Subject(new WorldSession(706, 13), fault);
            Oracle oracle = new Oracle();
            EntityHandle first = subject.Create(501, new Position(1, 0, 1), Box());
            EntityHandle second = subject.Create(502, new Position(2, 0, 2), Box());
            oracle.OnCreate(first, 501, new Position(1, 0, 1), Box());
            oracle.OnCreate(second, 502, new Position(2, 0, 2), Box());
            Commit(subject, oracle, "validation.create");

            Check("validation.nan.x", WriteStatus.InvalidInput, subject.SetPosition(first, new Position(double.NaN, 0, 0)));
            Check("validation.inf.y", WriteStatus.InvalidInput, subject.SetPosition(first, new Position(0, double.PositiveInfinity, 0)));
            Check("validation.inf.z", WriteStatus.InvalidInput, subject.SetPosition(first, new Position(0, 0, double.NegativeInfinity)));
            Check("validation.zero.rotation", WriteStatus.InvalidInput, subject.SetOrientation(first, default));
            Check("validation.ununit.rotation", WriteStatus.InvalidInput, subject.SetOrientation(first, new Rotation(0, 0, 0, 2)));
            Check("validation.nan.rotation", WriteStatus.InvalidInput, subject.SetOrientation(first, new Rotation(double.NaN, 0, 0, 1)));
            Check("validation.shape.kind", WriteStatus.InvalidInput, subject.SetShape(first, new ShapeConfig((ShapeKind)99, default, new Position(1, 1, 1), 0, 0)));
            Check("validation.shape.size", WriteStatus.InvalidInput, subject.SetShape(first, new ShapeConfig(ShapeKind.Box, default, new Position(0, 1, 1), 0, 0)));
            Check("validation.shape.sphere", WriteStatus.InvalidInput, subject.SetShape(first, new ShapeConfig(ShapeKind.Sphere, default, default, 0, 0)));
            Check("validation.shape.capsule", WriteStatus.InvalidInput, subject.SetShape(first, new ShapeConfig(ShapeKind.Capsule, default, default, 1, 0)));
            Check("validation.motion.velocity", WriteStatus.InvalidInput, subject.SetMotion(first, new MotionPlan(new Position(double.NaN, 0, 0), 10, 1)));
            Check("validation.motion.tick", WriteStatus.InvalidInput, subject.SetMotion(first, new MotionPlan(default, -1, 1)));
            Check("validation.motion.trust", WriteStatus.InvalidInput, subject.SetMotion(first, new MotionPlan(default, 10, 1, (MotionTrust)9)));
            Check("validation.no.pending", 0, subject.PendingCount);
            AssertPublished(subject, oracle, first, "validation.published.unchanged");
            Check("validation.handle.before.input", WriteStatus.InvalidHandle, subject.SetPosition(default, new Position(double.NaN, 0, 0)));
            Check("validation.create.nan", true, subject.Create(503, new Position(double.NaN, 0, 0), Box()) == default);
            Check("validation.create.shape", true, subject.Create(503, default, new ShapeConfig(ShapeKind.Sphere, default, default, 0, 0)) == default);
            Check("validation.create.duplicate", true, subject.Create(501, default, Box()) == default);
            Check("validation.no.pending.after.create", 0, subject.PendingCount);

            Check("validation.batch.p1", WriteStatus.Queued, subject.SetPosition(first, new Position(3, 0, 1)));
            oracle.OnSetPosition(first, new Position(3, 0, 1));
            Check("validation.batch.o2", WriteStatus.Queued, subject.SetOrientation(second, QuarterTurnY()));
            oracle.OnSetOrientation(second, QuarterTurnY());
            Check("validation.batch.p1.again", WriteStatus.Queued, subject.SetPosition(first, new Position(4, 0, 1)));
            oracle.OnSetPosition(first, new Position(4, 0, 1));
            Check("validation.batch.s2", WriteStatus.Queued, subject.SetShape(second, BigBox()));
            oracle.OnSetShape(second, BigBox());
            AssertBatchView(subject, oracle, "validation.batch.view");

            PendingMaintenance[] small = new PendingMaintenance[1];
            Check("validation.copy.small", false, subject.TryCopyPending(small, out int required));
            Check("validation.copy.required", 2, required);
            Check("validation.copy.untouched", default(PendingMaintenance), small[0]);
            PendingMaintenance[] exact = new PendingMaintenance[2];
            Check("validation.copy.exact", true, subject.TryCopyPending(exact, out required));
            Check("validation.copy.exact.required", 2, required);
            Check("validation.copy.order.first", first, exact[0].Entity);
            Check("validation.copy.order.second", second, exact[1].Entity);
            Commit(subject, oracle, "validation.commit");
            AssertPublished(subject, oracle, first, "validation.published.first");
            AssertPublished(subject, oracle, second, "validation.published.second");
        }
    }

    /// <summary>在真实产品写入边界处注入可撤故障；none 模式完全直通，不构造替身世界。</summary>
    internal sealed class Subject
    {
        private readonly MovementInputStore live;
        private readonly string fault;
        private readonly List<PendingMaintenance> extraPending = new List<PendingMaintenance>();
        private readonly Dictionary<EntityHandle, MaintenanceReason> reasonOverride = new Dictionary<EntityHandle, MaintenanceReason>();
        private int commitCount;

        public Subject(WorldSession owner, string fault)
        {
            this.fault = fault;
            live = new MovementInputStore(owner, 4, long.MaxValue);
        }

        public int PendingCount => live.PendingCount + extraPending.Count;

        public EntityHandle Create(long entityId, Position position, ShapeConfig shape)
        {
            EntityHandle handle = live.Create(entityId, position, shape);
            if (handle != default)
            {
                OverrideReason(handle, MaintenanceReason.Created);
            }

            return handle;
        }

        public WriteStatus Remove(EntityHandle handle)
        {
            WriteStatus status = live.Remove(handle);
            if (status == WriteStatus.Queued)
            {
                OverrideReason(handle, MaintenanceReason.Removed);
            }

            return status;
        }

        public WriteStatus SetPosition(EntityHandle handle, Position position)
        {
            WriteStatus status = live.SetPosition(handle, position);
            if (status == WriteStatus.Queued)
            {
                OverrideReason(handle, MaintenanceReason.Position);
                if (fault == "position-clears-plan")
                {
                    live.InvalidateMotion(handle);
                }

                if (fault == "raw-sequence" && live.TryGetPending(handle, out PendingMaintenance item))
                {
                    extraPending.Add(item);
                }
            }

            return status;
        }

        public WriteStatus SetOrientation(EntityHandle handle, Rotation orientation)
        {
            WriteStatus status = live.SetOrientation(handle, orientation);
            if (status == WriteStatus.Queued)
            {
                OverrideReason(handle, MaintenanceReason.Orientation);
            }

            return status;
        }

        public WriteStatus SetShape(EntityHandle handle, ShapeConfig shape)
        {
            WriteStatus status = live.SetShape(handle, shape);
            if (status == WriteStatus.Queued)
            {
                OverrideReason(handle, MaintenanceReason.Shape);
            }

            return status;
        }

        public WriteStatus SetMotion(EntityHandle handle, MotionPlan plan)
        {
            WriteStatus status = live.SetMotion(handle, plan);
            if (status == WriteStatus.Queued)
            {
                OverrideReason(handle, MaintenanceReason.Motion);
                if (fault == "motion-writes-pose")
                {
                    live.SetPosition(handle, plan.VelocityPerSecond);
                }
            }

            return status;
        }

        public WriteStatus InvalidateMotion(EntityHandle handle)
        {
            if (fault == "ignore-invalidate")
            {
                return live.TryGetLatest(handle, out _) ? WriteStatus.Queued : WriteStatus.InvalidHandle;
            }

            WriteStatus status = live.InvalidateMotion(handle);
            if (status == WriteStatus.Queued)
            {
                OverrideReason(handle, MaintenanceReason.ForcedChange);
            }

            return status;
        }

        public PendingMaintenance GetPending(int index)
        {
            if (fault == "raw-sequence")
            {
                int liveCount = live.PendingCount;
                if (index < liveCount)
                {
                    return Adjust(live.GetPending(index));
                }

                return extraPending[index - liveCount];
            }

            return Adjust(live.GetPending(index));
        }

        public bool TryGetPending(EntityHandle handle, out PendingMaintenance item)
        {
            if (fault == "merge-generations")
            {
                for (int i = live.PendingCount - 1; i >= 0; i--)
                {
                    PendingMaintenance candidate = live.GetPending(i);
                    if (candidate.Entity.Slot == handle.Slot)
                    {
                        item = candidate;
                        return true;
                    }
                }

                item = default;
                return false;
            }

            bool found = live.TryGetPending(handle, out item);
            if (found)
            {
                item = Adjust(item);
            }

            if (fault == "raw-sequence")
            {
                foreach (PendingMaintenance extra in extraPending)
                {
                    if (extra.Entity == handle)
                    {
                        item = extra;
                        return true;
                    }
                }
            }

            return found;
        }

        public bool TryCopyPending(Span<PendingMaintenance> destination, out int required)
        {
            required = PendingCount;
            if (destination.Length < required)
            {
                return false;
            }

            for (int i = 0; i < required; i++)
            {
                destination[i] = GetPending(i);
            }

            return true;
        }

        public bool TryFindById(long entityId, out EntityHandle handle)
        {
            return live.TryFindById(entityId, out handle);
        }

        public bool TryGetPublished(EntityHandle handle, out EntitySnapshot state)
        {
            if (fault == "publish-staged-early")
            {
                return live.TryGetLatest(handle, out state);
            }

            return live.TryGetPublished(handle, out state);
        }

        public bool TryGetLatest(EntityHandle handle, out EntitySnapshot state)
        {
            return live.TryGetLatest(handle, out state);
        }

        public void Commit()
        {
            commitCount++;
            if ((fault == "swallow-cross-boundary" && commitCount == 2) ||
                (fault == "swallow-roundtrip" && IsNetRoundTrip()))
            {
                live.AbortPending();
                ClearFaultState();
                return;
            }

            live.Commit();
            ClearFaultState();
        }

        public void AbortPending()
        {
            if (fault == "abort-commits")
            {
                live.Commit();
            }
            else
            {
                live.AbortPending();
            }

            ClearFaultState();
        }

        private bool IsNetRoundTrip()
        {
            if (fault != "swallow-roundtrip" || live.PendingCount != 1)
            {
                return false;
            }

            PendingMaintenance item = live.GetPending(0);
            return item.Reason == MaintenanceReason.Position &&
                live.TryGetPublished(item.Entity, out EntitySnapshot published) &&
                published.Position == item.State.Position;
        }

        private void OverrideReason(EntityHandle handle, MaintenanceReason reason)
        {
            if (fault == "latest-reason")
            {
                reasonOverride[handle] = reason;
            }
        }

        private PendingMaintenance Adjust(PendingMaintenance item)
        {
            if (fault == "latest-reason" && reasonOverride.TryGetValue(item.Entity, out MaintenanceReason reason))
            {
                return item with { Reason = reason };
            }

            return item;
        }

        private void ClearFaultState()
        {
            extraPending.Clear();
            reasonOverride.Clear();
        }
    }

    /// <summary>独立外部真值模型；只由测试命令流计算已发布快照、最新真实值与合并原因，不查询产品内部状态。</summary>
    internal sealed class Oracle
    {
        private readonly Dictionary<EntityHandle, EntitySnapshot> committed = new Dictionary<EntityHandle, EntitySnapshot>();
        private readonly Dictionary<EntityHandle, EntitySnapshot> staged = new Dictionary<EntityHandle, EntitySnapshot>();
        private readonly Dictionary<EntityHandle, long> businessIds = new Dictionary<EntityHandle, long>();
        private readonly Dictionary<EntityHandle, ExpectedPendingItem> pending = new Dictionary<EntityHandle, ExpectedPendingItem>();
        private readonly List<EntityHandle> order = new List<EntityHandle>();
        private readonly Dictionary<long, EntityHandle> committedById = new Dictionary<long, EntityHandle>();

        public int PendingCount => pending.Count;

        public List<EntityHandle> Order => order;

        public bool HasPending(EntityHandle handle)
        {
            return pending.ContainsKey(handle);
        }

        public ExpectedPendingItem GetPending(EntityHandle handle)
        {
            return pending[handle];
        }

        public bool HasCommitted(EntityHandle handle)
        {
            return committed.ContainsKey(handle);
        }

        public EntitySnapshot GetCommitted(EntityHandle handle)
        {
            return committed[handle];
        }

        public bool HasStaged(EntityHandle handle)
        {
            return staged.ContainsKey(handle);
        }

        public EntitySnapshot GetStaged(EntityHandle handle)
        {
            return staged[handle];
        }

        public void OnCreate(EntityHandle handle, long entityId, Position position, ShapeConfig shape)
        {
            EntitySnapshot state = new EntitySnapshot(position, Rotation.Identity, shape, false, default, 1, 1);
            businessIds[handle] = entityId;
            staged[handle] = state;
            Record(handle, MaintenanceReason.Created, true, state);
        }

        public void OnRemove(EntityHandle handle)
        {
            EntitySnapshot last = staged[handle];
            staged.Remove(handle);
            Record(handle, MaintenanceReason.Removed, false, last);
        }

        public void OnSetPosition(EntityHandle handle, Position position)
        {
            EntitySnapshot previous = staged[handle];
            EntitySnapshot state = previous with { Position = position, PoseVersion = previous.PoseVersion + 1 };
            staged[handle] = state;
            Record(handle, MaintenanceReason.Position, true, state);
        }

        public void OnSetOrientation(EntityHandle handle, Rotation orientation)
        {
            EntitySnapshot previous = staged[handle];
            EntitySnapshot state = previous with { Orientation = orientation, PoseVersion = previous.PoseVersion + 1 };
            staged[handle] = state;
            Record(handle, MaintenanceReason.Orientation, true, state);
        }

        public void OnSetShape(EntityHandle handle, ShapeConfig shape)
        {
            EntitySnapshot previous = staged[handle];
            EntitySnapshot state = previous with { Shape = shape, ShapeVersion = previous.ShapeVersion + 1 };
            staged[handle] = state;
            Record(handle, MaintenanceReason.Shape, true, state);
        }

        public void OnSetMotion(EntityHandle handle, MotionPlan plan)
        {
            EntitySnapshot previous = staged[handle];
            EntitySnapshot state = previous with { HasMotionPlan = true, MotionPlan = plan };
            staged[handle] = state;
            Record(handle, MaintenanceReason.Motion, true, state);
        }

        public void OnInvalidateMotion(EntityHandle handle)
        {
            EntitySnapshot previous = staged[handle];
            EntitySnapshot state = previous with { HasMotionPlan = false, MotionPlan = default };
            staged[handle] = state;
            Record(handle, MaintenanceReason.ForcedChange, true, state);
        }

        public void OnCommit()
        {
            committed.Clear();
            committedById.Clear();
            foreach (KeyValuePair<EntityHandle, EntitySnapshot> item in staged)
            {
                committed[item.Key] = item.Value;
                committedById[businessIds[item.Key]] = item.Key;
            }

            pending.Clear();
            order.Clear();
        }

        public void OnAbort()
        {
            staged.Clear();
            foreach (KeyValuePair<EntityHandle, EntitySnapshot> item in committed)
            {
                staged[item.Key] = item.Value;
            }

            pending.Clear();
            order.Clear();
        }

        private static int Rank(MaintenanceReason reason)
        {
            switch (reason)
            {
                case MaintenanceReason.None:
                    return 0;
                case MaintenanceReason.Position:
                    return 1;
                case MaintenanceReason.Motion:
                    return 2;
                case MaintenanceReason.Orientation:
                    return 3;
                case MaintenanceReason.Shape:
                    return 4;
                case MaintenanceReason.ForcedChange:
                    return 5;
                case MaintenanceReason.Created:
                    return 6;
                case MaintenanceReason.Removed:
                    return 7;
                default:
                    throw new InvalidOperationException("unknown reason");
            }
        }

        private void Record(EntityHandle handle, MaintenanceReason reason, bool alive, EntitySnapshot state)
        {
            if (pending.TryGetValue(handle, out ExpectedPendingItem previous))
            {
                MaintenanceReason merged = Rank(reason) > Rank(previous.Reason) ? reason : previous.Reason;
                pending[handle] = new ExpectedPendingItem(merged, alive, state);
                return;
            }

            pending[handle] = new ExpectedPendingItem(reason, alive, state);
            order.Add(handle);
        }
    }

    /// <summary>待维护项的外部真值：优先原因、存活性与合并后的最新真实值。</summary>
    internal readonly struct ExpectedPendingItem
    {
        public ExpectedPendingItem(MaintenanceReason reason, bool alive, EntitySnapshot state)
        {
            Reason = reason;
            Alive = alive;
            State = state;
        }

        public MaintenanceReason Reason { get; }

        public bool Alive { get; }

        public EntitySnapshot State { get; }
    }
}

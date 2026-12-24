using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Security.Cryptography;
using WorldSpatial.V1.Contracts;
using WorldSpatial.V1.DynamicBackend.FatRegion;
using WorldSpatial.V1.Geometry;
using WorldSpatial.V1.Membership.Delta;
using WorldSpatial.V1.Ports;

namespace WorldSpatial.T04.G01.Independent
{
    /// <summary>G01作者小模块验证：真实A08首写账及局部故障回滚，非G02/G06和最终宿主原子性。</summary>
    internal static class Program
    {
        private static readonly ShapeConfig shape = new(ShapeKind.Box, default, new Position(0.5, 0.5, 0.5), 0, 0);
        private static readonly CellKey west = new(IndexLayer.Coarse, 0, 0);
        private static readonly CellKey east = new(IndexLayer.Coarse, 1, 0);
        private static readonly HashSet<string> labels = new(StringComparer.Ordinal);
        private static int checkedCount;
        private static int failed;
        private static int errors;
        private static long worldId = 19500;

        private static int Main(string[] args)
        {
            if (args.Length != 0)
            {
                Console.Error.WriteLine("REJECT G01.ARGUMENT");
                return 2;
            }

            Assembly assembly = typeof(FatRegionBackend).Assembly;
            Console.WriteLine("A08_DLL " + assembly.Location);
            Console.WriteLine("A08_SHA256 " + Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(assembly.Location))).ToLowerInvariant());
            Run("COMPLETE", Complete);
            Run("SAME_GRID_FAULT", SameGridFault);
            Run("CROSS_GRID_FAULT", CrossGridFault);
            Run("LIFECYCLE", Lifecycle);
            Run("EMPTY_GUARDS", EmptyGuards);
            Console.WriteLine("SUMMARY assertions=" + (checkedCount + failed) + " passed=" + checkedCount
                + " failures=" + failed + " errors=" + errors);
            return errors != 0 ? 3 : failed != 0 ? 1 : 0;
        }

        private static void Run(string name, Action test)
        {
            Console.WriteLine("CASE " + name);
            try
            {
                test();
            }
            catch (AssertionFailure)
            {
                // 每个小世界分开，收集真实错误，不因第一组失败隐藏其他分支。
            }
            catch (Exception error)
            {
                errors++;
                Console.Error.WriteLine("UNEXPECTED " + name + ": " + error);
            }
        }

        private static void Complete()
        {
            var c = new Context("COMPLETE", 4);
            c.Begin();
            FatRegionResult forward = c.Backend.ApplyMotion(c.Entity, Plan(5, 1), 0);
            Check(c, "FORWARD_EXPANSION", forward.Outcome == FatRegionOutcome.Expanded && BoundsX(forward.FatBounds, 3.5, 5.25)
                && forward.AddedCells == 0 && forward.RemovedCells == 0 && forward.Reservation.DueTick == 200);
            FatRegionResult reverse = c.Backend.ApplyMotion(c.Entity, Plan(-5, 2), 0);
            Check(c, "REVERSE_EXPANSION", reverse.Outcome == FatRegionOutcome.Expanded && BoundsX(reverse.FatBounds, 2.75, 5.25)
                && reverse.Reservation.Revision > forward.Reservation.Revision && reverse.AddedCells == 0 && reverse.RemovedCells == 0);
            Check(c, "NO_PREMATURE_GRID", Cells(c.Read(c.Entity), west) && Members(c, west, c.Entity, c.Neighbor)
                && Members(c, east) && c.Index.Version == c.InitialIndexVersion && c.JournalCount == 1);
            FatRegionResult crossing = c.Backend.ApplyActual(c.Entity, Pose(c.Entity, 12, 2), shape, 50);
            FatRegionSnapshot afterCross = c.Read(c.Entity);
            Check(c, "REAL_CROSSING", crossing.Outcome == FatRegionOutcome.Rebuilt && crossing.AddedCells == 1 && crossing.RemovedCells == 1
                && Cells(afterCross, east) && BoundsX(afterCross.TightBounds, 11.75, 12.25)
                && Members(c, east, c.Entity) && Members(c, west, c.Neighbor));
            Check(c, "ORIGINAL_REFS_REPLACED", !ReferenceEquals(c.OldCells, c.CellSet(c.Entity))
                && !ReferenceEquals(c.OldOrdered, c.CellArray(c.Entity)) && c.JournalCount == 1);
            Check(c, "COUNT_REAL_WRITES", c.Backend.RebuildCount == c.InitialCounts.Rebuild + 1
                && c.Backend.RecheckCount == c.InitialCounts.Recheck + 1 && c.Backend.ExpansionCount >= c.InitialCounts.Expansion + 2);
            var committedCounters = Counts(c.Backend);
            c.Complete();
            Check(c, "COMPLETE_RETAINS", EqualSnapshot(afterCross, c.Read(c.Entity)) && Counts(c.Backend) == committedCounters
                && c.JournalCount == 0 && c.Backend.IsReservationCurrent(afterCross.Reservation) && !c.Backend.IsReservationCurrent(c.Old.Reservation));
            Check(c, "NEIGHBOR_UNTOUCHED", c.NeighborOriginal());
            c.Begin();
            FatRegionResult sample = c.Backend.ApplyActual(c.Entity, Pose(c.Entity, 12.01, 3), shape, 51);
            Check(c, "SAMPLE_CREATES_ONE_FRONT", sample.Outcome == FatRegionOutcome.Retained && c.JournalCount == 1
                && c.Read(c.Entity).Pose.PoseVersion == 3);
            c.Rollback();
            Check(c, "LATER_ROLLBACK_TO_COMMIT", EqualSnapshot(afterCross, c.Read(c.Entity)) && c.JournalCount == 0
                && Counts(c.Backend) == committedCounters && Members(c, east, c.Entity));
        }

        private static void SameGridFault()
        {
            var c = new Context("SAME_GRID_FAULT", 2);
            c.Begin();
            FatRegionResult motion = c.Backend.ApplyMotion(c.Entity, Plan(2, 1), 0);
            Check(c, "PREVIOUS_REAL_EXPANSION", motion.Outcome == FatRegionOutcome.Expanded && c.JournalCount == 1
                && BoundsX(motion.FatBounds, 1.5, 2.65) && c.Backend.ExpansionCount == c.InitialCounts.Expansion + 1);
            FatReservation changed = motion.Reservation;
            int hits = 0;
            c.Hook(phase =>
            {
                if (phase == "actual-fat")
                {
                    hits++;
                    FatRegionSnapshot changedState = c.Read(c.Entity);
                    Check(c, "ACTUAL_FAT_CHANGED_BEFORE_THROW", BoundsX(changedState.FatBounds, 3.5, 4.5)
                        && BoundsX(changedState.TightBounds, 3.75, 4.25) && changedState.Pose.PoseVersion == 2
                        && changedState.FatBounds != c.Old.FatBounds && c.Backend.RecheckCount == c.InitialCounts.Recheck + 1
                        && c.JournalCount == 1 && ReferenceEquals(c.OldCells, c.CellSet(c.Entity)));
                    throw new Injected();
                }
            });
            bool thrown = false;
            try
            {
                c.Backend.ApplyActual(c.Entity, Pose(c.Entity, 4, 2), shape, 50);
            }
            catch (Injected)
            {
                thrown = true;
            }
            finally
            {
                c.Hook(null);
            }

            Check(c, "INJECTED_AFTER_TRUE_WRITE", thrown && hits == 1 && c.JournalCount == 1);
            c.Rollback();
            Check(c, "EXACT_ORIGINAL_FACT_AND_REVISION", c.OldOriginal() && !c.Backend.IsReservationCurrent(changed));
            Check(c, "SEVEN_COUNTS_AND_LOG", Counts(c.Backend) == c.InitialCounts && c.JournalCount == 0);
            Check(c, "A06_WAS_NOT_TOUCHED", c.Index.Version == c.InitialIndexVersion && Members(c, west, c.Entity, c.Neighbor)
                && Members(c, east) && c.NeighborOriginal());
            c.Begin();
            c.Backend.ApplyMotion(c.Entity, Plan(-2, 1), 0);
            c.Complete();
            Check(c, "TRANSACTION_CAN_REUSE", c.JournalCount == 0 && c.Read(c.Entity).Plan == Plan(-2, 1));
        }

        private static void CrossGridFault()
        {
            var c = new Context("CROSS_GRID_FAULT", 4, Plan(5, 1));
            c.Begin();
            FatRegionResult sample = c.Backend.ApplyActual(c.Entity, Pose(c.Entity, 4.25, 2), shape, 50);
            Check(c, "FIRST_SAFE_SAMPLE", sample.Outcome == FatRegionOutcome.Retained && c.JournalCount == 1);
            int hits = 0;
            c.Hook(phase =>
            {
                if (phase == "actual-rebuild")
                {
                    hits++;
                    FatRegionSnapshot changed = c.Read(c.Entity);
                    Check(c, "REAL_NEW_G_AND_FAT_BEFORE_THROW", changed.Pose.PoseVersion == 3
                        && Cells(changed, east) && BoundsX(changed.FatBounds, 11.5, 12.5)
                        && Members(c, east, c.Entity) && Members(c, west, c.Neighbor)
                        && c.Index.Version == c.InitialIndexVersion + 1
                        && !ReferenceEquals(c.OldCells, c.CellSet(c.Entity))
                        && !ReferenceEquals(c.OldOrdered, c.CellArray(c.Entity)) && c.JournalCount == 1
                        && c.Backend.RebuildCount == c.InitialCounts.Rebuild + 1);
                    throw new Injected();
                }
            });
            bool thrown = false;
            try
            {
                c.Backend.ApplyActual(c.Entity, Pose(c.Entity, 12, 3), shape, 60);
            }
            catch (Injected)
            {
                thrown = true;
            }
            finally
            {
                c.Hook(null);
            }

            Check(c, "INJECTED_AFTER_REAL_MEMBERSHIP_WRITE", thrown && hits == 1);
            c.Rollback();
            Check(c, "LOCAL_G_REGION_RESTORED", c.OldOriginal() && Cells(c.Read(c.Entity), west));
            Check(c, "LOCAL_RESERVATION_COUNTERS_RESTORED", Counts(c.Backend) == c.InitialCounts
                && c.JournalCount == 0 && c.NeighborOriginal());
            // G02另行回滚A06实际双向桶、版本和水位。本卡不把新写的A06伪装成已复原。
            Console.WriteLine("SCOPE CROSS_GRID_FAULT A06 rollback is deferred to G02");
        }

        private static void Lifecycle()
        {
            var c = new Context("LIFECYCLE", 7.25);
            c.Begin();
            FatRegionResult truncated = c.Backend.ApplyMotion(c.Entity, Plan(5, 1), 0);
            Check(c, "REAL_TRUNCATION", truncated.Outcome == FatRegionOutcome.Truncated && truncated.FatBounds.MaxX < 8
                && truncated.FatBounds.MaxX > c.Old.FatBounds.MaxX && c.Backend.TruncationCount == c.InitialCounts.Truncation + 1);
            FatRegionResult invalidated = c.Backend.InvalidateMotion(c.Entity, 25);
            Check(c, "REAL_INVALIDATION", invalidated.Outcome == FatRegionOutcome.MotionInvalidated
                && c.Read(c.Entity).Plan is null && !c.Backend.IsReservationCurrent(truncated.Reservation)
                && c.Backend.InvalidationCount == c.InitialCounts.Invalidation + 1);
            Check(c, "REMOVE_ORIGINAL", c.Backend.Remove(c.Entity).Outcome == FatRegionOutcome.Removed
                && c.Backend.RemovedCount == c.InitialCounts.Removed + 1 && !c.Backend.TryGetSnapshot(c.Entity, out _));
            EntityHandle replacement = new(c.Entity.Owner, c.Entity.Slot, c.Entity.Generation + 1);
            FatRegionResult created = c.Backend.Register(replacement, Pose(replacement, 12, 1), shape, null, 25);
            Check(c, "GENERATION_NEW_RECORD", created.Outcome == FatRegionOutcome.Registered && Cells(c.Read(replacement), east)
                && c.Backend.RegistrationCount == c.InitialCounts.Registration + 1 && c.JournalCount == 2);
            FatRegionResult newMotion = c.Backend.ApplyMotion(replacement, Plan(-5, 1), 25);
            Check(c, "NEW_REGION_MUTATED", newMotion.Outcome == FatRegionOutcome.Expanded && c.JournalCount == 2
                && c.Backend.IsReservationCurrent(newMotion.Reservation));
            Check(c, "UNTOUCHED_NEIGHBOR", c.NeighborOriginal());
            c.Rollback();
            Check(c, "LOCAL_OLD_ORIGINAL_AND_NEW_ABSENT", c.OldOriginal() && !c.Backend.TryGetSnapshot(replacement, out _)
                && !c.Backend.IsReservationCurrent(newMotion.Reservation) && c.Backend.TrackedEntityCount == 2);
            Check(c, "SEVEN_COUNTS_AND_LOG_RESTORED", Counts(c.Backend) == c.InitialCounts && c.JournalCount == 0 && c.NeighborOriginal());
            // A06水位/桶仍等待G02外层回滚，不通过普通SetMembership假修成另一版。
            Console.WriteLine("SCOPE LIFECYCLE A06 rollback is deferred to G02");
        }

        private static void EmptyGuards()
        {
            var c = new Context("EMPTY_GUARDS", 4);
            Check(c, "COMPLETE_WITHOUT_TX_REJECTED", Reject(() => c.Complete()));
            Check(c, "ROLLBACK_WITHOUT_TX_REJECTED", Reject(() => c.Rollback()));
            c.Begin();
            Check(c, "NESTED_BEGIN_REJECTED", Reject(() => c.Begin()));
            c.Rollback();
            Check(c, "EMPTY_ABORT_NO_EFFECT", c.OldOriginal() && c.NeighborOriginal() && Counts(c.Backend) == c.InitialCounts && c.JournalCount == 0);
            c.Begin();
            c.Complete();
            Check(c, "EMPTY_COMPLETE_NO_EFFECT", c.OldOriginal() && c.NeighborOriginal() && Counts(c.Backend) == c.InitialCounts && c.JournalCount == 0);
        }

        private static bool Reject(Action action)
        {
            try
            {
                action();
                return false;
            }
            catch (TargetInvocationException wrapped) when (wrapped.InnerException is InvalidOperationException)
            {
                return true;
            }
        }

        private static MotionPlan Plan(double velocity, long revision) => new(new Position(velocity, 0, 0), 1000, revision, MotionTrust.GuaranteedLinear);

        private static RealPose Pose(EntityHandle entity, double x, long version) => new(entity, new Position(x, 0, 4), Rotation.Identity, version, 1);

        private static bool BoundsX(WorldBounds bounds, double min, double max) => Math.Abs(bounds.MinX - min) <= 1e-9 && Math.Abs(bounds.MaxX - max) <= 1e-9;

        private static bool Cells(FatRegionSnapshot state, params CellKey[] expected) => state.RegisteredCells.Count == expected.Length
            && state.RegisteredCells.ToHashSet().SetEquals(expected);

        private static bool Members(Context context, CellKey cell, params EntityHandle[] expected)
        {
            var buffer = new EntityHandle[4];
            CellReadResult result = context.Index.ReadCell(cell, buffer);
            return result.Written == expected.Length && result.Required == expected.Length
                && buffer.Take(result.Written).ToHashSet().SetEquals(expected);
        }

        private static bool EqualSnapshot(FatRegionSnapshot expected, FatRegionSnapshot actual) =>
            expected.Entity == actual.Entity && expected.FatBounds == actual.FatBounds && expected.TightBounds == actual.TightBounds
            && expected.Pose == actual.Pose && expected.Shape == actual.Shape && expected.Plan == actual.Plan
            && expected.Reservation == actual.Reservation && expected.RegisteredCells.SequenceEqual(actual.RegisteredCells);

        private static (long Registration, long Recheck, long Rebuild, long Expansion, long Truncation, long Invalidation, long Removed) Counts(FatRegionBackend backend) =>
            (backend.RegistrationCount, backend.RecheckCount, backend.RebuildCount, backend.ExpansionCount, backend.TruncationCount, backend.InvalidationCount, backend.RemovedCount);

        private static object Field(object owner, string name) => owner.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)?.GetValue(owner)
            ?? throw new MissingFieldException(owner.GetType().Name, name);

        private static void Check(Context c, string label, bool pass)
        {
            string full = "G01." + c.Label + "." + label;
            if (!labels.Add(full))
            {
                throw new InvalidOperationException("Duplicate label " + full);
            }

            if (!pass)
            {
                failed++;
                Console.WriteLine("FAIL " + full);
                throw new AssertionFailure();
            }

            checkedCount++;
            Console.WriteLine("PASS " + full);
        }

        /// <summary>唯一真实写后故障。</summary>
        private sealed class Injected : Exception
        {
        }

        /// <summary>本世界断言失败后停止，其他小世界仍实际执行。</summary>
        private sealed class AssertionFailure : Exception
        {
        }

        /// <summary>真实A08/A06/A05入口和原始A08前像。读取内部引用及日志数量不改产品任何字段。</summary>
        private sealed class Context
        {
            private readonly object oldRecord;
            private readonly object neighborRecord;
            private readonly object neighborCells;
            private readonly object neighborOrdered;
            private readonly FatRegionSnapshot neighborOld;

            internal Context(string label, double x, MotionPlan? plan = null)
            {
                Label = label;
                WorldSession owner = new(++worldId, 1);
                Index = new CellMembershipIndex(owner);
                Backend = new FatRegionBackend(owner, Index, new OnDemandGeometry(), new FatRegionSettings(IndexLayer.Coarse, 8, 0.25, 1000, 200));
                Entity = new EntityHandle(owner, 0, 1);
                Neighbor = new EntityHandle(owner, 1, 1);
                Check(this, "REAL_SETUP", Backend.Register(Entity, Pose(Entity, x, 1), shape, plan, 0).Outcome == FatRegionOutcome.Registered
                    && Backend.Register(Neighbor, Pose(Neighbor, 5, 1), shape, null, 0).Outcome == FatRegionOutcome.Registered);
                Old = Read(Entity);
                neighborOld = Read(Neighbor);
                Check(this, "REAL_PRESTATE", BoundsX(Old.TightBounds, x - 0.25, x + 0.25) && Old.Pose.PoseVersion == 1 && Old.Plan == plan
                    && Cells(Old, west) && Cells(neighborOld, west) && Members(this, west, Entity, Neighbor) && Members(this, east)
                    && Backend.IsReservationCurrent(Old.Reservation));
                oldRecord = Record(Entity);
                OldCells = CellSet(Entity);
                OldOrdered = CellArray(Entity);
                neighborRecord = Record(Neighbor);
                neighborCells = CellSet(Neighbor);
                neighborOrdered = CellArray(Neighbor);
                InitialCounts = Counts(Backend);
                InitialIndexVersion = Index.Version;
                Check(this, "EMPTY_INITIAL_JOURNAL", JournalCount == 0 && Backend.TrackedEntityCount == 2);
            }

            internal string Label { get; }
            internal CellMembershipIndex Index { get; }
            internal FatRegionBackend Backend { get; }
            internal EntityHandle Entity { get; }
            internal EntityHandle Neighbor { get; }
            internal FatRegionSnapshot Old { get; }
            internal object OldCells { get; }
            internal object OldOrdered { get; }
            internal (long Registration, long Recheck, long Rebuild, long Expansion, long Truncation, long Invalidation, long Removed) InitialCounts { get; }
            internal long InitialIndexVersion { get; }
            internal int JournalCount => ((IDictionary)Field(Backend, "regionBefore")).Count;

            internal FatRegionSnapshot Read(EntityHandle handle) => Backend.TryGetSnapshot(handle, out FatRegionSnapshot result)
                ? result : throw new InvalidOperationException("Expected real region not found " + handle);

            internal object CellSet(EntityHandle handle) => Record(handle).GetType().GetProperty("Cells")!.GetValue(Record(handle))!;

            internal object CellArray(EntityHandle handle) => Record(handle).GetType().GetProperty("OrderedCells")!.GetValue(Record(handle))!;

            internal bool OldOriginal() => EqualSnapshot(Old, Read(Entity)) && Backend.IsReservationCurrent(Old.Reservation)
                && ReferenceEquals(oldRecord, Record(Entity)) && ReferenceEquals(OldCells, CellSet(Entity))
                && ReferenceEquals(OldOrdered, CellArray(Entity));

            internal bool NeighborOriginal() => EqualSnapshot(neighborOld, Read(Neighbor)) && ReferenceEquals(neighborRecord, Record(Neighbor))
                && ReferenceEquals(neighborCells, CellSet(Neighbor)) && ReferenceEquals(neighborOrdered, CellArray(Neighbor));

            internal void Begin() => Call("BeginRegionTransaction");
            internal void Complete() => Call("CompleteRegionTransaction");
            internal void Rollback() => Call("RollbackRegionTransaction");

            internal void Hook(Action<string>? hook)
            {
                PropertyInfo property = Backend.GetType().GetProperty("AfterRegionWrite", BindingFlags.Instance | BindingFlags.NonPublic)
                    ?? throw new MissingMemberException("Missing true test-only hook");
                property.SetValue(Backend, hook);
            }

            private object Record(EntityHandle handle) => ((IDictionary)Field(Backend, "regions"))[handle]
                ?? throw new InvalidOperationException("Expected original region record");

            private void Call(string name)
            {
                MethodInfo method = Backend.GetType().GetMethod(name, BindingFlags.Instance | BindingFlags.NonPublic)
                    ?? throw new MissingMethodException(name);
                method.Invoke(Backend, null);
            }
        }
    }
}

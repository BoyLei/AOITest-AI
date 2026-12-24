using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Security.Cryptography;
using AOITest.Research.Deadlines;
using WorldSpatial.V1.Contracts;
using WorldSpatial.V1.Deadline;
using WorldSpatial.V1.Deadline.EntityDue;
using WorldSpatial.V1.Integration.Deadline;
using WorldSpatial.V1.Integration.PublicFacade;
using WorldSpatial.V1.Ports;
using WorldSpatial.V1.Prediction.Safety;

namespace WorldSpatial.I05.A24Barriers.Independent
{
    /// <summary>同一I05.A24运动屏障模块的真实公开入口小型功能测试，不修改产品或运行性能。</summary>
    internal static class Program
    {
        private static readonly CellKey westCell = new(IndexLayer.Coarse, 0, 0);
        private static readonly CellKey eastCell = new(IndexLayer.Coarse, 1, 0);
        private static readonly ShapeConfig box = new(ShapeKind.Box, default, new Position(1, 1, 1), 0, 0);
        private static readonly MotionPlan plan = new(new Position(5, 0, 0), 1000, 1, MotionTrust.GuaranteedLinear);
        private static readonly HashSet<string> labels = new(StringComparer.Ordinal);
        private static int passed;
        private static int failed;
        private static int errors;
        private static long worldId = 19100;

        private static int Main(string[] args)
        {
            if (args.Length != 0)
            {
                Console.Error.WriteLine("REJECT I05.A24.BARRIERS.ARGUMENT");
                return 2;
            }

            Assembly assembly = typeof(PublicAoiWorld).Assembly;
            Console.WriteLine("A24_DLL " + assembly.Location);
            Console.WriteLine("A24_SHA256 " + Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(assembly.Location))).ToLowerInvariant());
            RunCase("OFFTRACK_RETURN", OfftrackReturn);
            RunCase("REPLAN", Replan);
            RunCase("INVALIDATE", Invalidate);
            RunCase("SHAPE", Shape);
            RunCase("ORIENTATION", Orientation);
            RunCase("COVERAGE_MIDDLE", CoverageMiddle);
            RunCase("COVERAGE_LAST", CoverageLast);
            RunCase("LIFECYCLE", Lifecycle);
            Console.WriteLine("SUMMARY assertions=" + (passed + failed) + " passed=" + passed + " failures=" + failed
                + " errors=" + errors);
            return errors != 0 ? 3 : failed != 0 ? 1 : 0;
        }

        private static void RunCase(string label, Action action)
        {
            Console.WriteLine("CASE " + label);
            try
            {
                action();
            }
            catch (AssertionFailure)
            {
                // 本场景停止，其他独立世界仍继续，用于一次归因全部实际失败。
            }
            catch (Exception error)
            {
                errors++;
                Console.Error.WriteLine("UNEXPECTED " + label + " " + error);
            }
        }

        private static void OfftrackReturn()
        {
            using var f = new Fixture("OFFTRACK_RETURN");
            Check(f, "OFFTRACK_QUEUED", f.World.SetPosition(f.Entity, new Position(12, 0, 4)) == WriteStatus.Queued);
            Check(f, "RETURN_QUEUED", f.World.SetPosition(f.Entity, f.Target) == WriteStatus.Queued);
            f.OldPending(2);
            f.Commit();
            HostEntitySnapshot final = f.Read(f.Entity);
            Check(f, "TWO_REAL_SAMPLES", PoseIs(final, f.Target, 3, 1, box, Rotation.Identity));
            Check(f, "NO_PLAN_PROOF_TICKET", NoMotionProof(f, final));
            Check(f, "TWO_REAL_REBUILDS", f.World.RecheckCount >= f.InitialRecheck + 2
                && f.World.RebuildCount >= f.InitialRebuild + 2 && f.World.PoseOnlySampleCount == f.InitialPoseOnly);
            Check(f, "NET_BUCKETS", CellsAre(final, westCell) && BucketIs(f.World, westCell, f.Entity)
                && BucketIs(f.World, eastCell) && f.World.GetState(f.West, f.Entity) == Zone.Visible
                && f.World.GetState(f.East, f.Entity) == Zone.Hidden && f.Notices == 0);
        }

        private static void Replan()
        {
            using var f = new Fixture("REPLAN");
            var newer = new MotionPlan(new Position(-2, 0, 0), 1000, 2, MotionTrust.GuaranteedLinear);
            Check(f, "BEFORE_SAMPLE", f.World.SetPosition(f.Entity, f.Target) == WriteStatus.Queued);
            Check(f, "REPLAN_QUEUED", f.World.SetMotion(f.Entity, newer) == WriteStatus.Queued);
            Check(f, "AFTER_SAMPLE", f.World.SetPosition(f.Entity, f.Target) == WriteStatus.Queued);
            f.OldPending(3);
            f.Commit();
            HostEntitySnapshot final = f.Read(f.Entity);
            Check(f, "FINAL_PLAN_AND_PV", PoseIs(final, f.Target, 3, 1, box, Rotation.Identity)
                && final.HasPlan && final.Plan == newer && f.World.PoseOnlySampleCount == f.InitialPoseOnly + 2);
            Check(f, "NEW_CERTIFICATE_ORIGIN", f.World.TryGetCertificate(f.Entity, out SafetyCertificate proof)
                && proof.Entity == f.Entity && proof.Plan == newer && proof.IssuedTick == 50 && proof.ExpiresTick == 250
                && proof.StartPosition == f.Target && proof.PoseVersion == 2);
            Check(f, "NEW_TICKET", f.World.TryGetAppointment(f.Entity, out EntityAppointment ticket)
                && ticket.Entity == f.Entity && ticket.MotionRevision == 2 && ticket.DueTick == 250
                && ticket.AppointmentRevision > f.Appointment.AppointmentRevision && ticket.Ticket != f.Appointment.Ticket
                && NativeTicketLive(f, ticket) && !NativeTicketLive(f, f.Appointment));
            Check(f, "NET_BUCKETS", CellsAre(final, westCell) && BucketIs(f.World, westCell, f.Entity)
                && BucketIs(f.World, eastCell) && f.World.GetState(f.West, f.Entity) == Zone.Visible
                && f.World.GetState(f.East, f.Entity) == Zone.Hidden && f.Notices == 0);
        }

        private static void Invalidate()
        {
            using var f = new Fixture("INVALIDATE");
            Check(f, "BEFORE_SAMPLE", f.World.SetPosition(f.Entity, f.Target) == WriteStatus.Queued);
            Check(f, "INVALIDATE_QUEUED", f.World.InvalidateMotion(f.Entity) == WriteStatus.Queued);
            Check(f, "AFTER_SAMPLE", f.World.SetPosition(f.Entity, f.Target) == WriteStatus.Queued);
            f.OldPending(3);
            f.Commit();
            HostEntitySnapshot final = f.Read(f.Entity);
            Check(f, "FINAL_POSE", PoseIs(final, f.Target, 3, 1, box, Rotation.Identity));
            Check(f, "NO_PLAN_PROOF_TICKET", NoMotionProof(f, final) && f.World.PoseOnlySampleCount == f.InitialPoseOnly + 1
                && f.World.RecheckCount > f.InitialRecheck);
            Check(f, "NET_BUCKETS", CellsAre(final, westCell) && BucketIs(f.World, westCell, f.Entity)
                && BucketIs(f.World, eastCell) && f.World.GetState(f.West, f.Entity) == Zone.Visible
                && f.World.GetState(f.East, f.Entity) == Zone.Hidden && f.Notices == 0);
        }

        private static void Shape()
        {
            using var f = new Fixture("SHAPE");
            var larger = new ShapeConfig(ShapeKind.Box, default, new Position(7.6, 1, 1), 0, 0);
            Check(f, "BEFORE_SAMPLE", f.World.SetPosition(f.Entity, f.Target) == WriteStatus.Queued);
            Check(f, "SHAPE_QUEUED", f.World.SetShape(f.Entity, larger) == WriteStatus.Queued);
            Check(f, "AFTER_SAMPLE", f.World.SetPosition(f.Entity, f.Target) == WriteStatus.Queued);
            f.OldPending(3);
            f.Commit();
            HostEntitySnapshot final = f.Read(f.Entity);
            Check(f, "FINAL_SHAPE_VERSIONS", PoseIs(final, f.Target, 3, 2, larger, Rotation.Identity));
            Check(f, "NO_PLAN_PROOF_TICKET", NoMotionProof(f, final) && f.World.PoseOnlySampleCount == f.InitialPoseOnly + 1);
            Check(f, "ACTUAL_SHAPE_GEOMETRY", Near(final.TightBounds.MinX, 0.45) && Near(final.TightBounds.MaxX, 8.05)
                && final.FatBounds.Contains(final.TightBounds) && f.World.RebuildCount > f.InitialRebuild);
            Check(f, "NEW_MULTICELL", CellsAre(final, westCell, eastCell) && BucketIs(f.World, westCell, f.Entity)
                && BucketIs(f.World, eastCell, f.Entity) && f.World.GetState(f.West, f.Entity) == Zone.Visible
                && f.World.GetState(f.East, f.Entity) == Zone.Visible);
        }

        private static void Orientation()
        {
            // Z轴长7.2的盒，初始只在格0；x4.65处绕Y转90度，真实X末端8.25跨入格1。
            var longBox = new ShapeConfig(ShapeKind.Box, default, new Position(1, 1, 7.2), 0, 0);
            using var f = new Fixture("ORIENTATION", new Position(4.4, 0, 4), longBox);
            var rotation = new Rotation(0, Math.Sqrt(0.5), 0, Math.Sqrt(0.5));
            Check(f, "BEFORE_SAMPLE", f.World.SetPosition(f.Entity, f.Target) == WriteStatus.Queued);
            Check(f, "ORIENTATION_QUEUED", f.World.SetOrientation(f.Entity, rotation) == WriteStatus.Queued);
            Check(f, "AFTER_SAMPLE", f.World.SetPosition(f.Entity, f.Target) == WriteStatus.Queued);
            f.OldPending(3);
            f.Commit();
            HostEntitySnapshot final = f.Read(f.Entity);
            Check(f, "FINAL_ORIENTATION_VERSIONS", PoseIs(final, f.Target, 4, 1, longBox, rotation));
            Check(f, "NO_PLAN_PROOF_TICKET", NoMotionProof(f, final) && f.World.PoseOnlySampleCount == f.InitialPoseOnly + 1);
            Check(f, "ACTUAL_ROTATED_GEOMETRY", Near(final.TightBounds.MinX, 1.05) && Near(final.TightBounds.MaxX, 8.25)
                && Near(final.TightBounds.MinZ, 3.5) && Near(final.TightBounds.MaxZ, 4.5)
                && final.FatBounds.Contains(final.TightBounds) && f.World.RebuildCount > f.InitialRebuild);
            Check(f, "NEW_MULTICELL", CellsAre(final, westCell, eastCell) && BucketIs(f.World, westCell, f.Entity)
                && BucketIs(f.World, eastCell, f.Entity) && f.World.GetState(f.West, f.Entity) == Zone.Visible
                && f.World.GetState(f.East, f.Entity) == Zone.Visible);
        }

        private static void CoverageMiddle()
        {
            using var f = new Fixture("COVERAGE_MIDDLE");
            Check(f, "BEFORE_SAMPLE", f.World.SetPosition(f.Entity, f.Target) == WriteStatus.Queued);
            Check(f, "EXPLICIT_EAST", f.World.StageLayerCoverage(f.Entity, new[] { new BakedCell(1, 0) }) == WriteStatus.Queued);
            Check(f, "AFTER_SAMPLE", f.World.SetPosition(f.Entity, f.Target) == WriteStatus.Queued);
            f.OldPending(3);
            f.Commit();
            HostEntitySnapshot final = f.Read(f.Entity);
            Check(f, "EXPLICIT_ACTUALLY_APPLIED", f.World.LayerCoverageApplyCount == f.InitialCoverage + 1);
            Check(f, "TWO_REAL_SAMPLES", PoseIs(final, f.Target, 3, 1, box, Rotation.Identity)
                && f.World.PoseOnlySampleCount == f.InitialPoseOnly + 2 && CellsAre(final, westCell));
            Check(f, "REAL_COVERAGE_WITHDRAWN", BucketIs(f.World, westCell, f.Entity) && BucketIs(f.World, eastCell)
                && f.World.GetState(f.West, f.Entity) == Zone.Visible && f.World.GetState(f.East, f.Entity) == Zone.Hidden
                && f.Notices == 0 && f.World.TryGetCertificate(f.Entity, out SafetyCertificate proof) && proof == f.Certificate
                && f.World.TryGetAppointment(f.Entity, out EntityAppointment appointment) && appointment == f.Appointment
                && NativeTicketLive(f, f.Appointment));
        }

        private static void CoverageLast()
        {
            using var f = new Fixture("COVERAGE_LAST");
            Check(f, "BEFORE_SAMPLE", f.World.SetPosition(f.Entity, f.Target) == WriteStatus.Queued);
            Check(f, "SECOND_SAMPLE", f.World.SetPosition(f.Entity, f.Target) == WriteStatus.Queued);
            Check(f, "EXPLICIT_EAST_FINAL", f.World.StageLayerCoverage(f.Entity, new[] { new BakedCell(1, 0) }) == WriteStatus.Queued);
            f.OldPending(3);
            f.Commit();
            HostEntitySnapshot final = f.Read(f.Entity);
            Check(f, "EXPLICIT_ACTUALLY_APPLIED", f.World.LayerCoverageApplyCount == f.InitialCoverage + 1);
            Check(f, "SAME_POSE_AND_ACTUAL_BODY_G", PoseIs(final, f.Target, 3, 1, box, Rotation.Identity)
                && f.World.PoseOnlySampleCount == f.InitialPoseOnly + 2 && CellsAre(final, westCell));
            Check(f, "ORDER_DISTINCT_OBSERVER_G", BucketIs(f.World, westCell) && BucketIs(f.World, eastCell, f.Entity)
                && f.World.GetState(f.West, f.Entity) == Zone.Hidden && f.World.GetState(f.East, f.Entity) == Zone.Visible
                && f.World.TryGetCertificate(f.Entity, out SafetyCertificate proof) && proof == f.Certificate
                && f.World.TryGetAppointment(f.Entity, out EntityAppointment appointment) && appointment == f.Appointment
                && NativeTicketLive(f, f.Appointment));
        }

        private static void Lifecycle()
        {
            using var f = new Fixture("LIFECYCLE");
            Check(f, "OLD_SAMPLE", f.World.SetPosition(f.Entity, f.Target) == WriteStatus.Queued);
            Check(f, "OLD_REMOVE", f.World.Remove(f.Entity) == WriteStatus.Queued);
            EntityHandle fresh = f.World.Create(101, new Position(12, 0, 4), box);
            Check(f, "NEW_GENERATION", fresh != default && fresh.Slot == f.Entity.Slot && fresh.Generation > f.Entity.Generation);
            Check(f, "OLD_WRITE_REJECT", f.World.SetPosition(f.Entity, f.Target) == WriteStatus.InvalidHandle);
            var freshPosition = new Position(12.25, 0, 4);
            var freshPlan = new MotionPlan(new Position(2, 0, 0), 1000, 1, MotionTrust.GuaranteedLinear);
            Check(f, "NEW_PREPLAN_SAMPLE", f.World.SetPosition(fresh, freshPosition) == WriteStatus.Queued);
            Check(f, "NEW_PLAN_QUEUED", f.World.SetMotion(fresh, freshPlan) == WriteStatus.Queued);
            Check(f, "NEW_POSTPLAN_SAMPLE", f.World.SetPosition(fresh, freshPosition) == WriteStatus.Queued);
            Check(f, "NEW_NOT_PUBLISHED", !f.World.TryGetPublishedEntity(fresh, out _)
                && f.World.GetState(f.East, fresh) == Zone.NotFound);
            f.OldPending(6);
            f.Commit();
            Check(f, "OLD_NOT_REVIVED", !f.World.TryGetPublishedEntity(f.Entity, out _) && !f.World.TryGetAppointment(f.Entity, out _)
                && !f.World.TryGetCertificate(f.Entity, out _) && f.World.GetState(f.West, f.Entity) == Zone.NotFound
                && f.World.SetPosition(f.Entity, f.Target) == WriteStatus.InvalidHandle && !NativeTicketLive(f, f.Appointment));
            Check(f, "NEW_LOOKUP", f.World.TryFindById(101, out EntityHandle active) && active == fresh);
            HostEntitySnapshot final = f.Read(fresh);
            Check(f, "NEW_FINAL_POSE_PLAN", PoseIs(final, freshPosition, 3, 1, box, Rotation.Identity)
                && final.HasPlan && final.Plan == freshPlan && f.World.PoseOnlySampleCount == f.InitialPoseOnly + 2);
            Check(f, "NEW_CERTIFICATE", f.World.TryGetCertificate(fresh, out SafetyCertificate certificate)
                && certificate.Entity == fresh && certificate.Plan == freshPlan && certificate.StartPosition == freshPosition
                && certificate.IssuedTick == 50 && certificate.ExpiresTick == 250 && certificate.PoseVersion == 2);
            Check(f, "NEW_NATIVE_TICKET", f.World.TryGetAppointment(fresh, out EntityAppointment ticket)
                && ticket.Entity == fresh && ticket.DueTick == 250 && ticket.MotionRevision == 1
                && ticket.Ticket != f.Appointment.Ticket && NativeTicketLive(f, ticket));
            Check(f, "NEW_ONLY_BUCKETS", CellsAre(final, eastCell) && BucketIs(f.World, westCell)
                && BucketIs(f.World, eastCell, fresh) && f.World.GetState(f.West, fresh) == Zone.Hidden
                && f.World.GetState(f.East, fresh) == Zone.Visible);
        }

        private static bool PoseIs(HostEntitySnapshot state, Position p, long pv, long sv, ShapeConfig shape, Rotation orientation)
        {
            return Near(state.X, p.X) && Near(state.Y, p.Y) && Near(state.Z, p.Z) && state.PoseVersion == pv
                && state.ShapeVersion == sv && state.Shape == shape && state.Orientation == orientation;
        }

        private static bool Near(double a, double b) => Math.Abs(a - b) <= 1e-9;

        private static bool NoMotionProof(Fixture f, HostEntitySnapshot state)
        {
            return !state.HasPlan && !state.HasCertificate && !f.World.TryGetCertificate(f.Entity, out _)
                && !f.World.TryGetAppointment(f.Entity, out _) && !NativeTicketLive(f, f.Appointment)
                && f.World.ProcessedDueCount == 0;
        }

        private static bool CellsAre(HostEntitySnapshot state, params CellKey[] expected)
        {
            return state.RegisteredCells.Length == expected.Length
                && state.RegisteredCells.ToHashSet().SetEquals(expected);
        }

        private static bool BucketIs(PublicAoiWorld world, CellKey key, params EntityHandle[] expected)
        {
            EntityHandle[] buffer = new EntityHandle[4];
            ReadCount result = world.ReadPublishedCell(key, buffer);
            return result.Status == ReadStatus.Complete && result.Required == expected.Length && result.Written == expected.Length
                && buffer.Take(result.Written).ToHashSet().SetEquals(expected);
        }

        private static object Field(object owner, string name)
        {
            FieldInfo field = owner.GetType().GetField(name, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
                ?? throw new MissingFieldException(owner.GetType().Name, name);
            return field.GetValue(owner) ?? throw new InvalidOperationException("Null field " + name);
        }

        private static object Scheduler(PublicAoiWorld world) => Field(Field(Field(world, "host"), "dueBook"), "scheduler");

        /// <summary>只读真实物理wheel和适配器条目，按完整身份/代次/修订/到期，而非只看票是否发行。</summary>
        private static bool NativeTicketLive(Fixture f, EntityAppointment appointment)
        {
            if (!appointment.HasProviderTicket || !ReferenceEquals(f.Scheduler, Scheduler(f.World))
                || !ReferenceEquals(f.Wheel, Field(f.Scheduler, "wheel")))
            {
                return false;
            }

            int slot = (int)Field(appointment.Ticket, "Slot");
            object[] values = { slot, 0u };
            MethodInfo due = f.Wheel.GetType().GetMethod("TryGetDue")
                ?? throw new MissingMethodException("FishMMO.TimerWheel", "TryGetDue");
            if (!(bool)due.Invoke(f.Wheel, values)! || (uint)values[1] != appointment.DueTick)
            {
                return false;
            }

            object entry = ((Array)Field(f.Scheduler, "entries")).GetValue(slot)!;
            return (DeadlineOwner)Field(entry, "Owner") == new DeadlineOwner(appointment.Entity.Slot, appointment.Entity.Generation)
                && (long)Field(entry, "Due") == appointment.DueTick
                && (long)Field(entry, "SlotGeneration") == (long)Field(appointment.Ticket, "Generation")
                && (long)Field(entry, "Revision") == (long)Field(appointment.Ticket, "Revision")
                && (long)Field(f.Scheduler, "epoch") == (long)Field(appointment.Ticket, "Epoch")
                && Field(entry, "Location").ToString() == "Wheel";
        }

        private static void Check(Fixture fixture, string name, bool condition)
        {
            string label = "I05.A24." + fixture.Label + "." + name;
            if (!labels.Add(label))
            {
                throw new InvalidOperationException("Duplicate label " + label);
            }

            if (!condition)
            {
                failed++;
                Console.WriteLine("FAIL " + label);
                throw new AssertionFailure(label);
            }

            passed++;
            Console.WriteLine("PASS " + label);
        }

        /// <summary>单场景失败停该场景，不阻止其他功能组真实执行。</summary>
        private sealed class AssertionFailure : Exception
        {
            internal AssertionFailure(string label) : base(label)
            {
            }
        }

        /// <summary>独立真实世界、两个观察者及原证票；共用固定公开旧态与独立手算的初始值。</summary>
        private sealed class Fixture : IDisposable
        {
            private readonly HostEntitySnapshot initial;
            private readonly Position start;
            private readonly ShapeConfig initialShape;

            internal Fixture(string label)
                : this(label, new Position(4, 0, 4), box)
            {
            }

            internal Fixture(string label, Position initialPosition, ShapeConfig shape)
            {
                Label = label;
                start = initialPosition;
                initialShape = shape;
                Target = new Position(start.X + 0.25, start.Y, start.Z);
                World = new PublicAoiWorld(new WorldSession(++worldId, 1), DeadlineProviderKind.FishMMO,
                    new DeadlineHostOptions { Capacity = 4, CellWidth = 8, Layer = IndexLayer.Coarse, SafetyMargin = 0.25,
                        TicksPerSecond = 1000, PredictionLimitTicks = 200 });
                Entity = World.Create(101, start, shape);
                var west = new ViewRect(0, 0, 7.9, 7.9);
                var east = new ViewRect(8, 0, 15.9, 7.9);
                West = World.RegisterObserver(new ViewSpec(west, west));
                East = World.RegisterObserver(new ViewSpec(east, east));
                Check(this, "SETUP_INPUT", Entity != default && West != default && East != default
                    && World.SetMotion(Entity, plan) == WriteStatus.Queued && World.PublishedVersion == 0);
                Check(this, "SETUP_TICK", World.Tick(0) == TickStatus.Published && World.NowTick == 0 && World.PublishedVersion == 1);
                initial = Read(Entity);
                Check(this, "INITIAL_POSE_G", PoseIs(initial, start, 1, 1, shape, Rotation.Identity)
                    && initial.HasPlan && initial.Plan == plan && CellsAre(initial, westCell)
                    && BucketIs(World, westCell, Entity) && BucketIs(World, eastCell)
                    && World.GetState(West, Entity) == Zone.Visible && World.GetState(East, Entity) == Zone.Hidden);
                Check(this, "INITIAL_CERT", World.TryGetCertificate(Entity, out SafetyCertificate cert)
                    && cert.StartPosition == start && cert.Plan == plan && cert.IssuedTick == 0 && cert.ExpiresTick == 200);
                Certificate = cert;
                Check(this, "INITIAL_APPOINTMENT", World.TryGetAppointment(Entity, out EntityAppointment appointment)
                    && appointment.Entity == Entity && appointment.DueTick == 200 && appointment.MotionRevision == 1
                    && appointment.HasProviderTicket && appointment.Ticket.IsIssued);
                Appointment = appointment;
                Scheduler = Program.Scheduler(World);
                Wheel = Field(Scheduler, "wheel");
                Check(this, "INITIAL_NATIVE_FISH", World.ProviderId == DeadlineProviders.FishMMOProviderId
                    && Scheduler.GetType() == typeof(FishMMODeadlineScheduler) && NativeTicketLive(this, Appointment));
                InitialPoseOnly = World.PoseOnlySampleCount;
                InitialRecheck = World.RecheckCount;
                InitialRebuild = World.RebuildCount;
                InitialCoverage = World.LayerCoverageApplyCount;
                Check(this, "BASELINE_COUNTS", InitialPoseOnly == 0 && World.ProcessedDueCount == 0);
                World.Changed += (o, v, changes) => Notices++;
            }

            internal string Label { get; }
            internal PublicAoiWorld World { get; }
            internal EntityHandle Entity { get; }
            internal ObserverHandle West { get; }
            internal ObserverHandle East { get; }
            internal Position Target { get; }
            internal SafetyCertificate Certificate { get; }
            internal EntityAppointment Appointment { get; }
            internal object Scheduler { get; }
            internal object Wheel { get; }
            internal long InitialPoseOnly { get; }
            internal long InitialRecheck { get; }
            internal long InitialRebuild { get; }
            internal long InitialCoverage { get; }
            internal int Notices { get; private set; }

            internal HostEntitySnapshot Read(EntityHandle handle)
            {
                Check(this, handle == Entity ? "READ_ORIGINAL_" + World.PublishedVersion : "READ_NEW",
                    World.TryGetPublishedEntity(handle, out HostEntitySnapshot snapshot));
                return snapshot;
            }

            internal void OldPending(int expected)
            {
                Check(this, "STAGED_OLD_STATE", World.PendingStagedCount == expected && World.PublishedVersion == 1
                    && World.NowTick == 0 && World.TryGetPublishedEntity(Entity, out HostEntitySnapshot old)
                    && PoseIs(old, start, 1, 1, initialShape, Rotation.Identity) && old.HasPlan && old.Plan == plan
                    && old.FatBounds == initial.FatBounds && CellsAre(old, westCell) && World.TryFindById(101, out EntityHandle oldId)
                    && oldId == Entity && World.GetState(West, Entity) == Zone.Visible && World.GetState(East, Entity) == Zone.Hidden
                    && BucketIs(World, westCell, Entity) && BucketIs(World, eastCell));
                Check(this, "STAGED_OLD_CERT_TICKET", World.TryGetCertificate(Entity, out SafetyCertificate cert) && cert == Certificate
                    && World.TryGetAppointment(Entity, out EntityAppointment appointment) && appointment == Appointment
                    && NativeTicketLive(this, Appointment));
                Check(this, "STAGED_COUNTERS", World.PoseOnlySampleCount == InitialPoseOnly && World.RecheckCount == InitialRecheck
                    && World.RebuildCount == InitialRebuild && World.LayerCoverageApplyCount == InitialCoverage && Notices == 0);
            }

            internal void Commit()
            {
                Check(this, "ONE_PUBLICATION", World.Tick(50) == TickStatus.Published && World.PublishedVersion == 2
                    && World.NowTick == 50 && World.PendingStagedCount == 0 && World.ProcessedDueCount == 0);
            }

            public void Dispose() => World.Dispose();
        }
    }
}

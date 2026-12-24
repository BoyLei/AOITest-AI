using System;
using System.Collections.Generic;
using System.IO;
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

namespace WorldSpatial.I05.A24Pure.Independent
{
    /// <summary>真实A24同刻安全样本不得折叠操作版本；一个Tick仅发布一次末态，不验整卡事务。</summary>
    internal static class Program
    {
        private const string Prefix = "I05.A24.PURE";
        private const int ExpectedSamples = 3;
        private static readonly CellKey cell = new(IndexLayer.Coarse, 0, 0);
        private static readonly HashSet<string> labels = new(StringComparer.Ordinal);
        private static int passed;
        private static int failed;

        private static int Main(string[] args)
        {
            if (args.Length != 0 && (args.Length != 1 || args[0] != "--single-sample"))
            {
                Console.Error.WriteLine("REJECT " + Prefix + ".ARGUMENT");
                return 2;
            }

            string mode = args.Length == 0 ? "positive" : "single-sample";
            Console.WriteLine("MODE " + mode);
            Assembly assembly = typeof(PublicAoiWorld).Assembly;
            Console.WriteLine("A24_DLL " + assembly.Location);
            Console.WriteLine("A24_SHA256 " + Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(assembly.Location))).ToLowerInvariant());
            try
            {
                Run(args.Length == 0 ? ExpectedSamples : 1);
                Console.WriteLine("SUMMARY " + mode + " PASS assertions=" + passed + " failures=0");
                return 0;
            }
            catch (AssertionFailure error)
            {
                Console.WriteLine("SUMMARY " + mode + " FAIL assertions=" + (passed + failed)
                    + " failures=" + failed + " first=" + error.Message);
                return 1;
            }
            catch (Exception error)
            {
                Console.Error.WriteLine("ERROR " + error);
                return 3;
            }
        }

        private static void Run(int submittedSamples)
        {
            var options = new DeadlineHostOptions { Capacity = 4, CellWidth = 8, Layer = IndexLayer.Coarse,
                TicksPerSecond = 1000, SafetyMargin = 0.25, PredictionLimitTicks = 200 };
            using var world = new PublicAoiWorld(new WorldSession(19051, 1), DeadlineProviderKind.FishMMO, options);
            var shape = new ShapeConfig(ShapeKind.Box, default, new Position(1, 1, 1), 0, 0);
            var plan = new MotionPlan(new Position(5, 0, 0), 1000, 1, MotionTrust.GuaranteedLinear);
            EntityHandle entity = world.Create(101, new Position(4, 0, 4), shape);
            ObserverHandle observer = world.RegisterObserver(new ViewSpec(new ViewRect(0, 0, 7.9, 7.9),
                new ViewRect(0, 0, 15.9, 7.9)));
            Check("SETUP_ACCEPTED", entity != default && observer != default
                && world.SetMotion(entity, plan) == WriteStatus.Queued && world.PublishedVersion == 0
                && !world.TryGetPublishedEntity(entity, out _) && !world.TryGetAppointment(entity, out _));
            Check("SETUP_PUBLISHED", world.Tick(0) == TickStatus.Published && world.PublishedVersion == 1
                && world.NowTick == 0 && world.PendingStagedCount == 0);
            Check("INITIAL_POSE", world.TryGetPublishedEntity(entity, out HostEntitySnapshot before)
                && before.Entity == entity && PoseIs(before, new Position(4, 0, 4), 1, shape, plan)
                && world.GetState(observer, entity) == Zone.Visible && InOneBucket(world, entity));
            Check("INITIAL_CERTIFICATE", world.TryGetCertificate(entity, out SafetyCertificate certificate)
                && certificate.Entity == entity && certificate.IssuedTick == 0 && certificate.ExpiresTick == 200
                && certificate.Plan == plan && certificate.PoseVersion == 1 && certificate.ShapeVersion == 1
                && certificate.StartPosition == new Position(4, 0, 4) && certificate.Shape == shape);
            Check("INITIAL_APPOINTMENT", world.TryGetAppointment(entity, out EntityAppointment appointment)
                && appointment.Entity == entity && appointment.DueTick == 200 && appointment.MotionRevision == 1
                && appointment.AppointmentRevision > 0 && appointment.HasProviderTicket && appointment.Ticket.IsIssued);
            object scheduler = Scheduler(world);
            object wheel = Field(scheduler, "wheel");
            Check("INITIAL_NATIVE_TICKET", world.ProviderKind == DeadlineProviderKind.FishMMO
                && world.ProviderId == DeadlineProviders.FishMMOProviderId
                && scheduler.GetType() == typeof(FishMMODeadlineScheduler)
                && NativeTicketLive(world, scheduler, wheel, appointment));
            long poseOnly = world.PoseOnlySampleCount;
            long prediction = world.BoundaryPredictionCount;
            long issued = world.IssuedCertificateCount;
            long recheck = world.RecheckCount;
            long rebuild = world.RebuildCount;
            long expansion = world.ExpansionCount;
            long due = world.ProcessedDueCount;
            Check("COUNTS_PRECONDITION", poseOnly == 0 && prediction > 0 && issued > 0 && due == 0);

            int notices = 0;
            world.Changed += (o, v, changes) => notices++;
            // 同一Tick的三份普通样本分别执行；速度5米/秒×50ms=0.25米。
            // 负臂仅提交末值一次，保留同一独立三份输入的预期，不把一次写误当三次成功。
            var target = new Position(4.25, 0, 4);
            for (int i = 1; i <= submittedSamples; i++)
            {
                string label = "QUEUE_" + i;
                Check(label + "_ACCEPTED", world.SetPosition(entity, target) == WriteStatus.Queued
                    && world.PendingStagedCount == i && world.PublishedVersion == 1 && world.NowTick == 0);
                Check(label + "_OLD_PUBLISHED", world.TryGetPublishedEntity(entity, out HostEntitySnapshot current)
                    && PoseIs(current, new Position(4, 0, 4), 1, shape, plan)
                    && SameRegistration(before, current)
                    && world.GetState(observer, entity) == Zone.Visible && InOneBucket(world, entity));
                Check(label + "_OLD_CERT_TICKET", SameProof(world, entity, certificate, appointment)
                    && NativeTicketLive(world, scheduler, wheel, appointment));
                Check(label + "_OLD_COUNTS", world.PoseOnlySampleCount == poseOnly && world.BoundaryPredictionCount == prediction
                    && world.IssuedCertificateCount == issued && world.RecheckCount == recheck
                    && world.RebuildCount == rebuild && world.ExpansionCount == expansion && world.ProcessedDueCount == due
                    && notices == 0);
            }

            Check("ONE_PUBLICATION", world.Tick(50) == TickStatus.Published && world.PublishedVersion == 2
                && world.NowTick == 50 && world.PendingStagedCount == 0);
            Check("FINAL_POSITION", world.TryGetPublishedEntity(entity, out HostEntitySnapshot final)
                && final.Entity == entity && final.X == target.X && final.Y == target.Y && final.Z == target.Z);
            Check("PER_SAMPLE_VERSION", final.PoseVersion == 1 + ExpectedSamples,
                "actualPV=" + final.PoseVersion + " expectedPV=" + (1 + ExpectedSamples));
            Check("PER_SAMPLE_POSE_ONLY", world.PoseOnlySampleCount == poseOnly + ExpectedSamples,
                "actualDelta=" + (world.PoseOnlySampleCount - poseOnly) + " expectedDelta=" + ExpectedSamples);
            Check("NO_SPACE_RECHECK", world.BoundaryPredictionCount == prediction && world.IssuedCertificateCount == issued
                && world.RecheckCount == recheck && world.RebuildCount == rebuild && world.ExpansionCount == expansion);
            Check("FINAL_REGISTRATION", PoseIs(final, target, 1 + ExpectedSamples, shape, plan)
                && SameRegistration(before, final) && InOneBucket(world, entity) && world.GetState(observer, entity) == Zone.Visible);
            Check("FINAL_CERT_TICKET", SameProof(world, entity, certificate, appointment)
                && NativeTicketLive(world, scheduler, wheel, appointment) && world.ProcessedDueCount == due);
            Check("NO_ZONE_DELTA", notices == 0);
            Check("REPEAT_UNCHANGED", world.Tick(50) == TickStatus.Unchanged && world.PublishedVersion == 2
                && world.NowTick == 50 && world.PendingStagedCount == 0
                && world.TryGetPublishedEntity(entity, out HostEntitySnapshot repeat)
                && PoseIs(repeat, target, 1 + ExpectedSamples, shape, plan) && SameRegistration(before, repeat)
                && world.PoseOnlySampleCount == poseOnly + ExpectedSamples && world.ProcessedDueCount == due
                && world.RecheckCount == recheck && world.BoundaryPredictionCount == prediction && world.IssuedCertificateCount == issued
                && SameProof(world, entity, certificate, appointment) && NativeTicketLive(world, scheduler, wheel, appointment)
                && notices == 0);
        }

        private static bool PoseIs(HostEntitySnapshot snapshot, Position p, long version, ShapeConfig shape, MotionPlan plan)
        {
            return snapshot.X == p.X && snapshot.Y == p.Y && snapshot.Z == p.Z && snapshot.PoseVersion == version
                && snapshot.Shape == shape && snapshot.ShapeVersion == 1 && snapshot.Orientation == Rotation.Identity
                && snapshot.HasPlan && snapshot.Plan == plan;
        }

        private static bool SameRegistration(HostEntitySnapshot before, HostEntitySnapshot after)
        {
            return before.FatBounds == after.FatBounds && before.ReservationRevision == after.ReservationRevision
                && before.ReservationDueTick == after.ReservationDueTick && after.RegisteredCells.Length == 1
                && after.RegisteredCells[0] == cell;
        }

        private static bool InOneBucket(PublicAoiWorld world, EntityHandle entity)
        {
            Span<EntityHandle> buffer = new EntityHandle[4];
            ReadCount result = world.ReadPublishedCell(cell, buffer);
            return result.Status == ReadStatus.Complete && result.Required == 1 && result.Written == 1 && buffer[0] == entity;
        }

        private static bool SameProof(PublicAoiWorld world, EntityHandle entity, SafetyCertificate certificate, EntityAppointment appointment)
        {
            return world.TryGetCertificate(entity, out SafetyCertificate current) && current == certificate
                && world.TryGetAppointment(entity, out EntityAppointment ticket) && ticket == appointment;
        }

        private static object Field(object owner, string name)
        {
            FieldInfo field = owner.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public)
                ?? throw new MissingFieldException(owner.GetType().Name, name);
            return field.GetValue(owner) ?? throw new InvalidOperationException("Null field " + name);
        }

        private static object Scheduler(PublicAoiWorld world)
        {
            return Field(Field(Field(world, "host"), "dueBook"), "scheduler");
        }

        /// <summary>仅只读真实原生轮槽与adapter条目，校验物理票确实未被取消、重签或切轮。</summary>
        private static bool NativeTicketLive(PublicAoiWorld world, object scheduler, object wheel, EntityAppointment appointment)
        {
            if (!ReferenceEquals(Scheduler(world), scheduler) || !ReferenceEquals(Field(scheduler, "wheel"), wheel))
            {
                return false;
            }

            int slot = (int)Field(appointment.Ticket, "Slot");
            object[] values = { slot, 0u };
            MethodInfo due = wheel.GetType().GetMethod("TryGetDue")
                ?? throw new MissingMethodException("FishMMO.TimerWheel", "TryGetDue");
            if (!(bool)due.Invoke(wheel, values)! || (uint)values[1] != appointment.DueTick)
            {
                return false;
            }

            object entry = ((Array)Field(scheduler, "entries")).GetValue(slot)
                ?? throw new InvalidOperationException("Missing actual ticket entry.");
            return (long)Field(entry, "Due") == appointment.DueTick
                && (DeadlineOwner)Field(entry, "Owner") == new DeadlineOwner(appointment.Entity.Slot, appointment.Entity.Generation)
                && (long)Field(entry, "SlotGeneration") == (long)Field(appointment.Ticket, "Generation")
                && (long)Field(entry, "Revision") == (long)Field(appointment.Ticket, "Revision")
                && (long)Field(scheduler, "epoch") == (long)Field(appointment.Ticket, "Epoch")
                && Field(entry, "Location").ToString() == "Wheel";
        }

        private static void Check(string label, bool condition, string detail = "")
        {
            string full = Prefix + "." + label;
            if (!labels.Add(full))
            {
                throw new InvalidOperationException("Duplicate label " + full);
            }

            if (!condition)
            {
                failed++;
                Console.WriteLine("FAIL " + full + " :: " + detail);
                throw new AssertionFailure(full);
            }

            passed++;
            Console.WriteLine("PASS " + full);
        }

        /// <summary>区别实际断言红与夹具编译、反射或其他执行异常。</summary>
        private sealed class AssertionFailure : Exception
        {
            internal AssertionFailure(string label) : base(label)
            {
            }
        }
    }
}

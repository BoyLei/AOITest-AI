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
using WorldSpatial.V1.MovementInput;
using WorldSpatial.V1.Ports;
using WorldSpatial.V1.Prediction.Boundaries;
using WorldSpatial.V1.Prediction.Safety;

namespace WorldSpatial.T04.G05.Independent
{
    /// <summary>真实A10维护/公开查询分离及A03、A08本地事务小用例，不代表最终宿主Tick原子性。</summary>
    internal static class Program
    {
        private static readonly ShapeConfig shape = new(ShapeKind.Box, default, new Position(1, 1, 1), 0, 0);
        private static readonly MotionPlan originalPlan = new(new Position(5, 0, 0), 1000, 1, MotionTrust.GuaranteedLinear);
        private static readonly MotionPlan replacementPlan = new(new Position(-2, 0, 0), 1000, 2, MotionTrust.GuaranteedLinear);
        private static readonly HashSet<string> labels = new(StringComparer.Ordinal);
        private static int passed;
        private static int failed;
        private static int errors;
        private static long worldId = 19600;

        private static int Main(string[] args)
        {
            if (args.Length != 0)
            {
                Console.Error.WriteLine("REJECT G05.ARGUMENT");
                return 2;
            }

            Assembly assembly = typeof(SafetyWindowBook).Assembly;
            Console.WriteLine("A10_DLL " + assembly.Location);
            Console.WriteLine("A10_SHA256 " + Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(assembly.Location))).ToLowerInvariant());
            Run("SAFE_COMMIT", SafeCommit);
            Run("WORKING_REPLAN", WorkingReplan);
            Run("REVOKE_FAULT", RevokeFault);
            Run("ISSUE_FAULT", IssueFault);
            Run("RENEW_ABORT", RenewAbort);
            Run("NEW_CERT_ABORT", NewCertAbort);
            Run("REJECT_ABORT", RejectAbort);
            Console.WriteLine("SUMMARY assertions=" + (passed + failed) + " passed=" + passed + " failures=" + failed + " errors=" + errors);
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
                // 独立小世界失败后，其余仍执行并留实证。
            }
            catch (Exception error)
            {
                errors++;
                Console.Error.WriteLine("UNEXPECTED " + name + " " + error);
            }
        }

        private static void SafeCommit()
        {
            var c = new Context("SAFE_COMMIT");
            c.Begin();
            Check(c, "SAMPLE_50", c.Book.ApplyOrdinarySample(c.Entity, Point(4.25), 50).Status == SafetySampleStatus.PoseOnly);
            Check(c, "SAMPLE_100", c.Book.ApplyOrdinarySample(c.Entity, Point(4.5), 100).Status == SafetySampleStatus.PoseOnly);
            Check(c, "LATEST_REAL_POSES", c.Latest().Position == Point(4.5) && c.Latest().PoseVersion == 3
                && c.Latest().MotionPlan == originalPlan && c.Movement.PendingCount == 0);
            Check(c, "COMMITTED_POSE_CERT_STILL_OLD", c.PublicOld() && c.Working(out SafetyCertificate active) && active == c.OldCertificate
                && c.JournalCount == 0 && c.Book.CertificateCount == c.OldCount);
            Check(c, "NO_SPACE_CHECK", c.Book.PoseOnlySampleCount == c.InitialCounts.PoseOnly + 2
                && c.Book.BoundaryPredictionCount == c.InitialCounts.Prediction && c.Book.IssuedCertificateCount == c.InitialCounts.Issued
                && c.Book.RecheckSampleCount == c.InitialCounts.Recheck && SameRegion(c.OldRegion, c.ReadRegion(c.Entity)));
            c.Install();
            Check(c, "INSTALL_STILL_NOT_PUBLISHED", c.PublicOld());
            c.Complete();
            Check(c, "COMMITTED_POSE_ONLY", c.Public().Position == Point(4.5) && c.Public().PoseVersion == 3
                && c.Book.TryGetCertificate(c.Entity, out SafetyCertificate after) && after == c.OldCertificate && c.JournalCount == 0);
            Check(c, "UNTOUCHED_NEIGHBOR", c.NeighborUnchanged() && c.Index.Version == c.IndexVersion);
        }

        private static void WorkingReplan()
        {
            var c = new Context("WORKING_REPLAN");
            c.Begin();
            Check(c, "FIRST_SAMPLE", c.Book.ApplyOrdinarySample(c.Entity, Point(4.25), 50).Status == SafetySampleStatus.PoseOnly);
            SafetyOperationResult result = c.Book.ApplyMotionChange(c.Entity, replacementPlan, 50);
            Check(c, "REPLAN_REALLY_REISSUED", result.Status == SafetyOperationStatus.Reissued && NewCertificate(c, result.Certificate)
                && c.Working(out SafetyCertificate work) && work == result.Certificate);
            Check(c, "NEW_WORKING_POSE_AND_PLAN", c.Latest().PoseVersion == 2 && c.Latest().Position == Point(4.25)
                && c.Latest().MotionPlan == replacementPlan && c.ReadRegion(c.Entity).Pose.Position == Point(4.25));
            Check(c, "PUBLIC_CERT_STILL_OLD", c.PublicOld() && c.JournalCount == 1
                && c.Book.IssuedCertificateCount == c.InitialCounts.Issued + 1 && c.Book.RevokedCertificateCount == c.InitialCounts.Revoked + 1);
            Check(c, "SECOND_SAMPLE_FOLLOWS_NEW_PLAN", c.Book.ApplyOrdinarySample(c.Entity, Point(4.15), 100).Status == SafetySampleStatus.PoseOnly
                && c.Latest().PoseVersion == 3 && c.Latest().Position == Point(4.15)
                && c.Book.PoseOnlySampleCount == c.InitialCounts.PoseOnly + 2);
            Check(c, "PRE_INSTALL_OLD_AND_WORKING_DISTINCT", c.PublicOld() && c.Working(out SafetyCertificate latest) && latest == result.Certificate
                && c.Book.BoundaryPredictionCount == c.InitialCounts.Prediction + 1);
            c.Install();
            Check(c, "INSTALL_STILL_OLD_CERT", c.PublicOld() && c.Working(out SafetyCertificate installed) && installed == result.Certificate);
            c.Complete();
            Check(c, "COMMIT_NEW_CERT_AND_POSE", c.Public().Position == Point(4.15) && c.Public().PoseVersion == 3
                && c.Book.TryGetCertificate(c.Entity, out SafetyCertificate committed) && committed == result.Certificate
                && c.JournalCount == 0 && c.Book.CertificateCount == c.OldCount && c.NeighborUnchanged());
        }

        private static void RevokeFault()
        {
            var c = new Context("REVOKE_FAULT");
            c.Begin();
            Check(c, "BEFORE_REVOKE_REAL_POSE", c.Book.ApplyOrdinarySample(c.Entity, Point(4.25), 50).Status == SafetySampleStatus.PoseOnly
                && c.Latest().Position == Point(4.25) && c.Latest().PoseVersion == 2);
            int hits = 0;
            c.Hook(phase =>
            {
                if (phase == "revoke")
                {
                    hits++;
                    Check(c, "REAL_CERT_REMOVED_BEFORE_THROW", !c.Working(out _) && !c.Raw.Contains(c.Entity)
                        && c.PublicOld() && c.Book.CertificateCount == c.OldCount && c.JournalCount == 1
                        && c.Book.RevokedCertificateCount == c.InitialCounts.Revoked + 1);
                    throw new Injected();
                }
            });
            bool thrown = Fault(c, () => c.Book.ApplyMotionChange(c.Entity, replacementPlan, 50));
            Check(c, "TRUE_REVOKE_FAILURE", thrown && hits == 1 && c.Latest().PoseVersion == 2);
            c.Rollback();
            Check(c, "ALL_LOCAL_ORIGINALS_RESTORED", c.Restored());
            c.Begin();
            Check(c, "REUSE_VALID_ORIGINAL_CERT", c.Book.ApplyOrdinarySample(c.Entity, Point(4.25), 50).Status == SafetySampleStatus.PoseOnly);
            c.Rollback();
            Check(c, "SECOND_ABORT_RESTORED", c.Restored());
        }

        private static void IssueFault()
        {
            var c = new Context("ISSUE_FAULT");
            c.Begin();
            Check(c, "REAL_FIRST_SAMPLE", c.Book.ApplyOrdinarySample(c.Entity, Point(4.25), 50).Status == SafetySampleStatus.PoseOnly);
            int hits = 0;
            SafetyCertificate rejected = default;
            c.Hook(phase =>
            {
                if (phase == "issue")
                {
                    hits++;
                    bool exists = c.Working(out rejected);
                    Check(c, "REAL_REPLACEMENT_INSERTED_BEFORE_THROW", exists && NewCertificate(c, rejected)
                        && (SafetyCertificate)c.Raw[c.Entity]! == rejected && c.PublicOld()
                        && c.Book.IssuedCertificateCount == c.InitialCounts.Issued + 1
                        && c.Book.RevokedCertificateCount == c.InitialCounts.Revoked + 1 && c.JournalCount == 1);
                    Check(c, "ACTUAL_A03_A08_NEW_WORK", c.Latest().Position == Point(4.25) && c.Latest().MotionPlan == replacementPlan
                        && c.ReadRegion(c.Entity).Pose.Position == Point(4.25) && c.ReadRegion(c.Entity).Plan == replacementPlan
                        && c.ReadRegion(c.Entity).Reservation.Revision == rejected.ReservationRevision);
                    throw new Injected();
                }
            });
            bool thrown = Fault(c, () => c.Book.ApplyMotionChange(c.Entity, replacementPlan, 50));
            Check(c, "TRUE_ISSUE_FAILURE", thrown && hits == 1 && rejected.MotionRevision == 2);
            FatReservation rejectedReservation = c.ReadRegion(c.Entity).Reservation;
            c.Rollback();
            Check(c, "OLD_POSE_REGION_CERT_COUNTERS_RESTORED", c.Restored()
                && !c.Backend.IsReservationCurrent(rejectedReservation) && c.Backend.IsReservationCurrent(c.OldRegion.Reservation));
        }

        private static void RenewAbort()
        {
            var c = new Context("RENEW_ABORT");
            c.Begin();
            SafetySampleResult result = c.Book.ApplyOrdinarySample(c.Entity, Point(5), 200);
            Check(c, "EXPIRY_REALLY_RECHECKED", result.Status == SafetySampleStatus.RecheckedAndReissued
                && result.Certificate.StartPosition == Point(5) && result.Certificate.PoseVersion == 2
                && result.Certificate.IssuedTick == 200 && result.Certificate.ExpiresTick == 400
                && result.Certificate.Plan == originalPlan);
            Check(c, "REAL_RENEW_COUNTS", c.Book.RecheckSampleCount == c.InitialCounts.Recheck + 1
                && c.Book.IssuedCertificateCount == c.InitialCounts.Issued + 1 && c.Book.RevokedCertificateCount == c.InitialCounts.Revoked + 1
                && c.Book.BoundaryPredictionCount == c.InitialCounts.Prediction + 1 && c.PublicOld() && c.JournalCount == 1);
            c.Rollback();
            Check(c, "RENEW_OLD_ACTUAL_REGION_CERT", c.Restored());
        }

        private static void NewCertAbort()
        {
            var c = new Context("NEW_CERT_ABORT", false);
            c.Begin();
            SafetyIssueResult created = c.Book.IssueCertificate(c.Entity, 0);
            Check(c, "INSERT_FROM_ABSENT", created.Status == SafetyIssueStatus.Issued
                && c.Working(out SafetyCertificate active) && active == created.Certificate && c.Raw.Contains(c.Entity)
                && c.JournalCount == 1 && c.Book.IssuedCertificateCount == c.InitialCounts.Issued + 1);
            Check(c, "NEW_CERT_NOT_PUBLIC", !c.Book.TryGetCertificate(c.Entity, out _) && c.Book.CertificateCount == c.OldCount);
            c.Rollback();
            Check(c, "ABSENT_ORIGINAL_RESTORED", c.Restored() && !c.Raw.Contains(c.Entity) && !c.Working(out _));
            c.Begin();
            SafetyIssueResult reissue = c.Book.IssueCertificate(c.Entity, 0);
            Check(c, "REISSUE_CANDIDATE_AGAIN", reissue.Status == SafetyIssueStatus.Issued);
            c.Install();
            c.Complete();
            Check(c, "COMMITTED_NEW_CERT", c.Book.TryGetCertificate(c.Entity, out SafetyCertificate committed) && committed == reissue.Certificate
                && c.Book.CertificateCount == c.OldCount + 1 && c.JournalCount == 0);
        }

        private static void RejectAbort()
        {
            var c = new Context("REJECT_ABORT");
            EntityHandle unregistered = c.Movement.Create(303, Point(6), shape);
            c.Movement.Commit();
            Check(c, "REAL_UNREGISTERED_BACKEND", unregistered != default && c.Movement.TryGetPublished(unregistered, out EntitySnapshot prior)
                && prior.Position == Point(6) && !c.Backend.TryGetSnapshot(unregistered, out _));
            c.Begin();
            SafetySampleResult result = c.Book.ApplyForcedDisplacement(unregistered, Point(6.25), 50);
            Check(c, "RECHECK_REAL_REJECTION", result.Status == SafetySampleStatus.RecheckRejected
                && c.Book.RejectedSampleCount == c.InitialCounts.Rejected + 1 && c.JournalCount == 0);
            c.Rollback();
            Check(c, "REJECTION_COUNT_AND_POSE_RESTORED", c.Restored() && c.Movement.TryGetLatest(unregistered, out EntitySnapshot actual)
                && actual.Position == Point(6) && actual.PoseVersion == 1);
        }

        private static bool Fault(Context c, Action act)
        {
            try
            {
                act();
                return false;
            }
            catch (Injected)
            {
                return true;
            }
            finally
            {
                c.Hook(null);
            }
        }

        private static Position Point(double x) => new(x, 0, 4);

        private static bool NewCertificate(Context c, SafetyCertificate certificate) => certificate.Entity == c.Entity
            && certificate.Plan == replacementPlan && certificate.StartPosition == Point(4.25) && certificate.PoseVersion == 2
            && certificate.IssuedTick == 50 && certificate.ExpiresTick == 250 && certificate.ShapeVersion == 1
            && certificate.ReservationRevision > c.OldCertificate.ReservationRevision;

        private static bool SameRegion(FatRegionSnapshot old, FatRegionSnapshot actual) =>
            actual.Entity == old.Entity && actual.FatBounds == old.FatBounds && actual.TightBounds == old.TightBounds
            && actual.Pose == old.Pose && actual.Shape == old.Shape && actual.Plan == old.Plan
            && actual.Reservation == old.Reservation && actual.RegisteredCells.SequenceEqual(old.RegisteredCells);

        private static (long Issued, long Revoked, long PoseOnly, long Recheck, long Rejected, long Prediction) Counts(SafetyWindowBook book) =>
            (book.IssuedCertificateCount, book.RevokedCertificateCount, book.PoseOnlySampleCount,
                book.RecheckSampleCount, book.RejectedSampleCount, book.BoundaryPredictionCount);

        private static object Field(object obj, string name) => obj.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)?.GetValue(obj)
            ?? throw new MissingFieldException(name);

        private static void Call(object obj, string name)
        {
            MethodInfo method = obj.GetType().GetMethod(name, BindingFlags.Instance | BindingFlags.NonPublic) ?? throw new MissingMethodException(name);
            method.Invoke(obj, null);
        }

        private static void Check(Context c, string label, bool condition)
        {
            string full = "G05." + c.Label + "." + label;
            if (!labels.Add(full))
            {
                throw new InvalidOperationException("Duplicate label " + full);
            }

            if (!condition)
            {
                failed++;
                Console.WriteLine("FAIL " + full);
                throw new AssertionFailure();
            }

            passed++;
            Console.WriteLine("PASS " + full);
        }

        /// <summary>本局部场景断言失败，保留其它场景继续运行。</summary>
        private sealed class AssertionFailure : Exception
        {
        }

        /// <summary>仅真实证书写后注入的故障。</summary>
        private sealed class Injected : Exception
        {
        }

        /// <summary>真实A03/A08/A10事务参与者，快照和原证在所有操作前读取，不以最终输出倒推旧值。</summary>
        private sealed class Context
        {
            private readonly EntitySnapshot neighborPose;
            private readonly FatRegionSnapshot neighborRegion;
            private readonly SafetyCertificate neighborCertificate;
            private readonly bool oldHadCertificate;

            internal Context(string label, bool issueOriginal = true)
            {
                Label = label;
                WorldSession owner = new(++worldId, 1);
                Index = new CellMembershipIndex(owner);
                Movement = new MovementInputStore(owner, 8);
                Backend = new FatRegionBackend(owner, Index, new OnDemandGeometry(), new FatRegionSettings(IndexLayer.Coarse, 8, 0.25, 1000, 200));
                Book = new SafetyWindowBook(owner, Movement, Backend, RegionLimits.None);
                Entity = Register(101, 4);
                Neighbor = Register(202, 5);
                OldPose = Public();
                OldRegion = ReadRegion(Entity);
                neighborPose = Public(Neighbor);
                neighborRegion = ReadRegion(Neighbor);
                var neighborIssue = Book.IssueCertificate(Neighbor, 0);
                Check(this, "NEIGHBOR_CERT_REAL", neighborIssue.Status == SafetyIssueStatus.Issued);
                neighborCertificate = neighborIssue.Certificate;
                oldHadCertificate = issueOriginal;
                if (issueOriginal)
                {
                    SafetyIssueResult result = Book.IssueCertificate(Entity, 0);
                    Check(this, "REAL_ORIGINAL_CERT", result.Status == SafetyIssueStatus.Issued && result.Certificate.StartPosition == Point(4)
                        && result.Certificate.Plan == originalPlan && result.Certificate.IssuedTick == 0 && result.Certificate.ExpiresTick == 200
                        && result.Certificate.PoseVersion == 1);
                    OldCertificate = result.Certificate;
                }

                OldCount = Book.CertificateCount;
                InitialCounts = Counts(Book);
                IndexVersion = Index.Version;
                Check(this, "REAL_ORIGINAL_POSE_REGION", OldPose.Position == Point(4) && OldPose.PoseVersion == 1
                    && OldPose.MotionPlan == originalPlan && OldRegion.Pose.Position == Point(4) && OldRegion.Plan == originalPlan
                    && OldRegion.RegisteredCells.Count == 1 && OldRegion.RegisteredCells[0] == new CellKey(IndexLayer.Coarse, 0, 0)
                    && PublicOld() && NeighborUnchanged() && JournalCount == 0);
            }

            internal string Label { get; }
            internal CellMembershipIndex Index { get; }
            internal MovementInputStore Movement { get; }
            internal FatRegionBackend Backend { get; }
            internal SafetyWindowBook Book { get; }
            internal EntityHandle Entity { get; }
            internal EntityHandle Neighbor { get; }
            internal EntitySnapshot OldPose { get; }
            internal FatRegionSnapshot OldRegion { get; }
            internal SafetyCertificate OldCertificate { get; }
            internal int OldCount { get; }
            internal long IndexVersion { get; }
            internal (long Issued, long Revoked, long PoseOnly, long Recheck, long Rejected, long Prediction) InitialCounts { get; }
            internal IDictionary Raw => (IDictionary)Field(Book, "certificates");
            internal int JournalCount => ((IDictionary)Field(Book, "certificateBefore")).Count;

            internal EntitySnapshot Public() => Public(Entity);

            internal EntitySnapshot Public(EntityHandle handle) => Movement.TryGetPublished(handle, out EntitySnapshot value) ? value : throw new InvalidOperationException("No public pose");

            internal EntitySnapshot Latest() => Movement.TryGetLatest(Entity, out EntitySnapshot value) ? value : throw new InvalidOperationException("No working pose");

            internal FatRegionSnapshot ReadRegion(EntityHandle handle) => Backend.TryGetSnapshot(handle, out FatRegionSnapshot result) ? result : throw new InvalidOperationException("No region");

            internal bool PublicOld() => Public() == OldPose && Book.TryGetCertificate(Entity, out SafetyCertificate actual) == oldHadCertificate
                && (!oldHadCertificate || actual == OldCertificate) && Book.CertificateCount == OldCount;

            internal bool NeighborUnchanged() => Public(Neighbor) == neighborPose && SameRegion(neighborRegion, ReadRegion(Neighbor))
                && Book.TryGetCertificate(Neighbor, out SafetyCertificate cert) && cert == neighborCertificate;

            internal bool Restored() => PublicOld() && Latest() == OldPose && SameRegion(OldRegion, ReadRegion(Entity))
                && Backend.IsReservationCurrent(OldRegion.Reservation) && Book.CertificateCount == OldCount && Raw.Count == OldCount
                && Counts(Book) == InitialCounts && JournalCount == 0 && NeighborUnchanged() && Index.Version == IndexVersion;

            internal bool Working(out SafetyCertificate certificate)
            {
                MethodInfo method = Book.GetType().GetMethod("TryGetWorkingCertificate", BindingFlags.Instance | BindingFlags.NonPublic)
                    ?? throw new MissingMethodException("TryGetWorkingCertificate");
                object[] args = { Entity, default(SafetyCertificate) };
                bool exists = (bool)method.Invoke(Book, args)!;
                certificate = (SafetyCertificate)args[1];
                return exists;
            }

            internal void Hook(Action<string>? hook)
            {
                PropertyInfo property = Book.GetType().GetProperty("AfterCertificateWrite", BindingFlags.Instance | BindingFlags.NonPublic)
                    ?? throw new MissingMemberException("AfterCertificateWrite");
                property.SetValue(Book, hook);
            }

            internal void Begin()
            {
                Movement.BeginTransaction();
                Call(Movement, "BeginSnapshotTransaction");
                Call(Backend, "BeginRegionTransaction");
                Call(Book, "BeginCertificateTransaction");
            }

            internal void Install() => Call(Movement, "InstallSnapshotTransaction");

            internal void Complete()
            {
                Call(Movement, "CompleteSnapshotTransaction");
                Call(Backend, "CompleteRegionTransaction");
                Call(Book, "CompleteCertificateTransaction");
                Movement.EndTransaction();
            }

            internal void Rollback()
            {
                Call(Book, "RollbackCertificateTransaction");
                Call(Backend, "RollbackRegionTransaction");
                Call(Movement, "RollbackSnapshotTransaction");
                Movement.Handles.AbortPending();
                Movement.EndTransaction();
            }

            private EntityHandle Register(long id, double x)
            {
                EntityHandle handle = Movement.Create(id, Point(x), shape);
                if (handle == default || Movement.SetMotion(handle, originalPlan) != WriteStatus.Queued)
                {
                    throw new InvalidOperationException("Create/setup plan failed");
                }

                Movement.Commit();
                var pose = new RealPose(handle, Point(x), Rotation.Identity, 1, 1);
                if (Backend.Register(handle, pose, shape, originalPlan, 0).Outcome != FatRegionOutcome.Registered)
                {
                    throw new InvalidOperationException("Register real A08 failed");
                }

                return handle;
            }
        }
    }
}

using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using WorldSpatial.V1.Contracts;
using WorldSpatial.V1.Membership.Delta;
using WorldSpatial.V1.Ports;

namespace WorldSpatial.T04.G02.Independent
{
    /// <summary>G02作者小模块验证：真实A06格成员事务逐项逆操作账与局部故障回滚，不宣称宿主或整卡验收。</summary>
    internal static class Program
    {
        private static readonly HashSet<string> labels = new(StringComparer.Ordinal);
        private static int checkedCount;
        private static int failed;
        private static int errors;
        private static long worldId = 22600;
        private static string firstFailure = string.Empty;

        private static int Main(string[] args)
        {
            if (args.Length != 0)
            {
                Console.Error.WriteLine("REJECT G02.ARGUMENT");
                return 2;
            }
            PrintBindings();
            Run("P_MULTI_SHARED_AND_COMPLETE", PositiveMultiSharedAndComplete);
            Run("N_ADD_FAULT", NegativeFirstBucketAddFault);
            Run("N_CLEAR_FAULT", NegativeFirstBucketClearFault);
            Run("N_MULTI_SAME_HANDLE", NegativeMultiSameHandle);
            Run("N_SAME_SLOT_NEW_GENERATION", NegativeSameSlotNewGeneration);
            Run("N_UNCHANGED_FIRST_WATERMARK", NegativeUnchangedFirstWatermark);
            Run("LEGACY_NO_TRANSACTION", LegacyNoTransaction);
            Run("GUARDS_AND_REJECTED", GuardsAndRejected);
            Console.WriteLine("SUMMARY assertions=" + (checkedCount + failed) + " passed=" + checkedCount
                + " failures=" + failed + " errors=" + errors);
            if (firstFailure.Length > 0)
            {
                Console.WriteLine("FIRST_FAILURE " + firstFailure);
            }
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
            }
            catch (Exception error)
            {
                errors++;
                Console.Error.WriteLine("UNEXPECTED " + name + ": " + error);
            }
        }

        private static void Check(string label, bool pass)
        {
            if (!labels.Add(label))
            {
                throw new InvalidOperationException("Duplicate label " + label);
            }
            if (!pass)
            {
                failed++;
                if (firstFailure.Length == 0)
                {
                    firstFailure = label;
                }
                Console.WriteLine("FAIL " + label);
                throw new AssertionFailure();
            }
            checkedCount++;
            Console.WriteLine("PASS " + label);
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

        private static void PrintBindings()
        {
            string world = FindWorldRoot();
            string suite = Path.Combine(world, "tests", "Independent", "T04G02");
            List<string> productFiles = EnumerateProductFiles(world).ToList();
            List<string> suiteFiles = EnumerateSuiteFiles(suite).ToList();
            Console.WriteLine("WORKTREE_WORLD " + world);
            Console.WriteLine("PRODUCT_SOURCE_SHA256 "
                + FileDigest(Path.Combine(world, "Membership", "Delta", "CellMembershipIndex.cs")));
            Console.WriteLine("PRODUCT_CLOSURE_FILES " + productFiles.Count + " PRODUCT_CLOSURE_SHA256 "
                + TreeDigest(world, productFiles));
            Console.WriteLine("SUITE_CLOSURE_FILES " + suiteFiles.Count + " SUITE_CLOSURE_SHA256 "
                + TreeDigest(suite, suiteFiles));
            RequireDllBinding("A06", typeof(CellMembershipIndex).Assembly,
                Path.Combine(world, "Membership", "Delta", "bin", "Release", "net10.0", "WorldSpatial.A06.dll"));
            RequireDllBinding("CONTRACTS", typeof(EntityHandle).Assembly,
                Path.Combine(world, "Contracts", "bin", "Release", "net10.0", "WorldSpatial.Contracts.dll"));
            RequireDllBinding("TEST", typeof(Program).Assembly,
                Path.Combine(world, "tests", "Independent", "T04G02", "bin", "Release", "net10.0",
                    "WorldSpatial.T04.G02.Independent.dll"));
            Console.WriteLine("TEST_HOOK BeforeBucketWrite");
        }

        private static string FindWorldRoot()
        {
            string? current = Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory);
            while (!string.IsNullOrEmpty(current))
            {
                string candidate = Path.Combine(current, "Experiments", "AOI", "WorldSpatialV1");
                if (Directory.Exists(candidate))
                {
                    return candidate;
                }
                current = Path.GetDirectoryName(current);
            }
            throw new InvalidOperationException("无法定位 WorldSpatialV1 根目录: " + AppContext.BaseDirectory);
        }

        private static IEnumerable<string> EnumerateProductFiles(string world)
        {
            var files = new List<string>();
            AddProductFiles(Path.Combine(world, "Contracts"), files);
            AddProductFiles(Path.Combine(world, "Membership", "Delta"), files);
            files.Sort(StringComparer.Ordinal);
            return files;
        }

        private static void AddProductFiles(string directory, List<string> files)
        {
            foreach (string file in Directory.EnumerateFiles(directory, "*", SearchOption.AllDirectories))
            {
                string relative = Path.GetRelativePath(directory, file);
                string[] parts = relative.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                if (parts.Any(part => part is "bin" or "obj" or "SelfTest" or "Probe" or "tests" or "evidence"))
                {
                    continue;
                }
                if (!file.EndsWith(".cs", StringComparison.Ordinal)
                    && !file.EndsWith(".csproj", StringComparison.Ordinal))
                {
                    continue;
                }
                files.Add(file);
            }
        }

        private static IEnumerable<string> EnumerateSuiteFiles(string suite)
        {
            var files = new List<string>();
            foreach (string file in Directory.EnumerateFiles(suite, "*", SearchOption.AllDirectories))
            {
                string relative = Path.GetRelativePath(suite, file);
                string[] parts = relative.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                if (parts.Any(part => part is "bin" or "obj"))
                {
                    continue;
                }
                files.Add(file);
            }
            files.Sort(StringComparer.Ordinal);
            return files;
        }

        private static string FileDigest(string path)
        {
            return Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path))).ToLowerInvariant();
        }

        private static string TreeDigest(string baseDirectory, IEnumerable<string> files)
        {
            var builder = new StringBuilder();
            foreach (string file in files.OrderBy(path => Path.GetRelativePath(baseDirectory, path), StringComparer.Ordinal))
            {
                builder.Append(FileDigest(file)).Append("  ")
                    .Append(Path.GetRelativePath(baseDirectory, file).Replace('\\', '/')).Append('\n');
            }
            return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(builder.ToString()))).ToLowerInvariant();
        }

        private static void RequireDllBinding(string label, Assembly assembly, string projectDll)
        {
            string runtimeDll = assembly.Location;
            string runtimeSha = FileDigest(runtimeDll);
            string projectSha = File.Exists(projectDll) ? FileDigest(projectDll) : "MISSING";
            Console.WriteLine(label + "_RUNTIME " + runtimeDll);
            Console.WriteLine(label + "_RUNTIME_SHA256 " + runtimeSha);
            Console.WriteLine(label + "_PROJECT " + projectDll);
            Console.WriteLine(label + "_PROJECT_SHA256 " + projectSha);
            if (runtimeSha != projectSha)
            {
                throw new InvalidOperationException("DLL 绑定不一致 " + label);
            }
        }

        private static CellKey Cell(int x, int z)
        {
            return new CellKey(IndexLayer.Coarse, x, z);
        }

        private static (long Version, long Adds, long Removes, long Visits) CountersOf(Fixture fixture)
        {
            return (fixture.Index.Version, fixture.Index.BucketAdds, fixture.Index.BucketRemoves, fixture.Index.BucketVisits);
        }

        private static void PositiveMultiSharedAndComplete()
        {
            const string P = "G02.P_MULTI_SHARED_AND_COMPLETE";
            var fixture = new Fixture();
            EntityHandle e1 = fixture.Handle(0);
            EntityHandle e2 = fixture.Handle(1);
            EntityHandle e3 = fixture.Handle(2);
            CellKey c1 = Cell(1, 0);
            CellKey c2 = Cell(2, 0);
            CellKey c3 = Cell(3, 0);
            CellKey c4 = Cell(4, 0);
            CellKey c5 = Cell(5, 0);
            CellKey[] cells = { c1, c2, c3, c4, c5 };
            EntityHandle[] handles = { e1, e2, e3 };
            int[] slots = { 0, 1, 2 };
            MembershipUpdate first = fixture.Index.SetMembership(e1, new[] { c1, c2 });
            MembershipUpdate second = fixture.Index.SetMembership(e2, new[] { c1, c3 });
            Check(P + ".SETUP", first.Status == MembershipChangeStatus.Applied && first.Version == 1
                && first.AddedCount == 2 && first.RemovedCount == 0
                && second.Status == MembershipChangeStatus.Applied && second.Version == 2
                && second.AddedCount == 2 && second.RemovedCount == 0);
            HashSet<EntityHandle> bucketC1 = fixture.Bucket(c1);
            HashSet<EntityHandle> bucketC2 = fixture.Bucket(c2);
            HashSet<EntityHandle> bucketC3 = fixture.Bucket(c3);
            HashSet<CellKey> setE1 = fixture.MembershipSet(e1);
            HashSet<CellKey> setE2 = fixture.MembershipSet(e2);
            Check(P + ".INITIAL_ORACLE", CountersOf(fixture) == (2, 4, 0, 0)
                && fixture.Index.BucketCount == 3 && fixture.Index.EntityCount == 2
                && fixture.BucketIs(c1, e1, e2) && fixture.BucketIs(c2, e1) && fixture.BucketIs(c3, e2)
                && !fixture.HasBucket(c4) && !fixture.HasBucket(c5)
                && fixture.MembershipIs(e1, c1, c2) && fixture.MembershipIs(e2, c1, c3)
                && !fixture.HasMembership(e3)
                && fixture.WatermarkIs(0, 1) && fixture.WatermarkIs(1, 1) && !fixture.HasWatermark(2)
                && fixture.UndoCount == 0 && fixture.WatermarkBackupCount == 0);
            StateSnapshot baseline = Capture(fixture, cells, handles, slots);
            fixture.Begin();
            Check(P + ".BEGIN", fixture.TransactionActive && fixture.UndoCount == 0);
            MembershipUpdate step1 = fixture.Index.SetMembership(e1, new[] { c1 });
            Check(P + ".TX1_SHARED_AND_EMPTY_REMOVE", step1.Status == MembershipChangeStatus.Applied
                && step1.Version == 3 && step1.AddedCount == 0 && step1.RemovedCount == 1
                && fixture.Index.BucketAdds == 4 && fixture.Index.BucketRemoves == 1
                && fixture.BucketIs(c1, e1, e2) && ReferenceEquals(bucketC1, fixture.Bucket(c1))
                && !fixture.HasBucket(c2) && fixture.BucketIs(c3, e2)
                && fixture.MembershipIs(e1, c1) && ReferenceEquals(setE1, fixture.MembershipSet(e1))
                && fixture.MembershipIs(e2, c1, c3) && ReferenceEquals(setE2, fixture.MembershipSet(e2)));
            var emptyBuffer = new EntityHandle[2];
            CellReadResult emptyRead = fixture.Index.ReadCell(c2, emptyBuffer);
            Check(P + ".TX1_EMPTY_BUCKET_READABLE", emptyRead.Status == CellReadStatus.Complete
                && emptyRead.Required == 0 && emptyRead.Written == 0 && fixture.Index.BucketVisits == 1);
            MembershipUpdate step2 = fixture.Index.SetMembership(e1, new[] { c4 });
            Check(P + ".TX2_MOVE_SHARED_NEIGHBOR_KEPT", step2.Status == MembershipChangeStatus.Applied
                && step2.Version == 4 && step2.AddedCount == 1 && step2.RemovedCount == 1
                && fixture.Index.BucketAdds == 5 && fixture.Index.BucketRemoves == 2
                && fixture.BucketIs(c1, e2) && ReferenceEquals(bucketC1, fixture.Bucket(c1))
                && fixture.MembershipIs(e1, c4) && ReferenceEquals(setE1, fixture.MembershipSet(e1))
                && fixture.MembershipIs(e2, c1, c3) && ReferenceEquals(setE2, fixture.MembershipSet(e2)));
            MembershipUpdate step3 = fixture.Index.ClearMembership(e2);
            Check(P + ".TX3_CLEAR_EMPTIES_TWO", step3.Status == MembershipChangeStatus.Applied
                && step3.Version == 5 && step3.AddedCount == 0 && step3.RemovedCount == 2
                && fixture.Index.BucketAdds == 5 && fixture.Index.BucketRemoves == 4
                && !fixture.HasBucket(c1) && !fixture.HasBucket(c3) && fixture.BucketIs(c4, e1)
                && !fixture.HasMembership(e2) && ReferenceEquals(setE2, setE2)
                && setE2.SetEquals(new[] { c1, c3 }));
            fixture.Rollback();
            Check(P + ".ROLLBACK_EXACT_STATE_AND_REFS", Matches(fixture, baseline)
                && fixture.BucketIs(c1, e1, e2) && ReferenceEquals(bucketC1, fixture.Bucket(c1))
                && fixture.BucketIs(c2, e1) && ReferenceEquals(bucketC2, fixture.Bucket(c2))
                && fixture.BucketIs(c3, e2) && ReferenceEquals(bucketC3, fixture.Bucket(c3))
                && !fixture.HasBucket(c4) && !fixture.HasBucket(c5)
                && ReferenceEquals(setE1, fixture.MembershipSet(e1))
                && ReferenceEquals(setE2, fixture.MembershipSet(e2))
                && setE1.SetEquals(new[] { c1, c2 }) && setE2.SetEquals(new[] { c1, c3 })
                && fixture.WatermarkIs(0, 1) && fixture.WatermarkIs(1, 1) && !fixture.HasWatermark(2)
                && CountersOf(fixture) == (2, 4, 0, 0) && fixture.UndoCount == 0
                && fixture.WatermarkBackupCount == 0 && !fixture.TransactionActive);
            fixture.Begin();
            MembershipUpdate committed = fixture.Index.SetMembership(e1, new[] { c1, c3 });
            fixture.Complete();
            Check(P + ".COMPLETE_PERSISTS_SHARED_ADD", committed.Status == MembershipChangeStatus.Applied
                && committed.Version == 3 && committed.AddedCount == 1 && committed.RemovedCount == 1
                && CountersOf(fixture) == (3, 5, 1, 0) && fixture.UndoCount == 0
                && fixture.WatermarkBackupCount == 0 && !fixture.TransactionActive
                && fixture.BucketIs(c1, e1, e2) && ReferenceEquals(bucketC1, fixture.Bucket(c1))
                && !fixture.HasBucket(c2) && fixture.BucketIs(c3, e1, e2)
                && ReferenceEquals(bucketC3, fixture.Bucket(c3))
                && fixture.MembershipIs(e1, c1, c3) && ReferenceEquals(setE1, fixture.MembershipSet(e1))
                && fixture.MembershipIs(e2, c1, c3));
            StateSnapshot postComplete = Capture(fixture, cells, handles, slots);
            fixture.Begin();
            MembershipUpdate cleared = fixture.Index.ClearMembership(e1);
            Check(P + ".NEW_TX_AFTER_COMPLETE_ACTIVE", cleared.Status == MembershipChangeStatus.Applied
                && cleared.Version == 4 && cleared.RemovedCount == 2 && fixture.TransactionActive
                && CountersOf(fixture) == (4, 5, 3, 0) && !fixture.HasMembership(e1)
                && fixture.BucketIs(c1, e2) && fixture.BucketIs(c3, e2));
            var neighborBuffer = new EntityHandle[2];
            CellReadResult neighborRead = fixture.Index.ReadCell(c1, neighborBuffer);
            Check(P + ".NEW_TX_REAL_READ", neighborRead.Status == CellReadStatus.Complete
                && neighborRead.Required == 1 && neighborRead.Written == 1 && neighborBuffer[0] == e2
                && fixture.Index.BucketVisits == 1);
            fixture.Rollback();
            Check(P + ".ROLLBACK_TO_POST_COMPLETE", Matches(fixture, postComplete)
                && fixture.MembershipIs(e1, c1, c3) && ReferenceEquals(setE1, fixture.MembershipSet(e1))
                && fixture.MembershipIs(e2, c1, c3) && fixture.BucketIs(c1, e1, e2)
                && fixture.BucketIs(c3, e1, e2) && CountersOf(fixture) == (3, 5, 1, 0));
            fixture.Begin();
            MembershipUpdate added = fixture.Index.SetMembership(e3, new[] { c5 });
            Check(P + ".NEW_BUCKET_AND_FIRST_WATERMARK", added.Status == MembershipChangeStatus.Applied
                && added.Version == 4 && added.AddedCount == 1 && added.RemovedCount == 0
                && fixture.BucketIs(c5, e3) && fixture.MembershipIs(e3, c5)
                && fixture.WatermarkIs(2, 1) && CountersOf(fixture) == (4, 6, 1, 0));
            fixture.Rollback();
            Check(P + ".ROLLBACK_NEW_BUCKET_AND_FIRST_WATERMARK", Matches(fixture, postComplete)
                && !fixture.HasBucket(c5) && !fixture.HasMembership(e3) && !fixture.HasWatermark(2)
                && CountersOf(fixture) == (3, 5, 1, 0) && fixture.UndoCount == 0
                && fixture.WatermarkBackupCount == 0);
        }

        private static void NegativeFirstBucketAddFault()
        {
            const string P = "G02.N_ADD_FAULT";
            var fixture = new Fixture();
            EntityHandle e1 = fixture.Handle(0);
            EntityHandle e2 = fixture.Handle(1);
            CellKey c1 = Cell(1, 0);
            CellKey c4 = Cell(4, 0);
            CellKey c5 = Cell(5, 0);
            CellKey[] cells = { c1, c4, c5 };
            EntityHandle[] handles = { e1, e2 };
            int[] slots = { 0, 1 };
            MembershipUpdate neighbor = fixture.Index.SetMembership(e2, new[] { c1 });
            Check(P + ".SETUP", neighbor.Status == MembershipChangeStatus.Applied
                && neighbor.Version == 1 && neighbor.AddedCount == 1 && neighbor.RemovedCount == 0);
            HashSet<EntityHandle> bucketC1 = fixture.Bucket(c1);
            HashSet<CellKey> setE2 = fixture.MembershipSet(e2);
            StateSnapshot baseline = Capture(fixture, cells, handles, slots);
            fixture.Begin();
            int calls = 0;
            fixture.SetHook((cell, entity) =>
            {
                calls++;
                return calls >= 2;
            });
            MembershipUpdate rejected = fixture.Index.SetMembership(e1, new[] { c4, c5 });
            fixture.SetHook(null);
            Check(P + ".PRECISE_REJECT", calls == 2 && rejected.Status == MembershipChangeStatus.Conflict
                && rejected.Version == 1 && rejected.AddedCount == 0 && rejected.RemovedCount == 0
                && fixture.Index.Version == 1 && fixture.Index.BucketAdds == 1
                && fixture.Index.BucketRemoves == 0 && fixture.TransactionActive);
            bool c4Exists = fixture.HasBucket(c4);
            bool c5Exists = fixture.HasBucket(c5);
            CellKey writtenCell = c4Exists ? c4 : c5;
            CellKey missingCell = c4Exists ? c5 : c4;
            bool exactlyOne = c4Exists != c5Exists && fixture.BucketIs(writtenCell, e1)
                && !fixture.HasBucket(missingCell);
            var writtenBuffer = new EntityHandle[2];
            CellReadResult writtenRead = fixture.Index.ReadCell(writtenCell, writtenBuffer);
            var missingBuffer = new EntityHandle[2];
            CellReadResult missingRead = fixture.Index.ReadCell(missingCell, missingBuffer);
            Check(P + ".MID_STATE_REAL_BUCKET", exactlyOne
                && writtenRead.Status == CellReadStatus.Complete && writtenRead.Required == 1
                && writtenRead.Written == 1 && writtenBuffer[0] == e1
                && missingRead.Status == CellReadStatus.Complete && missingRead.Required == 0
                && missingRead.Written == 0 && fixture.Index.BucketVisits == 2);
            Check(P + ".UNSUCCESSFUL_NO_FORWARD_WATERMARK_COUNTS",
                !fixture.HasMembership(e1) && !fixture.HasWatermark(0)
                && fixture.MembershipIs(e2, c1) && ReferenceEquals(setE2, fixture.MembershipSet(e2))
                && fixture.BucketIs(c1, e2) && ReferenceEquals(bucketC1, fixture.Bucket(c1))
                && fixture.Index.Version == 1 && fixture.Index.BucketAdds == 1
                && fixture.Index.BucketRemoves == 0 && fixture.UndoCount == 2
                && fixture.WatermarkBackupCount == 0);
            fixture.Rollback();
            Check(P + ".ROLLBACK_RESTORES_ALL", Matches(fixture, baseline)
                && !fixture.HasBucket(c4) && !fixture.HasBucket(c5) && !fixture.HasMembership(e1)
                && !fixture.HasWatermark(0) && fixture.BucketIs(c1, e2)
                && ReferenceEquals(bucketC1, fixture.Bucket(c1))
                && ReferenceEquals(setE2, fixture.MembershipSet(e2))
                && CountersOf(fixture) == (1, 1, 0, 0) && fixture.UndoCount == 0
                && fixture.WatermarkBackupCount == 0 && !fixture.TransactionActive);
        }

        private static void NegativeFirstBucketClearFault()
        {
            const string P = "G02.N_CLEAR_FAULT";
            var fixture = new Fixture();
            EntityHandle e1 = fixture.Handle(0);
            EntityHandle e2 = fixture.Handle(1);
            CellKey c1 = Cell(1, 0);
            CellKey c2 = Cell(2, 0);
            CellKey[] cells = { c1, c2 };
            EntityHandle[] handles = { e1, e2 };
            int[] slots = { 0, 1 };
            MembershipUpdate neighbor = fixture.Index.SetMembership(e2, new[] { c1 });
            MembershipUpdate target = fixture.Index.SetMembership(e1, new[] { c1, c2 });
            Check(P + ".SETUP", neighbor.Status == MembershipChangeStatus.Applied
                && target.Status == MembershipChangeStatus.Applied && target.Version == 2
                && target.AddedCount == 2 && CountersOf(fixture) == (2, 3, 0, 0));
            HashSet<EntityHandle> bucketC1 = fixture.Bucket(c1);
            HashSet<EntityHandle> bucketC2 = fixture.Bucket(c2);
            HashSet<CellKey> setE1 = fixture.MembershipSet(e1);
            HashSet<CellKey> setE2 = fixture.MembershipSet(e2);
            StateSnapshot baseline = Capture(fixture, cells, handles, slots);
            fixture.Begin();
            int calls = 0;
            fixture.SetHook((cell, entity) =>
            {
                calls++;
                return calls >= 2;
            });
            MembershipUpdate rejected = fixture.Index.ClearMembership(e1);
            fixture.SetHook(null);
            Check(P + ".PRECISE_REJECT", calls == 2 && rejected.Status == MembershipChangeStatus.Conflict
                && rejected.Version == 2 && rejected.AddedCount == 0 && rejected.RemovedCount == 0
                && fixture.Index.Version == 2 && fixture.Index.BucketAdds == 3
                && fixture.Index.BucketRemoves == 0 && fixture.TransactionActive);
            bool c1HasE1 = fixture.Buckets.TryGetValue(c1, out HashSet<EntityHandle>? currentC1)
                && currentC1.Contains(e1);
            bool c2HasE1 = fixture.Buckets.TryGetValue(c2, out HashSet<EntityHandle>? currentC2)
                && currentC2.Contains(e1);
            bool firstRemovedC1 = !c1HasE1 && c2HasE1;
            bool firstRemovedC2 = c1HasE1 && !c2HasE1;
            Check(P + ".MID_STATE_REAL_PARTIAL_WRITE", (firstRemovedC1 || firstRemovedC2)
                && fixture.BucketIs(c1, firstRemovedC1 ? new[] { e2 } : new[] { e1, e2 })
                && (firstRemovedC1
                    ? fixture.HasBucket(c2) && ReferenceEquals(bucketC2, fixture.Bucket(c2))
                        && fixture.BucketIs(c2, e1)
                    : !fixture.HasBucket(c2))
                && ReferenceEquals(bucketC1, fixture.Bucket(c1)));
            var firstBuffer = new EntityHandle[2];
            CellReadResult c1Read = fixture.Index.ReadCell(c1, firstBuffer);
            var secondBuffer = new EntityHandle[2];
            CellReadResult c2Read = fixture.Index.ReadCell(c2, secondBuffer);
            bool readExact = firstRemovedC1
                ? c1Read.Status == CellReadStatus.Complete && c1Read.Required == 1 && c1Read.Written == 1
                    && firstBuffer[0] == e2 && c2Read.Status == CellReadStatus.Complete
                    && c2Read.Required == 1 && c2Read.Written == 1 && secondBuffer[0] == e1
                : c1Read.Status == CellReadStatus.Complete && c1Read.Required == 2 && c1Read.Written == 2
                    && new HashSet<EntityHandle> { firstBuffer[0], firstBuffer[1] }.SetEquals(new[] { e1, e2 })
                    && c2Read.Status == CellReadStatus.Complete && c2Read.Required == 0
                    && c2Read.Written == 0;
            Check(P + ".MID_STATE_REAL_READABLE", readExact && fixture.Index.BucketVisits == 2);
            Check(P + ".FORWARD_WATERMARK_UNTOUCHED", fixture.MembershipIs(e1, c1, c2)
                && ReferenceEquals(setE1, fixture.MembershipSet(e1))
                && fixture.MembershipIs(e2, c1) && ReferenceEquals(setE2, fixture.MembershipSet(e2))
                && fixture.WatermarkIs(0, 1) && fixture.WatermarkIs(1, 1)
                && fixture.Index.Version == 2 && fixture.Index.BucketAdds == 3
                && fixture.Index.BucketRemoves == 0
                && fixture.UndoCount == (firstRemovedC1 ? 1 : 2) && fixture.WatermarkBackupCount == 0);
            fixture.Rollback();
            Check(P + ".ROLLBACK_RESTORES_ALL", Matches(fixture, baseline)
                && fixture.BucketIs(c1, e1, e2) && ReferenceEquals(bucketC1, fixture.Bucket(c1))
                && fixture.BucketIs(c2, e1) && ReferenceEquals(bucketC2, fixture.Bucket(c2))
                && fixture.MembershipIs(e1, c1, c2) && ReferenceEquals(setE1, fixture.MembershipSet(e1))
                && fixture.MembershipIs(e2, c1) && ReferenceEquals(setE2, fixture.MembershipSet(e2))
                && fixture.WatermarkIs(0, 1) && fixture.WatermarkIs(1, 1)
                && CountersOf(fixture) == (2, 3, 0, 0) && fixture.UndoCount == 0
                && fixture.WatermarkBackupCount == 0 && !fixture.TransactionActive);
        }

        private static void NegativeMultiSameHandle()
        {
            const string P = "G02.N_MULTI_SAME_HANDLE";
            var fixture = new Fixture();
            EntityHandle e1 = fixture.Handle(0);
            CellKey c1 = Cell(1, 0);
            CellKey c2 = Cell(2, 0);
            CellKey c3 = Cell(3, 0);
            CellKey[] cells = { c1, c2, c3 };
            EntityHandle[] handles = { e1 };
            int[] slots = { 0 };
            MembershipUpdate setup = fixture.Index.SetMembership(e1, new[] { c1 });
            Check(P + ".SETUP", setup.Status == MembershipChangeStatus.Applied
                && setup.Version == 1 && setup.AddedCount == 1 && CountersOf(fixture) == (1, 1, 0, 0));
            HashSet<EntityHandle> bucketC1 = fixture.Bucket(c1);
            HashSet<CellKey> setE1 = fixture.MembershipSet(e1);
            StateSnapshot baseline = Capture(fixture, cells, handles, slots);
            fixture.Begin();
            MembershipUpdate u1 = fixture.Index.SetMembership(e1, new[] { c1, c2 });
            MembershipUpdate u2 = fixture.Index.SetMembership(e1, new[] { c1 });
            MembershipUpdate u3 = fixture.Index.SetMembership(e1, new[] { c2 });
            MembershipUpdate u4 = fixture.Index.SetMembership(e1, new[] { c2 });
            Check(P + ".MULTI_UPDATES_AND_NET_CANCEL", u1.Status == MembershipChangeStatus.Applied
                && u1.Version == 2 && u1.AddedCount == 1 && u1.RemovedCount == 0
                && u2.Status == MembershipChangeStatus.Applied && u2.Version == 3
                && u2.AddedCount == 0 && u2.RemovedCount == 1
                && u3.Status == MembershipChangeStatus.Applied && u3.Version == 4
                && u3.AddedCount == 1 && u3.RemovedCount == 1
                && u4.Status == MembershipChangeStatus.Unchanged && u4.Version == 4
                && u4.AddedCount == 0 && u4.RemovedCount == 0
                && CountersOf(fixture) == (4, 3, 2, 0)
                && !fixture.HasBucket(c1) && fixture.BucketIs(c2, e1) && !fixture.HasBucket(c3)
                && fixture.MembershipIs(e1, c2) && ReferenceEquals(setE1, fixture.MembershipSet(e1))
                && fixture.WatermarkIs(0, 1) && fixture.WatermarkBackupCount == 1
                && fixture.UndoCount > 0 && fixture.TransactionActive);
            fixture.Rollback();
            Check(P + ".ROLLBACK_NET_CANCEL", Matches(fixture, baseline)
                && fixture.BucketIs(c1, e1) && ReferenceEquals(bucketC1, fixture.Bucket(c1))
                && !fixture.HasBucket(c2) && !fixture.HasBucket(c3)
                && fixture.MembershipIs(e1, c1) && ReferenceEquals(setE1, fixture.MembershipSet(e1))
                && fixture.WatermarkIs(0, 1) && CountersOf(fixture) == (1, 1, 0, 0)
                && fixture.UndoCount == 0 && fixture.WatermarkBackupCount == 0 && !fixture.TransactionActive);
        }

        private static void NegativeSameSlotNewGeneration()
        {
            const string P = "G02.N_SAME_SLOT_NEW_GENERATION";
            var fixture = new Fixture();
            EntityHandle e1 = fixture.Handle(0, 1);
            EntityHandle h2 = fixture.Handle(0, 2);
            CellKey c1 = Cell(1, 0);
            CellKey c2 = Cell(2, 0);
            CellKey[] cells = { c1, c2 };
            EntityHandle[] handles = { e1, h2 };
            int[] slots = { 0 };
            fixture.Index.SetMembership(e1, new[] { c1 });
            HashSet<EntityHandle> bucketC1 = fixture.Bucket(c1);
            HashSet<CellKey> setE1 = fixture.MembershipSet(e1);
            StateSnapshot baseline = Capture(fixture, cells, handles, slots);
            fixture.Begin();
            MembershipUpdate cleared = fixture.Index.ClearMembership(e1);
            MembershipUpdate unchanged = fixture.Index.SetMembership(h2, Array.Empty<CellKey>());
            MembershipUpdate applied = fixture.Index.SetMembership(h2, new[] { c2 });
            Check(P + ".CLEAR_UNCHANGED_APPLIED", cleared.Status == MembershipChangeStatus.Applied
                && cleared.Version == 2 && cleared.RemovedCount == 1
                && unchanged.Status == MembershipChangeStatus.Unchanged && unchanged.Version == 2
                && fixture.WatermarkIs(0, 2)
                && applied.Status == MembershipChangeStatus.Applied && applied.Version == 3
                && applied.AddedCount == 1 && applied.RemovedCount == 0
                && CountersOf(fixture) == (3, 2, 1, 0)
                && !fixture.HasMembership(e1) && !fixture.HasBucket(c1)
                && fixture.BucketIs(c2, h2) && fixture.MembershipIs(h2, c2)
                && fixture.WatermarkIs(0, 2) && fixture.WatermarkBackupCount == 1
                && fixture.TransactionActive);
            int undoBefore = fixture.UndoCount;
            MembershipUpdate stale = fixture.Index.SetMembership(e1, new[] { c1 });
            Check(P + ".STALE_REJECT_NO_LEDGER", stale.Status == MembershipChangeStatus.StaleGeneration
                && stale.Version == 3 && CountersOf(fixture) == (3, 2, 1, 0)
                && fixture.UndoCount == undoBefore && fixture.WatermarkBackupCount == 1
                && fixture.WatermarkIs(0, 2) && fixture.MembershipIs(h2, c2)
                && !fixture.HasMembership(e1) && !fixture.HasBucket(c1));
            fixture.Rollback();
            Check(P + ".ROLLBACK_RESTORES_OLD_GENERATION", Matches(fixture, baseline)
                && fixture.BucketIs(c1, e1) && ReferenceEquals(bucketC1, fixture.Bucket(c1))
                && !fixture.HasBucket(c2) && fixture.MembershipIs(e1, c1)
                && ReferenceEquals(setE1, fixture.MembershipSet(e1))
                && !fixture.HasMembership(h2) && fixture.WatermarkIs(0, 1)
                && CountersOf(fixture) == (1, 1, 0, 0) && fixture.UndoCount == 0
                && fixture.WatermarkBackupCount == 0 && !fixture.TransactionActive);
            MembershipUpdate afterRollback = fixture.Index.SetMembership(h2, new[] { c2 });
            Check(P + ".OLD_GENERATION_STILL_OCCUPIES_SLOT", afterRollback.Status == MembershipChangeStatus.Conflict
                && afterRollback.Version == 1 && CountersOf(fixture) == (1, 1, 0, 0)
                && fixture.MembershipIs(e1, c1) && !fixture.HasMembership(h2)
                && !fixture.HasBucket(c2) && fixture.UndoCount == 0 && fixture.WatermarkBackupCount == 0);
        }

        private static void NegativeUnchangedFirstWatermark()
        {
            const string P = "G02.N_UNCHANGED_FIRST_WATERMARK";
            var fixture = new Fixture();
            EntityHandle e3 = fixture.Handle(5, 7);
            CellKey c1 = Cell(1, 1);
            CellKey[] cells = { c1 };
            EntityHandle[] handles = { e3 };
            int[] slots = { 5 };
            Check(P + ".INITIAL_ABSENT", !fixture.HasWatermark(5) && !fixture.HasMembership(e3)
                && !fixture.HasBucket(c1) && CountersOf(fixture) == (0, 0, 0, 0)
                && fixture.UndoCount == 0 && fixture.WatermarkBackupCount == 0);
            StateSnapshot baseline = Capture(fixture, cells, handles, slots);
            fixture.Begin();
            MembershipUpdate clearUnchanged = fixture.Index.ClearMembership(e3);
            Check(P + ".CLEAR_UNCHANGED_WRITES_FIRST_WATERMARK",
                clearUnchanged.Status == MembershipChangeStatus.Unchanged
                && clearUnchanged.Version == 0 && clearUnchanged.AddedCount == 0
                && clearUnchanged.RemovedCount == 0
                && fixture.HasWatermark(5) && fixture.WatermarkIs(5, 7)
                && CountersOf(fixture) == (0, 0, 0, 0) && fixture.UndoCount == 0
                && fixture.WatermarkBackupCount == 1 && fixture.TransactionActive);
            fixture.Rollback();
            Check(P + ".ROLLBACK_REMOVES_FIRST_WATERMARK", Matches(fixture, baseline)
                && !fixture.HasWatermark(5) && fixture.UndoCount == 0
                && fixture.WatermarkBackupCount == 0 && !fixture.TransactionActive);
            fixture.Begin();
            MembershipUpdate setUnchanged = fixture.Index.SetMembership(e3, Array.Empty<CellKey>());
            Check(P + ".SET_UNCHANGED_WRITES_FIRST_WATERMARK",
                setUnchanged.Status == MembershipChangeStatus.Unchanged
                && setUnchanged.Version == 0 && fixture.HasWatermark(5) && fixture.WatermarkIs(5, 7)
                && CountersOf(fixture) == (0, 0, 0, 0) && fixture.UndoCount == 0
                && fixture.WatermarkBackupCount == 1);
            fixture.Rollback();
            Check(P + ".SECOND_ROLLBACK_REMOVES_FIRST_WATERMARK", Matches(fixture, baseline)
                && !fixture.HasWatermark(5));
        }

        private static void LegacyNoTransaction()
        {
            const string P = "G02.LEGACY_NO_TRANSACTION";
            var fixture = new Fixture();
            EntityHandle e1 = fixture.Handle(0);
            EntityHandle e2 = fixture.Handle(1);
            CellKey c1 = Cell(1, 0);
            CellKey c2 = Cell(2, 0);
            CellKey c3 = Cell(3, 0);
            CellKey[] cells = { c1, c2, c3 };
            EntityHandle[] handles = { e1, e2 };
            int[] slots = { 0, 1 };
            MembershipUpdate u1 = fixture.Index.SetMembership(e1, new[] { c1, c2 });
            Check(P + ".FIRST_APPLY", u1.Status == MembershipChangeStatus.Applied
                && u1.Version == 1 && u1.AddedCount == 2 && u1.RemovedCount == 0
                && !fixture.TransactionActive && fixture.UndoCount == 0 && fixture.WatermarkBackupCount == 0
                && fixture.BucketIs(c1, e1) && fixture.BucketIs(c2, e1)
                && fixture.MembershipIs(e1, c1, c2) && fixture.WatermarkIs(0, 1));
            HashSet<CellKey> setE1 = fixture.MembershipSet(e1);
            var readBuffer = new EntityHandle[2];
            CellReadResult read = fixture.Index.ReadCell(c1, readBuffer);
            Check(P + ".REAL_READ", read.Status == CellReadStatus.Complete && read.Required == 1
                && read.Written == 1 && readBuffer[0] == e1 && fixture.Index.BucketVisits == 1);
            MembershipUpdate u2 = fixture.Index.SetMembership(e1, new[] { c2, c3 });
            Check(P + ".MOVE_AND_EMPTY_REMOVE", u2.Status == MembershipChangeStatus.Applied
                && u2.Version == 2 && u2.AddedCount == 1 && u2.RemovedCount == 1
                && !fixture.HasBucket(c1) && fixture.BucketIs(c2, e1) && fixture.BucketIs(c3, e1)
                && fixture.MembershipIs(e1, c2, c3) && ReferenceEquals(setE1, fixture.MembershipSet(e1))
                && CountersOf(fixture) == (2, 3, 1, 1) && fixture.UndoCount == 0
                && fixture.WatermarkBackupCount == 0);
            MembershipUpdate u3 = fixture.Index.SetMembership(e1, new[] { c2, c3 });
            Check(P + ".UNCHANGED", u3.Status == MembershipChangeStatus.Unchanged
                && u3.Version == 2 && CountersOf(fixture) == (2, 3, 1, 1)
                && fixture.WatermarkIs(0, 1) && fixture.UndoCount == 0);
            MembershipUpdate u4 = fixture.Index.SetMembership(e2, new[] { c2 });
            Check(P + ".SHARED_BUCKET_ADD", u4.Status == MembershipChangeStatus.Applied
                && u4.Version == 3 && u4.AddedCount == 1 && u4.RemovedCount == 0
                && fixture.BucketIs(c2, e1, e2) && fixture.BucketIs(c3, e1)
                && fixture.MembershipIs(e2, c2) && fixture.WatermarkIs(1, 1)
                && CountersOf(fixture) == (3, 4, 1, 1));
            MembershipUpdate u5 = fixture.Index.ClearMembership(e2);
            Check(P + ".CLEAR_NEIGHBOR", u5.Status == MembershipChangeStatus.Applied
                && u5.Version == 4 && u5.AddedCount == 0 && u5.RemovedCount == 1
                && fixture.BucketIs(c2, e1) && fixture.BucketIs(c3, e1)
                && !fixture.HasMembership(e2) && CountersOf(fixture) == (4, 4, 2, 1));
            MembershipUpdate u6 = fixture.Index.ClearMembership(e1);
            Check(P + ".CLEAR_LAST_EMPTIES_ALL", u6.Status == MembershipChangeStatus.Applied
                && u6.Version == 5 && u6.RemovedCount == 2
                && fixture.Index.BucketCount == 0 && fixture.Index.EntityCount == 0
                && !fixture.HasBucket(c2) && !fixture.HasBucket(c3)
                && !fixture.HasMembership(e1) && fixture.WatermarkIs(0, 1)
                && CountersOf(fixture) == (5, 4, 4, 1) && fixture.UndoCount == 0
                && fixture.WatermarkBackupCount == 0 && !fixture.TransactionActive);
            Check(P + ".NO_TX_GUARDS", Reject(() => fixture.Complete()) && Reject(() => fixture.Rollback()));
            StateSnapshot finalState = Capture(fixture, cells, handles, slots);
            fixture.Begin();
            fixture.Rollback();
            Check(P + ".EMPTY_TX_KEEPS_LEGACY", Matches(fixture, finalState)
                && CountersOf(fixture) == (5, 4, 4, 1));
        }

        private static void GuardsAndRejected()
        {
            const string P = "G02.GUARDS_AND_REJECTED";
            var fixture = new Fixture();
            EntityHandle e1 = fixture.Handle(0, 1);
            EntityHandle h2 = fixture.Handle(0, 2);
            EntityHandle h3 = fixture.Handle(0, 3);
            EntityHandle e2 = fixture.Handle(1, 1);
            EntityHandle wrong = new EntityHandle(new WorldSession(fixture.Owner.WorldId + 1, fixture.Owner.SessionId), 0, 1);
            CellKey c1 = Cell(1, 0);
            CellKey c2 = Cell(2, 0);
            CellKey c3 = Cell(3, 0);
            CellKey c4 = Cell(4, 0);
            CellKey[] cells = { c1, c2, c3, c4 };
            EntityHandle[] handles = { e1, h2, e2, wrong };
            int[] slots = { 0, 1 };
            Check(P + ".NO_TX_COMPLETE_ROLLBACK_REJECT", Reject(() => fixture.Complete())
                && Reject(() => fixture.Rollback()));
            fixture.Index.SetMembership(e1, new[] { c1 });
            fixture.Index.ClearMembership(e1);
            fixture.Index.SetMembership(h2, new[] { c2 });
            fixture.Index.SetMembership(e2, new[] { c1 });
            Check(P + ".SETUP_ORACLE", CountersOf(fixture) == (4, 3, 1, 0)
                && fixture.WatermarkIs(0, 2) && fixture.WatermarkIs(1, 1)
                && fixture.BucketIs(c1, e2) && fixture.BucketIs(c2, h2)
                && fixture.MembershipIs(h2, c2) && fixture.MembershipIs(e2, c1)
                && fixture.UndoCount == 0 && fixture.WatermarkBackupCount == 0);
            StateSnapshot baseline = Capture(fixture, cells, handles, slots);
            fixture.Begin();
            Check(P + ".BEGIN_ACTIVE", fixture.TransactionActive);
            Check(P + ".NESTED_BEGIN_REJECT", Reject(() => fixture.Begin())
                && fixture.TransactionActive && Matches(fixture, baseline));
            MembershipUpdate invalidHandle = fixture.Index.SetMembership(wrong, new[] { c3 });
            Check(P + ".INVALID_HANDLE_NO_LEDGER", invalidHandle.Status == MembershipChangeStatus.InvalidHandle
                && invalidHandle.Version == 4 && Matches(fixture, baseline));
            MembershipUpdate stale = fixture.Index.SetMembership(e1, new[] { c3 });
            Check(P + ".STALE_NO_LEDGER", stale.Status == MembershipChangeStatus.StaleGeneration
                && stale.Version == 4 && Matches(fixture, baseline));
            MembershipUpdate duplicate = fixture.Index.SetMembership(h2, new[] { c3, c3 });
            Check(P + ".DUPLICATE_INPUT_NO_LEDGER", duplicate.Status == MembershipChangeStatus.InvalidInput
                && duplicate.Version == 4 && Matches(fixture, baseline));
            MembershipUpdate invalidCell = fixture.Index.SetMembership(h2, new[] { new CellKey((IndexLayer)4, 0, 0) });
            Check(P + ".INVALID_LAYER_NO_LEDGER", invalidCell.Status == MembershipChangeStatus.InvalidInput
                && invalidCell.Version == 4 && Matches(fixture, baseline));
            MembershipUpdate conflict = fixture.Index.SetMembership(h3, new[] { c3 });
            Check(P + ".CONFLICT_NO_LEDGER", conflict.Status == MembershipChangeStatus.Conflict
                && conflict.Version == 4 && Matches(fixture, baseline));
            MembershipUpdate clearStale = fixture.Index.ClearMembership(e1);
            Check(P + ".CLEAR_STALE_NO_LEDGER", clearStale.Status == MembershipChangeStatus.StaleGeneration
                && clearStale.Version == 4 && Matches(fixture, baseline));
            MembershipUpdate clearWrong = fixture.Index.ClearMembership(wrong);
            Check(P + ".CLEAR_WRONG_OWNER_NO_LEDGER", clearWrong.Status == MembershipChangeStatus.InvalidHandle
                && clearWrong.Version == 4 && Matches(fixture, baseline));
            Check(P + ".STILL_ACTIVE_EMPTY_LEDGER", fixture.TransactionActive
                && fixture.UndoCount == 0 && fixture.WatermarkBackupCount == 0);
            fixture.Rollback();
            Check(P + ".EMPTY_ROLLBACK_NO_EFFECT", Matches(fixture, baseline) && !fixture.TransactionActive);
            Check(P + ".AFTER_ROLLBACK_GUARDS", Reject(() => fixture.Complete())
                && Reject(() => fixture.Rollback()));
            fixture.Begin();
            fixture.Complete();
            Check(P + ".EMPTY_COMPLETE_NO_EFFECT", Matches(fixture, baseline)
                && !fixture.TransactionActive && CountersOf(fixture) == (4, 3, 1, 0));
            Check(P + ".AFTER_COMPLETE_GUARDS", Reject(() => fixture.Complete())
                && Reject(() => fixture.Rollback()));
        }

        private static StateSnapshot Capture(Fixture fixture, CellKey[] cells, EntityHandle[] handles, int[] slots)
        {
            var snapshot = new StateSnapshot { Counters = CountersOf(fixture) };
            foreach (CellKey cell in cells)
            {
                bool exists = fixture.Buckets.TryGetValue(cell, out HashSet<EntityHandle>? bucket);
                snapshot.Cells.Add(new CellSnapshot
                {
                    Cell = cell,
                    Existed = exists,
                    Reference = bucket,
                    Members = exists && bucket is not null
                        ? new List<EntityHandle>(bucket).ToArray() : Array.Empty<EntityHandle>()
                });
            }
            foreach (EntityHandle handle in handles)
            {
                bool exists = fixture.Memberships.TryGetValue(handle, out HashSet<CellKey>? set);
                snapshot.Handles.Add(new HandleSnapshot
                {
                    Handle = handle,
                    Existed = exists,
                    Reference = set,
                    Cells = exists && set is not null
                        ? new List<CellKey>(set).ToArray() : Array.Empty<CellKey>()
                });
            }
            foreach (int slot in slots)
            {
                bool exists = fixture.Watermarks.TryGetValue(slot, out long generation);
                snapshot.Watermarks.Add(new WatermarkSnapshot
                {
                    Slot = slot,
                    Existed = exists,
                    Generation = generation
                });
            }
            return snapshot;
        }

        private static bool Matches(Fixture fixture, StateSnapshot snapshot)
        {
            if (CountersOf(fixture) != snapshot.Counters || fixture.UndoCount != 0
                || fixture.WatermarkBackupCount != 0)
            {
                return false;
            }
            foreach (CellSnapshot cell in snapshot.Cells)
            {
                bool exists = fixture.Buckets.TryGetValue(cell.Cell, out HashSet<EntityHandle>? bucket);
                if (cell.Existed)
                {
                    if (!exists || !ReferenceEquals(bucket, cell.Reference) || bucket is null
                        || !bucket.SetEquals(cell.Members))
                    {
                        return false;
                    }
                }
                else if (exists)
                {
                    return false;
                }
            }
            foreach (HandleSnapshot handle in snapshot.Handles)
            {
                bool exists = fixture.Memberships.TryGetValue(handle.Handle, out HashSet<CellKey>? set);
                if (handle.Existed)
                {
                    if (!exists || !ReferenceEquals(set, handle.Reference) || set is null
                        || !set.SetEquals(handle.Cells))
                    {
                        return false;
                    }
                }
                else if (exists)
                {
                    return false;
                }
            }
            foreach (WatermarkSnapshot marker in snapshot.Watermarks)
            {
                bool exists = fixture.Watermarks.TryGetValue(marker.Slot, out long generation);
                if (marker.Existed)
                {
                    if (!exists || generation != marker.Generation)
                    {
                        return false;
                    }
                }
                else if (exists)
                {
                    return false;
                }
            }
            return true;
        }

        /// <summary>本世界断言失败后停止，其他独立小世界仍实际执行。</summary>
        private sealed class AssertionFailure : Exception
        {
        }

        /// <summary>一次回滚核对使用的原四计数、原集合引用与字典存在性快照。</summary>
        private sealed class StateSnapshot
        {
            internal (long Version, long Adds, long Removes, long Visits) Counters { get; set; }
            internal List<CellSnapshot> Cells { get; } = new();
            internal List<HandleSnapshot> Handles { get; } = new();
            internal List<WatermarkSnapshot> Watermarks { get; } = new();
        }

        /// <summary>单格反向桶的原存在性、真实引用与成员集合。</summary>
        private sealed class CellSnapshot
        {
            internal CellKey Cell { get; set; }
            internal bool Existed { get; set; }
            internal HashSet<EntityHandle>? Reference { get; set; }
            internal EntityHandle[] Members { get; set; } = Array.Empty<EntityHandle>();
        }

        /// <summary>单实体正向成员的原存在性、真实引用与格集合。</summary>
        private sealed class HandleSnapshot
        {
            internal EntityHandle Handle { get; set; }
            internal bool Existed { get; set; }
            internal HashSet<CellKey>? Reference { get; set; }
            internal CellKey[] Cells { get; set; } = Array.Empty<CellKey>();
        }

        /// <summary>单槽世代水位的原存在性与原世代。</summary>
        private sealed class WatermarkSnapshot
        {
            internal int Slot { get; set; }
            internal bool Existed { get; set; }
            internal long Generation { get; set; }
        }

        /// <summary>真实A06索引的反射入口；仅访问internal事务、测试钩子与只读底层集合，不写私有字段。</summary>
        private sealed class Fixture
        {
            private readonly MethodInfo beginMethod;
            private readonly MethodInfo completeMethod;
            private readonly MethodInfo rollbackMethod;
            private readonly PropertyInfo hookProperty;
            private readonly FieldInfo bucketsField;
            private readonly FieldInfo membershipsField;
            private readonly FieldInfo watermarksField;
            private readonly FieldInfo undoField;
            private readonly FieldInfo backupField;
            private readonly FieldInfo activeField;

            internal Fixture()
            {
                Owner = new WorldSession(++worldId, 9);
                Index = new CellMembershipIndex(Owner);
                Type type = typeof(CellMembershipIndex);
                beginMethod = RequireMethod(type, "BeginMembershipTransaction");
                completeMethod = RequireMethod(type, "CompleteMembershipTransaction");
                rollbackMethod = RequireMethod(type, "RollbackMembershipTransaction");
                hookProperty = type.GetProperty("BeforeBucketWrite", BindingFlags.Instance | BindingFlags.NonPublic)
                    ?? throw new MissingMemberException(type.Name, "BeforeBucketWrite");
                bucketsField = RequireField(type, "buckets");
                membershipsField = RequireField(type, "memberships");
                watermarksField = RequireField(type, "generationWatermarks");
                undoField = RequireField(type, "transactionUndo");
                backupField = RequireField(type, "watermarkBackups");
                activeField = RequireField(type, "membershipTransactionActive");
            }

            internal WorldSession Owner { get; }
            internal CellMembershipIndex Index { get; }
            internal bool TransactionActive => (bool)(activeField.GetValue(Index)
                ?? throw new InvalidOperationException("Missing active flag value"));
            internal int UndoCount => ((ICollection)(undoField.GetValue(Index)
                ?? throw new InvalidOperationException("Missing undo log"))).Count;
            internal int WatermarkBackupCount => ((ICollection)(backupField.GetValue(Index)
                ?? throw new InvalidOperationException("Missing watermark backups"))).Count;

            internal Dictionary<CellKey, HashSet<EntityHandle>> Buckets =>
                (Dictionary<CellKey, HashSet<EntityHandle>>)(bucketsField.GetValue(Index)
                    ?? throw new InvalidOperationException("Missing buckets"));

            internal Dictionary<EntityHandle, HashSet<CellKey>> Memberships =>
                (Dictionary<EntityHandle, HashSet<CellKey>>)(membershipsField.GetValue(Index)
                    ?? throw new InvalidOperationException("Missing memberships"));

            internal Dictionary<int, long> Watermarks =>
                (Dictionary<int, long>)(watermarksField.GetValue(Index)
                    ?? throw new InvalidOperationException("Missing watermarks"));

            internal EntityHandle Handle(int slot, long generation = 1)
            {
                return new EntityHandle(Owner, slot, generation);
            }

            internal void Begin()
            {
                beginMethod.Invoke(Index, null);
            }

            internal void Complete()
            {
                completeMethod.Invoke(Index, null);
            }

            internal void Rollback()
            {
                rollbackMethod.Invoke(Index, null);
            }

            internal void SetHook(Func<CellKey, EntityHandle, bool>? hook)
            {
                hookProperty.SetValue(Index, hook);
            }

            internal bool HasBucket(CellKey cell)
            {
                return Buckets.ContainsKey(cell);
            }

            internal HashSet<EntityHandle> Bucket(CellKey cell)
            {
                return Buckets[cell];
            }

            internal bool BucketIs(CellKey cell, params EntityHandle[] expected)
            {
                return Buckets.TryGetValue(cell, out HashSet<EntityHandle>? bucket) && bucket.SetEquals(expected);
            }

            internal bool HasMembership(EntityHandle handle)
            {
                return Memberships.ContainsKey(handle);
            }

            internal HashSet<CellKey> MembershipSet(EntityHandle handle)
            {
                return Memberships[handle];
            }

            internal bool MembershipIs(EntityHandle handle, params CellKey[] expected)
            {
                return Memberships.TryGetValue(handle, out HashSet<CellKey>? set) && set.SetEquals(expected);
            }

            internal bool HasWatermark(int slot)
            {
                return Watermarks.ContainsKey(slot);
            }

            internal bool WatermarkIs(int slot, long expected)
            {
                return Watermarks.TryGetValue(slot, out long actual) && actual == expected;
            }

            private static MethodInfo RequireMethod(Type type, string name)
            {
                return type.GetMethod(name, BindingFlags.Instance | BindingFlags.NonPublic)
                    ?? throw new MissingMethodException(type.Name, name);
            }

            private static FieldInfo RequireField(Type type, string name)
            {
                return type.GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)
                    ?? throw new MissingFieldException(type.Name, name);
            }
        }
    }
}

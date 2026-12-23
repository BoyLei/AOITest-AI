using System;
using System.Collections.Generic;
using WorldSpatial.V1.Contracts;
using WorldSpatial.V1.Membership.Delta;
using WorldSpatial.V1.Ports;

namespace WorldSpatial.V1.Independent.A06;

/// <summary>
/// A06 独立验收执行器：以不依赖产品的数学集合 oracle 驱动纯差量与真实反向桶，
/// 覆盖负坐标、同数量异键、交叠、往返、单格反查、容量原子拒绝、错代与多层。
/// </summary>
internal static class Program
{
    /// <summary>调用方缓冲哨兵槽位。</summary>
    private const int SentinelSlot = -777;

    /// <summary>调用方缓冲哨兵世代。</summary>
    private const int SentinelGeneration = -777;

    /// <summary>单格读取的调用方缓冲容量。</summary>
    private const int ReadBufferCapacity = 32;

    /// <summary>本独测使用的固定世界会话。</summary>
    private static readonly WorldSession session = new WorldSession(101, 7);

    /// <summary>单格读取缓冲区哨兵句柄。</summary>
    private static readonly EntityHandle sentinelHandle = new EntityHandle(session, SentinelSlot, SentinelGeneration);

    /// <summary>纯差量缓冲区哨兵格键。</summary>
    private static readonly CellKey sentinelKey = new CellKey(IndexLayer.Large, -777777, 888888);

    /// <summary>全部索引用例涉及格键的闭集，供完整反向桶核对。</summary>
    private static readonly CellSpec[] universe =
    {
        new CellSpec(0, -9, -9), new CellSpec(0, -1, -1), new CellSpec(0, 0, 0), new CellSpec(0, 2, 2),
        new CellSpec(1, -100, 100), new CellSpec(1, -4, -3), new CellSpec(1, -3, -2), new CellSpec(1, -3, -1),
        new CellSpec(1, -2, -1), new CellSpec(1, -2, 0), new CellSpec(1, -1, -1), new CellSpec(1, -1, 0),
        new CellSpec(1, 0, 0), new CellSpec(1, 0, 1), new CellSpec(1, 0, 2),
        new CellSpec(1, 1, 0), new CellSpec(1, 1, 1),
        new CellSpec(1, 1, 3), new CellSpec(1, 2, 0), new CellSpec(1, 2, 2), new CellSpec(1, 2, 4),
        new CellSpec(1, 3, 0), new CellSpec(1, 3, 4), new CellSpec(1, 4, 0), new CellSpec(1, 4, 4),
        new CellSpec(2, -8, 8), new CellSpec(2, 0, 0), new CellSpec(2, 5, -5), new CellSpec(2, 7, 7),
        new CellSpec(3, -1, 2), new CellSpec(3, 3, 3), new CellSpec(3, 100, -100)
    };

    /// <summary>已执行用例数。</summary>
    private static int caseCount;

    /// <summary>失败断言数。</summary>
    private static int failureCount;

    /// <summary>首个关键错误描述。</summary>
    private static string firstError = string.Empty;

    /// <summary>执行全部独立用例与负控，并以非零退出码报告任何失败。</summary>
    private static int Main()
    {
        RunPureDiffCases();
        RunIndexCases();
        RunNegativeControls();
        Console.WriteLine($"CASES={caseCount} FAILURES={failureCount}");
        if (firstError.Length > 0)
        {
            Console.WriteLine($"FIRST_ERROR={firstError}");
        }
        return failureCount == 0 ? 0 : 1;
    }

    /// <summary>执行纯格集合差量用例，逐项与数学 oracle 对照。</summary>
    private static void RunPureDiffCases()
    {
        RunCase("D01_012_To_234", () => VerifyDiff(
            Cells(1, 0, 0, 1, 0, 2, 0),
            Cells(1, 2, 0, 3, 0, 4, 0), 4, 4));

        RunCase("D02_Design07123_To_234", () => VerifyDiff(
            Cells(1, 1, 0, 2, 0, 3, 0),
            Cells(1, 2, 0, 3, 0, 4, 0), 4, 4));

        RunCase("D03_NegativeSameCountDisjoint", () => VerifyDiff(
            Cells(1, -3, -2, -2, -1, -1, 0),
            Cells(1, 1, 2, 2, 3, 3, 4), 4, 4));

        RunCase("D04_PartialOverlapAcrossZero", () => VerifyDiff(
            Cells(1, -2, 0, -1, 0, 0, 0, 1, 0),
            Cells(1, -1, 0, 0, 0, 2, 0, 3, 0), 4, 4));

        RunCase("D05_MultiLayerFullDisjoint", () => VerifyDiff(
            new[] { new CellSpec(0, -5, -5), new CellSpec(1, 0, 0), new CellSpec(2, 7, 7), new CellSpec(3, -1, 2) },
            new[] { new CellSpec(0, 4, 4), new CellSpec(1, -4, 4), new CellSpec(2, 1, -1), new CellSpec(3, 3, 3) },
            4, 4));

        RunCase("D06_ExactEquality", () => VerifyDiff(
            Cells(1, -1, -1, 0, 0, 2, 3),
            Cells(1, 2, 3, -1, -1, 0, 0), 4, 4));

        RunCase("D07_RoundTripChained", () =>
        {
            CellSpec[] first = Cells(1, -4, 0, -3, 0, -2, 0, -1, 0, 0, 0);
            CellSpec[] second = Cells(1, 0, 0, 1, 0, 2, 0, 3, 0);
            OracleDiff forward = SetOracle.Diff(first, second);
            OracleDiff backward = SetOracle.Diff(second, first);
            Require(forward.Added.Count == 3 && forward.Removed.Count == 4 && forward.Shared.Count == 1,
                "D07_RoundTripChained", "正向真值应为增3删4交1");
            Require(backward.Added.Count == 4 && backward.Removed.Count == 3 && backward.Shared.Count == 1,
                "D07_RoundTripChained", "往返真值应为增4删3交1");
            VerifyDiff("D07_Forward", first, second, 4, 4);
            VerifyDiff("D07_Backward", second, first, 4, 4);
        });

        RunCase("D08_EmptyToMulti", () => VerifyDiff(Array.Empty<CellSpec>(), Cells(1, -1, -1, 0, 0, 2, 2), 3, 3));
        RunCase("D09_MultiToEmpty", () => VerifyDiff(Cells(1, -1, -1, 0, 0, 2, 2), Array.Empty<CellSpec>(), 3, 3));

        RunCase("D10_MultiLayerSameXZDistinct", () => VerifyDiff(
            new[] { new CellSpec(0, 0, 0), new CellSpec(1, 0, 0), new CellSpec(2, 0, 0) },
            new[] { new CellSpec(1, 0, 0), new CellSpec(3, 0, 0), new CellSpec(2, -1, 0) },
            3, 3));

        RunCase("D11_InvalidDuplicateRegistered", () => VerifyDiff(
            Cells(1, 0, 0, 1, 0, 1, 0), Cells(1, 2, 0, 3, 0), 4, 4));
        RunCase("D12_InvalidDuplicateTarget", () => VerifyDiff(
            Cells(1, 0, 0, 1, 0), Cells(1, 2, 0, 2, 0, 3, 0), 4, 4));
        RunCase("D13_InvalidLayerRegistered", () => VerifyDiff(
            new[] { new CellSpec(-1, 0, 0), new CellSpec(1, 0, 0) }, Cells(1, 2, 0), 4, 4));
        RunCase("D14_InvalidLayerTarget", () => VerifyDiff(
            Cells(1, 0, 0), new[] { new CellSpec(4, 2, 0), new CellSpec(1, 3, 0) }, 4, 4));

        RunCase("D15_CapacityShortAdded", () => VerifyDiff(
            Cells(1, -3, 0, -2, 0, -1, 0), Cells(1, 1, 0, 2, 0, 3, 0), 2, 4));
        RunCase("D16_CapacityShortRemoved", () => VerifyDiff(
            Cells(1, -3, 0, -2, 0, -1, 0), Cells(1, 1, 0, 2, 0, 3, 0), 4, 2));
        RunCase("D17_CapacityShortBoth", () => VerifyDiff(
            Cells(1, -3, 0, -2, 0, -1, 0), Cells(1, 1, 0, 2, 0, 3, 0), 0, 1));
        RunCase("D18_CapacityExactFit", () => VerifyDiff(
            Cells(1, -3, 0, -2, 0, -1, 0), Cells(1, 1, 0, 2, 0, 3, 0), 3, 3));
    }

    /// <summary>执行真实格成员索引的单格反向桶、原子性与世代用例。</summary>
    private static void RunIndexCases()
    {
        RunCase("I01_012_To_234_RealBuckets", () =>
        {
            CellMembershipIndex index = new CellMembershipIndex(session);
            IndexOracle oracle = new IndexOracle();
            EntityHandle handle = new EntityHandle(session, 7, 1);
            ApplyAndCheck("I01_init", index, oracle, handle, Cells(1, 0, 0, 1, 0, 2, 0), universe, MembershipChangeStatus.Applied);
            Require(oracle.ExpectedAdds == 3 && oracle.ExpectedRemoves == 0, "I01", "初始化真值应为增3删0");
            ApplyAndCheck("I01_shift", index, oracle, handle, Cells(1, 2, 0, 3, 0, 4, 0), universe, MembershipChangeStatus.Applied);
            Require(oracle.ExpectedAdds == 5 && oracle.ExpectedRemoves == 2, "I01", "累计真值应为增5删2");
            Require(index.Version == 2, "I01", "旧格0,1,2到2,3,4应为增2删2且版本递增到2");
            ApplyAndCheck("I01_noop", index, oracle, handle, Cells(1, 4, 0, 3, 0, 2, 0), universe, MembershipChangeStatus.Unchanged);
        });

        RunCase("I02_NegativeMultiEntityMultiLayer", () =>
        {
            CellMembershipIndex index = new CellMembershipIndex(session);
            IndexOracle oracle = new IndexOracle();
            EntityHandle first = new EntityHandle(session, 1, 1);
            EntityHandle second = new EntityHandle(session, 2, 1);
            EntityHandle third = new EntityHandle(session, 3, 1);
            CellSpec[] firstCells = { new CellSpec(1, -3, -1), new CellSpec(1, -2, 0), new CellSpec(1, 0, 0) };
            CellSpec[] secondCells = { new CellSpec(2, 0, 0), new CellSpec(2, 5, -5) };
            CellSpec[] thirdCells = { new CellSpec(0, -1, -1), new CellSpec(3, 100, -100) };
            ApplyAndCheck("I02_first", index, oracle, first, firstCells, universe, MembershipChangeStatus.Applied);
            ApplyAndCheck("I02_second", index, oracle, second, secondCells, universe, MembershipChangeStatus.Applied);
            ApplyAndCheck("I02_third", index, oracle, third, thirdCells, universe, MembershipChangeStatus.Applied);
            CellSpec[] firstNext = { new CellSpec(1, -2, 0), new CellSpec(1, 1, 1), new CellSpec(1, 4, 4) };
            ApplyAndCheck("I02_firstNext", index, oracle, first, firstNext, universe, MembershipChangeStatus.Applied);
            Require(index.BucketAdds == 9 && index.BucketRemoves == 2, "I02", "累计真实桶增删应恰等于各次差集大小之和");
        });

        RunCase("I03_OracleRoundTripSequence", () => RunOracleSequence(80));

        RunCase("I04_ClearAndReclear", () =>
        {
            CellMembershipIndex index = new CellMembershipIndex(session);
            IndexOracle oracle = new IndexOracle();
            EntityHandle handle = new EntityHandle(session, 11, 1);
            ApplyAndCheck("I04_set", index, oracle, handle, Cells(1, -4, -3, -3, -2, -2, -1), universe, MembershipChangeStatus.Applied);
            OracleDiff cleared = oracle.Clear(HandleText.Of(handle));
            MembershipUpdate update = index.ClearMembership(handle);
            string? updateError = MembershipUpdateError(oracle, update, cleared, MembershipChangeStatus.Applied);
            Require(updateError is null, "I04_clear", updateError ?? string.Empty);
            string? stateError = CheckIndexState("I04", index, oracle, universe);
            Require(stateError is null, "I04_clearState", stateError ?? string.Empty);
            IndexSnapshot before = CaptureSnapshot(index, universe, "I04");
            MembershipUpdate again = index.ClearMembership(handle);
            Require(again.Status == MembershipChangeStatus.Unchanged && again.Version == before.Version &&
                again.AddedCount == 0 && again.RemovedCount == 0, "I04_reclear", "重复清空应无变化");
            string? stable = SnapshotDifference(before, CaptureSnapshot(index, universe, "I04"));
            Require(stable is null, "I04_reclearState", stable ?? string.Empty);
        });

        RunCase("I05_ReadCellSingleBucketCapacityAndSentinel", () =>
        {
            CellMembershipIndex index = new CellMembershipIndex(session);
            EntityHandle first = new EntityHandle(session, 21, 1);
            EntityHandle second = new EntityHandle(session, 22, 1);
            EntityHandle third = new EntityHandle(session, 23, 1);
            CellSpec target = new CellSpec(1, -2, 7);
            index.SetMembership(first, new[] { target.ToProductKey() });
            index.SetMembership(second, new[] { target.ToProductKey() });
            index.SetMembership(third, new[] { target.ToProductKey() });
            HashSet<string> expected = new HashSet<string> { HandleText.Of(first), HandleText.Of(second), HandleText.Of(third) };
            long version = index.Version;
            long visitsBefore = index.BucketVisits;

            for (int capacity = 0; capacity < 3; capacity++)
            {
                EntityHandle[] buffer = FillHandleBuffer(capacity);
                CellReadResult result = index.ReadCell(target.ToProductKey(), buffer);
                string error = CellReadError(result, CellReadStatus.InsufficientCapacity, 3, 0, version, buffer, 0);
                Require(error.Length == 0, "I05_short" + capacity, error);
            }

            Require(index.BucketVisits == visitsBefore + 3, "I05", "三次合法单格探测应恰增三次访问");
            EntityHandle[] exact = FillHandleBuffer(3);
            CellReadResult exactResult = index.ReadCell(target.ToProductKey(), exact);
            string exactError = CellReadError(exactResult, CellReadStatus.Complete, 3, 3, version, exact, 3);
            Require(exactError.Length == 0, "I05_exact", exactError);
            Require(ReadHandleSet(exact, 3).SetEquals(expected), "I05_exactSet", "恰好容量应读出真实三成员");

            EntityHandle[] wide = FillHandleBuffer(5);
            CellReadResult wideResult = index.ReadCell(target.ToProductKey(), wide);
            string wideError = CellReadError(wideResult, CellReadStatus.Complete, 3, 3, version, wide, 5);
            Require(wideError.Length == 0, "I05_wide", wideError);
            Require(ReadHandleSet(wide, 3).SetEquals(expected), "I05_wideSet", "超额容量应读出真实三成员");
            Require(index.Version == version && index.BucketAdds == 3 && index.BucketRemoves == 0,
                "I05", "只读不得改变版本或桶计数");
        });

        RunCase("I06_ReadCellInvalidAndEmpty", () =>
        {
            CellMembershipIndex index = new CellMembershipIndex(session);
            index.SetMembership(new EntityHandle(session, 31, 1), new[] { new CellSpec(1, 0, 0).ToProductKey() });
            long version = index.Version;
            long visitsBefore = index.BucketVisits;
            EntityHandle[] buffer = FillHandleBuffer(4);

            CellReadResult negativeLayer = index.ReadCell(new CellKey((IndexLayer)(-1), 0, 0), buffer);
            Require(negativeLayer.Status == CellReadStatus.InvalidCell && negativeLayer.Required == 0 &&
                negativeLayer.Written == 0 && negativeLayer.Version == version &&
                AllSentinels(buffer, buffer.Length), "I06_negativeLayer", "非法负层应拒绝且不探测桶");
            CellReadResult highLayer = index.ReadCell(new CellKey((IndexLayer)4, 0, 0), buffer);
            Require(highLayer.Status == CellReadStatus.InvalidCell && highLayer.Required == 0 &&
                highLayer.Written == 0 && AllSentinels(buffer, buffer.Length), "I06_highLayer", "非法超界层应拒绝且不探测桶");
            Require(index.BucketVisits == visitsBefore, "I06", "非法格键不得增加桶探测次数");

            CellReadResult emptyCell = index.ReadCell(new CellSpec(3, -77, 55).ToProductKey(), buffer);
            Require(emptyCell.Status == CellReadStatus.Complete && emptyCell.Required == 0 &&
                emptyCell.Written == 0 && emptyCell.Version == version &&
                AllSentinels(buffer, buffer.Length) && index.BucketVisits == visitsBefore + 1,
                "I06_empty", "空桶应完整读出零成员且仅探测一次");
        });

        RunCase("I07_InvalidHandleAndInvalidInputAtomic", () =>
        {
            CellMembershipIndex index = new CellMembershipIndex(session);
            IndexOracle oracle = new IndexOracle();
            EntityHandle valid = new EntityHandle(session, 41, 1);
            ApplyAndCheck("I07_setup", index, oracle, valid, Cells(1, -1, 0, 0, 0), universe, MembershipChangeStatus.Applied);
            IndexSnapshot before = CaptureSnapshot(index, universe, "I07");

            WorldSession otherWorld = new WorldSession(202, 7);
            EntityHandle[] badHandles =
            {
                new EntityHandle(otherWorld, 41, 1),
                new EntityHandle(new WorldSession(101, 8), 41, 1),
                new EntityHandle(session, -1, 1),
                new EntityHandle(session, 41, 0),
                new EntityHandle(session, 41, -3)
            };
            for (int i = 0; i < badHandles.Length; i++)
            {
                MembershipUpdate update = index.SetMembership(badHandles[i], new[] { new CellSpec(1, 9, 9).ToProductKey() });
                Require(update.Status == MembershipChangeStatus.InvalidHandle && update.Version == before.Version &&
                    update.AddedCount == 0 && update.RemovedCount == 0, "I07_badHandle" + i, "非法句柄应拒绝且零副作用");
                string? stable = SnapshotDifference(before, CaptureSnapshot(index, universe, "I07"));
                Require(stable is null, "I07_badHandleState" + i, stable ?? string.Empty);
            }

            CellKey[][] badTargets =
            {
                new[] { new CellSpec(1, 0, 0).ToProductKey(), new CellSpec(1, 0, 0).ToProductKey() },
                new[] { new CellKey((IndexLayer)(-1), 0, 0) },
                new[] { new CellKey((IndexLayer)4, 0, 0) },
                new[] { new CellSpec(1, 0, 0).ToProductKey(), new CellKey((IndexLayer)9, 1, 1) }
            };
            for (int i = 0; i < badTargets.Length; i++)
            {
                MembershipUpdate update = index.SetMembership(valid, badTargets[i]);
                Require(update.Status == MembershipChangeStatus.InvalidInput && update.Version == before.Version &&
                    update.AddedCount == 0 && update.RemovedCount == 0, "I07_badInput" + i, "非法目标格应拒绝且零副作用");
                string? stable = SnapshotDifference(before, CaptureSnapshot(index, universe, "I07"));
                Require(stable is null, "I07_badInputState" + i, stable ?? string.Empty);
            }
        });

        RunCase("I08_GenerationConflictStaleAndPromotion", () =>
        {
            CellMembershipIndex index = new CellMembershipIndex(session);
            EntityHandle gen1 = new EntityHandle(session, 50, 1);
            EntityHandle gen2 = new EntityHandle(session, 50, 2);
            EntityHandle gen3 = new EntityHandle(session, 50, 3);
            CellSpec firstCell = new CellSpec(1, -1, -1);
            CellSpec secondCell = new CellSpec(3, -1, 2);
            CellSpec thirdCell = new CellSpec(2, 7, 7);

            MembershipUpdate initial = index.SetMembership(gen1, new[] { firstCell.ToProductKey() });
            Require(initial.Status == MembershipChangeStatus.Applied && initial.AddedCount == 1 && index.Version == 1,
                "I08_initial", "初代应成功登记");
            IndexSnapshot beforeConflict = CaptureSnapshot(index, universe, "I08");
            MembershipUpdate conflict = index.SetMembership(gen2, new[] { secondCell.ToProductKey() });
            Require(conflict.Status == MembershipChangeStatus.Conflict && conflict.Version == beforeConflict.Version &&
                conflict.AddedCount == 0 && conflict.RemovedCount == 0, "I08_conflict", "旧代仍持有成员时新代应冲突拒绝");
            string? conflictStable = SnapshotDifference(beforeConflict, CaptureSnapshot(index, universe, "I08"));
            Require(conflictStable is null, "I08_conflictState", conflictStable ?? string.Empty);

            MembershipUpdate cleared = index.ClearMembership(gen1);
            Require(cleared.Status == MembershipChangeStatus.Applied && cleared.RemovedCount == 1 && index.Version == 2,
                "I08_clear", "旧代清空应释放成员");
            MembershipUpdate promoted = index.SetMembership(gen2, new[] { secondCell.ToProductKey() });
            Require(promoted.Status == MembershipChangeStatus.Applied && promoted.AddedCount == 1 && index.Version == 3,
                "I08_promote", "旧代释放后新代应成功");
            IndexSnapshot beforeStale = CaptureSnapshot(index, universe, "I08");
            MembershipUpdate staleSet = index.SetMembership(gen1, new[] { firstCell.ToProductKey() });
            Require(staleSet.Status == MembershipChangeStatus.StaleGeneration && staleSet.Version == beforeStale.Version &&
                staleSet.AddedCount == 0 && staleSet.RemovedCount == 0, "I08_staleSet", "旧代写入应拒绝");
            MembershipUpdate staleClear = index.ClearMembership(gen1);
            Require(staleClear.Status == MembershipChangeStatus.StaleGeneration && staleClear.Version == beforeStale.Version,
                "I08_staleClear", "旧代清空应拒绝");
            string? staleStable = SnapshotDifference(beforeStale, CaptureSnapshot(index, universe, "I08"));
            Require(staleStable is null, "I08_staleState", staleStable ?? string.Empty);

            MembershipUpdate cleared2 = index.ClearMembership(gen2);
            Require(cleared2.Status == MembershipChangeStatus.Applied && cleared2.Version == 4,
                "I08_clear2", "二代清空应成功");
            MembershipUpdate promoted3 = index.SetMembership(gen3, new[] { thirdCell.ToProductKey() });
            Require(promoted3.Status == MembershipChangeStatus.Applied && promoted3.AddedCount == 1,
                "I08_promote3", "无成员的新代应成功跨层登记");
            string? finalState = CheckIndexState("I08", index, ExpectedGenerationOracle(gen3, thirdCell), universe);
            Require(finalState is null, "I08_final", finalState ?? string.Empty);
        });

        RunCase("I09_UnsubscribedFarRegionMaintained", () =>
        {
            CellMembershipIndex index = new CellMembershipIndex(session);
            IndexOracle oracle = new IndexOracle();
            EntityHandle handle = new EntityHandle(session, 61, 1);
            CellSpec far = new CellSpec(1, -100, 100);
            CellSpec largeFar = new CellSpec(3, 100, -100);
            ApplyAndCheck("I09_far", index, oracle, handle, new[] { far, largeFar }, universe, MembershipChangeStatus.Applied);
            CellReadResult farRead = index.ReadCell(far.ToProductKey(), FillHandleBuffer(2));
            Require(farRead.Status == CellReadStatus.Complete && farRead.Required == 1 &&
                farRead.Written == 1 && farRead.Version == 1, "I09", "无观察者订阅的远区格仍须维护真实反向桶");
            ApplyAndCheck("I09_leave", index, oracle, handle, new[] { far }, universe, MembershipChangeStatus.Applied);
            Require(index.BucketCount == 1 && index.BucketRemoves == 1, "I09", "远区格迁出后应删去该桶");
        });

        RunCase("I10_RejectedCallsNoHalfPublishedState", () =>
        {
            CellMembershipIndex index = new CellMembershipIndex(session);
            IndexOracle oracle = new IndexOracle();
            EntityHandle handle = new EntityHandle(session, 71, 1);
            ApplyAndCheck("I10_before", index, oracle, handle, Cells(1, -3, -1, -2, 0, 0, 0), universe, MembershipChangeStatus.Applied);
            IndexSnapshot before = CaptureSnapshot(index, universe, "I10");

            MembershipUpdate rejected = index.SetMembership(handle, new[]
            {
                new CellSpec(1, -2, 0).ToProductKey(),
                new CellSpec(1, -2, 0).ToProductKey(),
                new CellKey((IndexLayer)4, 3, 3)
            });
            Require(rejected.Status == MembershipChangeStatus.InvalidInput && rejected.Version == before.Version &&
                rejected.AddedCount == 0 && rejected.RemovedCount == 0, "I10_status", "混合非法输入应整体拒绝");
            string? stable = SnapshotDifference(before, CaptureSnapshot(index, universe, "I10"));
            Require(stable is null, "I10_state", stable ?? string.Empty);
        });
    }

    /// <summary>执行负控：确认断言器会抓住交集误写、桶成员缺失、哨兵破坏和版本伪增。</summary>
    private static void RunNegativeControls()
    {
        RunCase("N01_MutatedIntersectionExpectationRejected", () =>
        {
            CellSpec[] oldCells = Cells(1, 0, 0, 1, 0, 2, 0);
            CellSpec[] targetCells = Cells(1, 2, 0, 3, 0, 4, 0);
            OracleDiff oracle = SetOracle.Diff(oldCells, targetCells);
            CellKey[] added = ToProduct(Cells(1, 2, 0, 3, 0));
            CellKey[] removed = ToProduct(Cells(1, 0, 0, 1, 0));
            CellDeltaResult mutated = new CellDeltaResult(CellDeltaStatus.Computed, 2, 2, 2, 2, 1);
            string? error = DiffError(oracle, mutated, added, removed, 4, 4);
            Require(error is not null && error.Contains("交集", StringComparison.Ordinal),
                "N01", "负控：把交集键写入输出必须被断言器判红");
        });

        RunCase("N02_MissingBucketMemberRejected", () =>
        {
            IndexSnapshot snapshot = new IndexSnapshot();
            snapshot.Version = 1;
            snapshot.BucketAdds = 1;
            snapshot.BucketRemoves = 0;
            snapshot.BucketCount = 1;
            snapshot.EntityCount = 1;
            snapshot.BucketVisits = 1;
            snapshot.Cells.Add("1:0:0", new HashSet<string> { "101/7/1/1" });
            IndexSnapshot corrupted = new IndexSnapshot();
            corrupted.Version = 1;
            corrupted.BucketAdds = 1;
            corrupted.BucketRemoves = 0;
            corrupted.BucketCount = 1;
            corrupted.EntityCount = 1;
            corrupted.BucketVisits = 1;
            corrupted.Cells.Add("1:0:0", new HashSet<string>());
            string? error = SnapshotDifference(snapshot, corrupted);
            Require(error is not null && error.Contains("1:0:0", StringComparison.Ordinal),
                "N02", "负控：桶成员缺失必须被快照比对判红");
        });

        RunCase("N03_CorruptedSentinelOnRejectionRejected", () =>
        {
            EntityHandle[] buffer = FillHandleBuffer(3);
            buffer[1] = new EntityHandle(session, 1, 1);
            string error = CellReadError(
                new CellReadResult(CellReadStatus.InsufficientCapacity, 3, 0, 9),
                CellReadStatus.InsufficientCapacity, 3, 0, 9, buffer, 0);
            Require(error.Length > 0 && error.Contains("哨兵", StringComparison.Ordinal),
                "N03", "负控：容量不足时哨兵被改写必须判红");
        });

        RunCase("N04_VersionBumpOnRejectionRejected", () =>
        {
            IndexSnapshot before = new IndexSnapshot();
            before.Version = 4;
            IndexSnapshot after = new IndexSnapshot();
            after.Version = 5;
            string? error = SnapshotDifference(before, after);
            Require(error is not null && error.Contains("Version", StringComparison.Ordinal),
                "N04", "负控：拒绝调用后版本伪增必须判红");
        });
    }

    /// <summary>按确定性伪随机目标序列核对每步差量、累计桶计数与全格反向成员。</summary>
    private static void RunOracleSequence(int steps)
    {
        CellMembershipIndex index = new CellMembershipIndex(session);
        IndexOracle oracle = new IndexOracle();
        EntityHandle[] handles =
        {
            new EntityHandle(session, 81, 1),
            new EntityHandle(session, 82, 1),
            new EntityHandle(session, 83, 1)
        };
        CellSpec[] pool =
        {
            new CellSpec(0, -1, -1), new CellSpec(0, 0, 0),
            new CellSpec(1, -100, 100), new CellSpec(1, -4, -3), new CellSpec(1, -3, -2),
            new CellSpec(1, -2, 0), new CellSpec(1, -1, 0), new CellSpec(1, 0, 0),
            new CellSpec(1, 1, 1), new CellSpec(1, 2, 0), new CellSpec(1, 3, 4), new CellSpec(1, 4, 4),
            new CellSpec(2, 0, 0), new CellSpec(2, 5, -5), new CellSpec(3, 100, -100)
        };
        long seed = 20261223L;
        CellSpec[][] previous = new CellSpec[handles.Length][];
        for (int i = 0; i < handles.Length; i++)
        {
            previous[i] = Array.Empty<CellSpec>();
        }

        for (int step = 0; step < steps; step++)
        {
            int entityIndex = (int)(Next(ref seed) % (uint)handles.Length);
            int count = (int)(Next(ref seed) % 5);
            Dictionary<string, CellSpec> chosen = new Dictionary<string, CellSpec>();
            for (int k = 0; k < count; k++)
            {
                CellSpec cell = pool[Next(ref seed) % (uint)pool.Length];
                chosen[cell.Key] = cell;
            }
            CellSpec[] target = new CellSpec[chosen.Count];
            chosen.Values.CopyTo(target, 0);
            if (step % 17 == 0 && previous[entityIndex].Length > 0)
            {
                target = previous[entityIndex];
            }
            previous[entityIndex] = target;

            MembershipChangeStatus expected = SetOracle.Diff(oracle.TargetsOf(HandleText.Of(handles[entityIndex])), target).Added.Count +
                SetOracle.Diff(oracle.TargetsOf(HandleText.Of(handles[entityIndex])), target).Removed.Count == 0
                    ? MembershipChangeStatus.Unchanged
                    : MembershipChangeStatus.Applied;
            ApplyAndCheck("I03_step" + step, index, oracle, handles[entityIndex], target, universe, expected);
        }

        Require(oracle.ExpectedAdds == index.BucketAdds && oracle.ExpectedRemoves == index.BucketRemoves,
            "I03_totals", "累计真实桶增删次数必须恰等于 oracle 差集大小之和");
    }

    /// <summary>确定性 32 位线性同余伪随机源。</summary>
    private static uint Next(ref long seed)
    {
        seed = (seed * 6364136223846793005L + 1442695040888963407L) & long.MaxValue;
        return (uint)(seed >> 32);
    }

    /// <summary>构造同层连续 X 坐标格集合，Z 固定为零。</summary>
    private static CellSpec[] Cells(int layer, params int[] xs)
    {
        CellSpec[] cells = new CellSpec[xs.Length / 2];
        for (int i = 0; i < cells.Length; i++)
        {
            cells[i] = new CellSpec(layer, xs[i * 2], xs[i * 2 + 1]);
        }
        return cells;
    }

    /// <summary>把独立真值格转换为产品格键数组。</summary>
    private static CellKey[] ToProduct(CellSpec[] cells)
    {
        CellKey[] keys = new CellKey[cells.Length];
        for (int i = 0; i < cells.Length; i++)
        {
            keys[i] = cells[i].ToProductKey();
        }
        return keys;
    }

    /// <summary>用哨兵格键填满调用方缓冲。</summary>
    private static CellKey[] FillKeyBuffer(int length)
    {
        CellKey[] buffer = new CellKey[length];
        for (int i = 0; i < length; i++)
        {
            buffer[i] = sentinelKey;
        }
        return buffer;
    }

    /// <summary>用哨兵句柄填满调用方缓冲。</summary>
    private static EntityHandle[] FillHandleBuffer(int length)
    {
        EntityHandle[] buffer = new EntityHandle[length];
        for (int i = 0; i < length; i++)
        {
            buffer[i] = sentinelHandle;
        }
        return buffer;
    }

    /// <summary>检查缓冲区尾部哨兵是否完整保留。</summary>
    private static bool AllSentinels(CellKey[] buffer, int start)
    {
        for (int i = start; i < buffer.Length; i++)
        {
            if (buffer[i] != sentinelKey)
            {
                return false;
            }
        }
        return true;
    }

    /// <summary>检查缓冲区尾部哨兵是否完整保留。</summary>
    private static bool AllSentinels(EntityHandle[] buffer, int start)
    {
        for (int i = start; i < buffer.Length; i++)
        {
            if (buffer[i] != sentinelHandle)
            {
                return false;
            }
        }
        return true;
    }

    /// <summary>把已写出的句柄缓冲转成文本集合。</summary>
    private static HashSet<string> ReadHandleSet(EntityHandle[] buffer, int written)
    {
        HashSet<string> result = new HashSet<string>();
        for (int i = 0; i < written; i++)
        {
            result.Add(HandleText.Of(buffer[i]));
        }
        return result;
    }

    /// <summary>逐字段对照纯差量结果、输出集合与哨兵，返回首个错误或 null。</summary>
    private static string? DiffError(
        OracleDiff oracle,
        CellDeltaResult result,
        CellKey[] addedBuffer,
        CellKey[] removedBuffer,
        int addedCapacity,
        int removedCapacity)
    {
        if (!oracle.IsValid)
        {
            if (result.Status != CellDeltaStatus.InvalidInput || result.AddedWritten != 0 ||
                result.RemovedWritten != 0 || result.AddedRequired != 0 || result.RemovedRequired != 0 ||
                result.SharedCount != 0 || !AllSentinels(addedBuffer, 0) || !AllSentinels(removedBuffer, 0))
            {
                return "非法输入应返回 InvalidInput 且两缓冲哨兵不变";
            }
            return null;
        }

        bool shortAdded = addedCapacity < oracle.Added.Count;
        bool shortRemoved = removedCapacity < oracle.Removed.Count;
        if (shortAdded || shortRemoved)
        {
            if (result.Status != CellDeltaStatus.InsufficientCapacity || result.AddedWritten != 0 ||
                result.RemovedWritten != 0 || result.AddedRequired != oracle.Added.Count ||
                result.RemovedRequired != oracle.Removed.Count || result.SharedCount != oracle.Shared.Count ||
                !AllSentinels(addedBuffer, 0) || !AllSentinels(removedBuffer, 0))
            {
                return "容量不足应原子拒绝并报告所需容量与交集大小";
            }
            return null;
        }

        if (result.Status != CellDeltaStatus.Computed || result.AddedWritten != oracle.Added.Count ||
            result.RemovedWritten != oracle.Removed.Count || result.AddedRequired != oracle.Added.Count ||
            result.RemovedRequired != oracle.Removed.Count || result.SharedCount != oracle.Shared.Count)
        {
            return "计算状态或差量计数与集合 oracle 不一致";
        }

        HashSet<string> actualAdded = new HashSet<string>();
        for (int i = 0; i < result.AddedWritten; i++)
        {
            string key = CellSpec.FromProductKey(addedBuffer[i]).Key;
            if (!actualAdded.Add(key) || oracle.Shared.Contains(key) || oracle.Removed.Contains(key))
            {
                return "新增输出包含重复键或交集/移除键";
            }
        }
        HashSet<string> actualRemoved = new HashSet<string>();
        for (int i = 0; i < result.RemovedWritten; i++)
        {
            string key = CellSpec.FromProductKey(removedBuffer[i]).Key;
            if (!actualRemoved.Add(key) || oracle.Shared.Contains(key) || oracle.Added.Contains(key))
            {
                return "移除输出包含重复键或交集/新增键";
            }
        }
        if (!actualAdded.SetEquals(oracle.Added) || !actualRemoved.SetEquals(oracle.Removed))
        {
            return "新增或移除集合与数学集合 oracle 不一致";
        }
        if (!AllSentinels(addedBuffer, result.AddedWritten) || !AllSentinels(removedBuffer, result.RemovedWritten))
        {
            return "输出尾部哨兵被越界改写";
        }
        return null;
    }

    /// <summary>核对一次纯差量用例，包含缓冲哨兵与交集不写约束。</summary>
    private static void VerifyDiff(
        CellSpec[] oldCells,
        CellSpec[] targetCells,
        int addedCapacity,
        int removedCapacity)
    {
        VerifyDiff("diff", oldCells, targetCells, addedCapacity, removedCapacity);
    }

    /// <summary>以具名上下文核对一次纯差量用例。</summary>
    private static void VerifyDiff(
        string name,
        CellSpec[] oldCells,
        CellSpec[] targetCells,
        int addedCapacity,
        int removedCapacity)
    {
        OracleDiff oracle = SetOracle.Diff(oldCells, targetCells);
        CellKey[] addedBuffer = FillKeyBuffer(addedCapacity);
        CellKey[] removedBuffer = FillKeyBuffer(removedCapacity);
        CellDeltaResult result = CellDeltaRules.Diff(
            ToProduct(oldCells), ToProduct(targetCells), addedBuffer, removedBuffer);
        string? error = DiffError(oracle, result, addedBuffer, removedBuffer, addedCapacity, removedCapacity);
        Require(error is null, name, error ?? string.Empty);
    }

    /// <summary>核对一次成员更新结果的状态、版本和真实增删数。</summary>
    private static string? MembershipUpdateError(
        IndexOracle oracle,
        MembershipUpdate update,
        OracleDiff diff,
        MembershipChangeStatus expectedStatus)
    {
        if (update.Status != expectedStatus || update.Version != oracle.ExpectedVersion ||
            update.AddedCount != diff.Added.Count || update.RemovedCount != diff.Removed.Count)
        {
            return $"状态/版本/差量数不符：期望 {expectedStatus}@{oracle.ExpectedVersion} 增{diff.Added.Count}删{diff.Removed.Count}，" +
                $"实际 {update.Status}@{update.Version} 增{update.AddedCount}删{update.RemovedCount}";
        }
        return null;
    }

    /// <summary>先按 oracle 应用目标，再调用产品并核对真实反向桶与累计计数。</summary>
    private static void ApplyAndCheck(
        string name,
        CellMembershipIndex index,
        IndexOracle oracle,
        EntityHandle handle,
        CellSpec[] target,
        CellSpec[] cells,
        MembershipChangeStatus expectedStatus)
    {
        OracleDiff diff = oracle.Apply(HandleText.Of(handle), target);
        MembershipUpdate update = index.SetMembership(handle, ToProduct(target));
        string? updateError = MembershipUpdateError(oracle, update, diff, expectedStatus);
        Require(updateError is null, name + "/update", updateError ?? string.Empty);
        string? stateError = CheckIndexState(name, index, oracle, cells);
        Require(stateError is null, name + "/state", stateError ?? string.Empty);
    }

    /// <summary>核对产品版本、累计桶增删、桶数、实体数以及逐格反向读取结果。</summary>
    private static string? CheckIndexState(
        string name,
        CellMembershipIndex index,
        IndexOracle oracle,
        CellSpec[] cells)
    {
        if (index.Version != oracle.ExpectedVersion || index.BucketAdds != oracle.ExpectedAdds ||
            index.BucketRemoves != oracle.ExpectedRemoves || index.BucketCount != oracle.MembersByCell.Count ||
            index.EntityCount != oracle.EntityCount)
        {
            return $"{name} 计数不符：版本 {index.Version}/{oracle.ExpectedVersion}，" +
                $"增 {index.BucketAdds}/{oracle.ExpectedAdds}，删 {index.BucketRemoves}/{oracle.ExpectedRemoves}，" +
                $"桶 {index.BucketCount}/{oracle.MembersByCell.Count}，实体 {index.EntityCount}/{oracle.EntityCount}";
        }
        IndexSnapshot before = new IndexSnapshot();
        before.Version = index.Version;
        before.BucketAdds = index.BucketAdds;
        before.BucketRemoves = index.BucketRemoves;
        before.BucketCount = index.BucketCount;
        before.EntityCount = index.EntityCount;
        before.BucketVisits = index.BucketVisits;
        before.Cells = oracle.MembersByCell;
        IndexSnapshot after = CaptureSnapshot(index, cells, name);
        long expectedVisits = before.BucketVisits + cells.Length;
        if (after.BucketVisits != expectedVisits)
        {
            return $"{name} 单格读取探测次数 {after.BucketVisits} 不等于 {expectedVisits}";
        }
        return SnapshotDifference(before, after);
    }

    /// <summary>采集一次产品全部可观察状态，供原子性比对与负控使用。</summary>
    private static IndexSnapshot CaptureSnapshot(CellMembershipIndex index, CellSpec[] cells, string name)
    {
        IndexSnapshot snapshot = new IndexSnapshot();
        snapshot.Version = index.Version;
        snapshot.BucketAdds = index.BucketAdds;
        snapshot.BucketRemoves = index.BucketRemoves;
        snapshot.BucketCount = index.BucketCount;
        snapshot.EntityCount = index.EntityCount;
        for (int i = 0; i < cells.Length; i++)
        {
            string cellKey = cells[i].Key;
            EntityHandle[] buffer = FillHandleBuffer(ReadBufferCapacity);
            CellReadResult result = index.ReadCell(cells[i].ToProductKey(), buffer);
            if (result.Status != CellReadStatus.Complete || result.Written != result.Required ||
                result.Version != index.Version || result.Required > ReadBufferCapacity ||
                !AllSentinels(buffer, result.Written))
            {
                Require(false, name + "/read" + cellKey,
                    $"单格读取异常：状态 {result.Status} 需 {result.Required} 写 {result.Written} 版本 {result.Version}");
                continue;
            }
            HashSet<string> members = ReadHandleSet(buffer, result.Written);
            if (members.Count > 0)
            {
                snapshot.Cells.Add(cellKey, members);
            }
        }
        snapshot.BucketVisits = index.BucketVisits;
        return snapshot;
    }

    /// <summary>返回两次可观察状态的第一个差异，无差异返回 null。</summary>
    private static string? SnapshotDifference(IndexSnapshot expected, IndexSnapshot actual)
    {
        if (expected.Version != actual.Version)
        {
            return $"Version 期望 {expected.Version} 实际 {actual.Version}";
        }
        if (expected.BucketAdds != actual.BucketAdds)
        {
            return $"BucketAdds 期望 {expected.BucketAdds} 实际 {actual.BucketAdds}";
        }
        if (expected.BucketRemoves != actual.BucketRemoves)
        {
            return $"BucketRemoves 期望 {expected.BucketRemoves} 实际 {actual.BucketRemoves}";
        }
        if (expected.BucketCount != actual.BucketCount)
        {
            return $"BucketCount 期望 {expected.BucketCount} 实际 {actual.BucketCount}";
        }
        if (expected.EntityCount != actual.EntityCount)
        {
            return $"EntityCount 期望 {expected.EntityCount} 实际 {actual.EntityCount}";
        }
        HashSet<string> allCells = new HashSet<string>(expected.Cells.Keys);
        allCells.UnionWith(actual.Cells.Keys);
        foreach (string cellKey in allCells)
        {
            bool hasExpected = expected.Cells.TryGetValue(cellKey, out HashSet<string>? expectedMembers);
            bool hasActual = actual.Cells.TryGetValue(cellKey, out HashSet<string>? actualMembers);
            if (hasExpected != hasActual ||
                (hasExpected && hasActual && !expectedMembers!.SetEquals(actualMembers!)))
            {
                return $"格 {cellKey} 反向成员不一致";
            }
        }
        return null;
    }

    /// <summary>核对单格读取状态、所需容量、写出数、版本与尾部哨兵。</summary>
    private static string CellReadError(
        CellReadResult result,
        CellReadStatus expectedStatus,
        int expectedRequired,
        int expectedWritten,
        long expectedVersion,
        EntityHandle[] buffer,
        int sentinelStart)
    {
        if (result.Status != expectedStatus || result.Required != expectedRequired ||
            result.Written != expectedWritten || result.Version != expectedVersion)
        {
            return $"单格结果不符：期望 {expectedStatus}/{expectedRequired}/{expectedWritten}/{expectedVersion}，" +
                $"实际 {result.Status}/{result.Required}/{result.Written}/{result.Version}";
        }
        if (!AllSentinels(buffer, sentinelStart))
        {
            return "缓冲区哨兵被破坏";
        }
        return string.Empty;
    }

    /// <summary>为错代用例构造仅含目标实体的真值快照依据。</summary>
    private static IndexOracle ExpectedGenerationOracle(EntityHandle handle, CellSpec cell)
    {
        IndexOracle oracle = new IndexOracle();
        oracle.Apply(HandleText.Of(handle), new[] { cell });
        oracle.ExpectedVersion = 5;
        oracle.ExpectedAdds = 3;
        oracle.ExpectedRemoves = 2;
        return oracle;
    }

    /// <summary>记录一次失败断言并保留首个关键错误。</summary>
    private static void RecordFailure(string name, string detail)
    {
        failureCount++;
        Console.WriteLine($"FAIL {name}: {detail}");
        if (firstError.Length == 0)
        {
            firstError = name + ": " + detail;
        }
    }

    /// <summary>断言条件成立，否则记录失败与首个关键错误。</summary>
    private static void Require(bool condition, string name, string detail)
    {
        if (!condition)
        {
            RecordFailure(name, detail);
        }
    }

    /// <summary>运行一个具名用例并捕获未处理异常。</summary>
    private static void RunCase(string name, Action body)
    {
        caseCount++;
        try
        {
            body();
            Console.WriteLine($"PASS {name}");
        }
        catch (Exception error)
        {
            RecordFailure(name, "EXCEPTION " + error.GetType().Name + ": " + error.Message);
        }
    }

    /// <summary>独立数学真值维护的索引成员与累计计数。</summary>
    private sealed class IndexOracle
    {
        /// <summary>格键到实体身份集合的反向真值。</summary>
        public Dictionary<string, HashSet<string>> MembersByCell = new Dictionary<string, HashSet<string>>();

        /// <summary>实体身份到当前目标格集合的真值。</summary>
        public Dictionary<string, CellSpec[]> TargetsByEntity = new Dictionary<string, CellSpec[]>();

        /// <summary>期望索引版本。</summary>
        public long ExpectedVersion;

        /// <summary>期望累计真实桶新增数。</summary>
        public long ExpectedAdds;

        /// <summary>期望累计真实桶移除数。</summary>
        public long ExpectedRemoves;

        /// <summary>读取实体的当前真值目标集合。</summary>
        public CellSpec[] TargetsOf(string handleKey)
        {
            if (TargetsByEntity.TryGetValue(handleKey, out CellSpec[]? target))
            {
                return target ?? Array.Empty<CellSpec>();
            }
            return Array.Empty<CellSpec>();
        }

        /// <summary>按集合差量更新真值反向桶与累计计数。</summary>
        public OracleDiff Apply(string handleKey, CellSpec[] target)
        {
            OracleDiff diff = SetOracle.Diff(TargetsOf(handleKey), target);
            if (!diff.IsValid)
            {
                return diff;
            }
            foreach (string key in diff.Removed)
            {
                if (MembersByCell.TryGetValue(key, out HashSet<string>? members))
                {
                    members.Remove(handleKey);
                    if (members.Count == 0)
                    {
                        MembersByCell.Remove(key);
                    }
                }
            }
            foreach (string key in diff.Added)
            {
                if (!MembersByCell.TryGetValue(key, out HashSet<string>? members))
                {
                    members = new HashSet<string>();
                    MembersByCell.Add(key, members);
                }
                members.Add(handleKey);
            }
            if (target.Length == 0)
            {
                TargetsByEntity.Remove(handleKey);
            }
            else
            {
                TargetsByEntity[handleKey] = target;
            }
            if (diff.Added.Count > 0 || diff.Removed.Count > 0)
            {
                ExpectedVersion++;
            }
            ExpectedAdds += diff.Added.Count;
            ExpectedRemoves += diff.Removed.Count;
            return diff;
        }

        /// <summary>按清空语义从真值中移除实体全部成员。</summary>
        public OracleDiff Clear(string handleKey)
        {
            return Apply(handleKey, Array.Empty<CellSpec>());
        }

        /// <summary>统计至少拥有一个正式格的实体数量。</summary>
        public int EntityCount
        {
            get
            {
                HashSet<string> entities = new HashSet<string>();
                foreach (HashSet<string> members in MembersByCell.Values)
                {
                    entities.UnionWith(members);
                }
                return entities.Count;
            }
        }
    }

    /// <summary>一次可观察的索引状态快照，用于原子性比对。</summary>
    private sealed class IndexSnapshot
    {
        /// <summary>索引版本。</summary>
        public long Version;

        /// <summary>累计桶新增次数。</summary>
        public long BucketAdds;

        /// <summary>累计桶移除次数。</summary>
        public long BucketRemoves;

        /// <summary>当前非空桶数量。</summary>
        public int BucketCount;

        /// <summary>当前有正式格的实体数量。</summary>
        public int EntityCount;

        /// <summary>单格读取探测次数。</summary>
        public long BucketVisits;

        /// <summary>逐格反向成员集合。</summary>
        public Dictionary<string, HashSet<string>> Cells = new Dictionary<string, HashSet<string>>();
    }
}

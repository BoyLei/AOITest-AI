using System;
using System.Collections.Generic;
using WorldSpatial.V1.Contracts;
using WorldSpatial.V1.TestHarness.Replay;

namespace WorldSpatial.V1.Independent.A19;

/// <summary>
/// A19 独立验收执行器：从公开不可变输入流独立重算数学真值，
/// 核对连续轨迹、身份合法域、完整 64 位种子回放一致性、四类帧与故障负控。
/// </summary>
internal static class Program
{
    /// <summary>默认回放归属世界会话。</summary>
    private const long DefaultWorldId = 1;

    /// <summary>默认回放会话号。</summary>
    private const long DefaultSessionId = 1;

    /// <summary>位置浮点比较容差。</summary>
    private const double PositionTolerance = 1e-9;

    /// <summary>本独测使用的固定世界会话。</summary>
    private static readonly WorldSession session = new WorldSession(DefaultWorldId, DefaultSessionId);

    /// <summary>执行用例数。</summary>
    private static int caseCount;

    /// <summary>失败断言数。</summary>
    private static int failureCount;

    /// <summary>首个关键错误。</summary>
    private static string firstError = string.Empty;

    /// <summary>观测到的种子摘要，仅作为证据输出，不作为真值。</summary>
    private static readonly Dictionary<long, string> observedDigests = new Dictionary<long, string>();

    /// <summary>观测到的独立流指纹，仅作为证据输出，不作为真值。</summary>
    private static readonly Dictionary<long, string> observedFingerprints = new Dictionary<long, string>();

    /// <summary>执行全部独立用例与负控；任何失败返回非零。</summary>
    private static int Main()
    {
        RunIdentityAndDomainCases();
        RunSeedMatrixCases();
        RunTrajectoryAndTruthCases();
        RunNegativeControls();
        RunFootprintDigestCases();
        Console.WriteLine($"CASES={caseCount} FAILURES={failureCount}");
        if (firstError.Length > 0)
        {
            Console.WriteLine($"FIRST_ERROR={firstError}");
        }
        PrintObservedDigests();
        return failureCount == 0 ? 0 : 1;
    }

    /// <summary>核对身份合法域、槽位非负与坏输入拒绝。</summary>
    private static void RunIdentityAndDomainCases()
    {
        RunCase("I01_IdentityLegalDomain", () =>
        {
            long[] worldIds = { long.MinValue, -1, 0, 1, 17, long.MaxValue };
            long[] sessionIds = { -1, 0, 1, 9 };
            int[] slots = { int.MinValue, -1, 0, 1, 42, int.MaxValue };
            long[] generations = { long.MinValue, -1, 0, 1, 3, long.MaxValue };
            foreach (long worldId in worldIds)
            {
                foreach (long sessionId in sessionIds)
                {
                    WorldSession owner = new WorldSession(worldId, sessionId);
                    bool expectedOwner = worldId > 0 && sessionId > 0;
                    Require(ReplayIdentity.IsValidOwner(owner) == expectedOwner, "I01_owner", $"{owner}");
                    foreach (int slot in slots)
                    {
                        foreach (long generation in generations)
                        {
                            bool expectedHandle = expectedOwner && slot >= 0 && generation > 0;
                            EntityHandle entity = new EntityHandle(owner, slot, generation);
                            ObserverHandle observer = new ObserverHandle(owner, slot, generation);
                            Require(ReplayIdentity.IsValidEntityHandle(entity) == expectedHandle,
                                "I01_entity", $"{entity}");
                            Require(ReplayIdentity.IsValidObserverHandle(observer) == expectedHandle,
                                "I01_observer", $"{observer}");
                            Require(ReplayIdentity.BelongsTo(session, entity) ==
                                (expectedHandle && owner == session), "I01_entityBelongs", $"{entity}");
                            Require(ReplayIdentity.BelongsTo(session, observer) ==
                                (expectedHandle && owner == session), "I01_observerBelongs", $"{observer}");
                        }
                    }
                }
            }

            EntityHandle firstLife = new EntityHandle(session, 5, 1);
            EntityHandle secondLife = new EntityHandle(session, 5, 2);
            EntityHandle otherSlot = new EntityHandle(session, 6, 1);
            Require(ReplayIdentity.IsSameLifetime(firstLife, firstLife), "I01_lifetime", "同身份应同生命期");
            Require(!ReplayIdentity.IsSameLifetime(firstLife, secondLife), "I01_lifetime", "同槽异代不得同生命期");
            Require(!ReplayIdentity.IsSameLifetime(firstLife, otherSlot), "I01_lifetime", "异槽不得同生命期");
        });

        RunCase("I02_BuilderBadInputRejection", () =>
        {
            ExpectThrows<ArgumentOutOfRangeException>("I02_ownerZero", () =>
                new ReplayScriptBuilder(new WorldSession(0, 1), 1000, 8, 10));
            ExpectThrows<ArgumentOutOfRangeException>("I02_sessionNegative", () =>
                new ReplayScriptBuilder(new WorldSession(1, -1), 1000, 8, 10));
            ExpectThrows<ArgumentOutOfRangeException>("I02_tpsZero", () =>
                new ReplayScriptBuilder(session, 0, 8, 10));
            ExpectThrows<ArgumentOutOfRangeException>("I02_cellSizeNegative", () =>
                new ReplayScriptBuilder(session, 1000, -8, 10));
            ExpectThrows<ArgumentOutOfRangeException>("I02_cellSizeNaN", () =>
                new ReplayScriptBuilder(session, 1000, double.NaN, 10));
            ExpectThrows<ArgumentOutOfRangeException>("I02_frameCountZero", () =>
                new ReplayScriptBuilder(session, 1000, 8, 0));

            ShapeConfig box = new ShapeConfig(ShapeKind.Box, default, new Position(1, 1, 1), 0, 0);
            ViewSpec view = new ViewSpec(new ViewRect(-2, -2, 4, 4), new ViewRect(-4, -4, 8, 8));
            ExpectThrows<ArgumentOutOfRangeException>("I02_entityNegativeSlot", () =>
                new ReplayScriptBuilder(session, 1000, 8, 10).AddEntity(
                    new EntityHandle(session, -1, 1), 1, default, box));
            ExpectThrows<ArgumentOutOfRangeException>("I02_entityZeroGeneration", () =>
                new ReplayScriptBuilder(session, 1000, 8, 10).AddEntity(
                    new EntityHandle(session, 0, 0), 1, default, box));
            ExpectThrows<ArgumentOutOfRangeException>("I02_entityWrongOwner", () =>
                new ReplayScriptBuilder(session, 1000, 8, 10).AddEntity(
                    new EntityHandle(new WorldSession(2, 1), 0, 1), 1, default, box));
            ExpectThrows<ArgumentOutOfRangeException>("I02_observerNegativeSlot", () =>
                new ReplayScriptBuilder(session, 1000, 8, 10).AddObserver(
                    new ObserverHandle(session, -2, 1), view));
            ExpectThrows<ArgumentOutOfRangeException>("I02_businessIdZero", () =>
                new ReplayScriptBuilder(session, 1000, 8, 10).AddEntity(
                    new EntityHandle(session, 0, 1), 0, default, box));
            ExpectThrows<ArgumentOutOfRangeException>("I02_nonFinitePosition", () =>
                new ReplayScriptBuilder(session, 1000, 8, 10).AddEntity(
                    new EntityHandle(session, 0, 1), 1, new Position(double.PositiveInfinity, 0, 0), box));
            ExpectThrows<ArgumentOutOfRangeException>("I02_boxZeroSize", () =>
                new ReplayScriptBuilder(session, 1000, 8, 10).AddEntity(
                    new EntityHandle(session, 0, 1), 1, default,
                    new ShapeConfig(ShapeKind.Box, default, new Position(0, 1, 1), 0, 0)));
            ExpectThrows<ArgumentOutOfRangeException>("I02_capsuleTooShort", () =>
                new ReplayScriptBuilder(session, 1000, 8, 10).AddEntity(
                    new EntityHandle(session, 0, 1), 1, default,
                    new ShapeConfig(ShapeKind.Capsule, default, default, 2, 3)));
            ExpectThrows<ArgumentOutOfRangeException>("I02_preloadExcludesVisible", () =>
                new ReplayScriptBuilder(session, 1000, 8, 10).AddObserver(
                    new ObserverHandle(session, 0, 1),
                    new ViewSpec(new ViewRect(0, 0, 4, 4), new ViewRect(1, 1, 8, 8))));
            ExpectThrows<ArgumentOutOfRangeException>("I02_unorderedRect", () =>
                new ReplayScriptBuilder(session, 1000, 8, 10).AddObserver(
                    new ObserverHandle(session, 0, 1),
                    new ViewSpec(new ViewRect(4, 0, 0, 4), new ViewRect(-4, -4, 8, 8))));
        });

        RunCase("I03_TimelineAndSemanticRejection", () =>
        {
            EntityHandle first = new EntityHandle(session, 0, 1);
            EntityHandle second = new EntityHandle(session, 1, 1);
            ObserverHandle observer = new ObserverHandle(session, 0, 1);
            ShapeConfig box = new ShapeConfig(ShapeKind.Box, default, new Position(1, 1, 1), 0, 0);
            ViewSpec view = new ViewSpec(new ViewRect(-2, -2, 4, 4), new ViewRect(-4, -4, 8, 8));

            ExpectThrows<ArgumentOutOfRangeException>("I03_negativeTick", () =>
                new ReplayScriptBuilder(session, 1000, 8, 20).AddMotion(-1, first, default, 1, 10));
            ExpectThrows<ArgumentOutOfRangeException>("I03_tickPastEnd", () =>
                new ReplayScriptBuilder(session, 1000, 8, 20).AddMotion(20, first, default, 1, 21));
            ExpectThrows<ArgumentOutOfRangeException>("I03_negativeSpeed", () =>
                new ReplayScriptBuilder(session, 1000, 8, 20).AddMotion(0, first, default, -1, 10));
            ExpectThrows<ArgumentOutOfRangeException>("I03_validUntilNotAfterAccept", () =>
                new ReplayScriptBuilder(session, 1000, 8, 20).AddMotion(5, first, default, 1, 5));
            ExpectThrows<ArgumentException>("I03_duplicateInitialHandle", () =>
            {
                ReplayScriptBuilder builder = NewMinimalBuilder();
                builder.AddEntity(first, 1, default, box);
                builder.AddEntity(first, 2, new Position(4, 0, 0), box);
            });
            ExpectThrows<ArgumentException>("I03_duplicateInitialBusinessId", () =>
            {
                ReplayScriptBuilder builder = NewMinimalBuilder();
                builder.AddEntity(first, 1, default, box);
                builder.AddEntity(second, 1, new Position(4, 0, 0), box);
            });
            ExpectThrows<ArgumentException>("I03_duplicateObserver", () =>
            {
                ReplayScriptBuilder builder = NewMinimalBuilder();
                builder.AddObserver(observer, view);
                builder.AddObserver(observer, view);
            });
            ExpectThrows<ArgumentException>("I03_deadEntityWrite", () =>
            {
                ReplayScriptBuilder builder = NewMinimalBuilder();
                builder.AddEntity(first, 1, default, box);
                builder.AddDeath(5, first);
                builder.AddMotion(6, first, new Position(3, 0, 0), 1, 15);
                builder.Build(0);
            });
            ExpectThrows<ArgumentException>("I03_unknownObserverUpdate", () =>
            {
                ReplayScriptBuilder builder = NewMinimalBuilder();
                builder.AddEntity(first, 1, default, box);
                builder.AddObserverUpdate(5, observer, view);
                builder.Build(0);
            });
            ExpectThrows<ArgumentException>("I03_reusedSpawnHandle", () =>
            {
                ReplayScriptBuilder builder = NewMinimalBuilder();
                builder.AddEntity(first, 1, default, box);
                builder.AddDeath(5, first);
                builder.AddSpawn(6, first, 1, default, box);
                builder.Build(0);
            });
            ExpectThrows<ArgumentException>("I03_duplicateLiveBusinessId", () =>
            {
                ReplayScriptBuilder builder = NewMinimalBuilder();
                builder.AddEntity(first, 1, default, box);
                builder.AddSpawn(6, second, 1, default, box);
                builder.Build(0);
            });
            ExpectThrows<ArgumentOutOfRangeException>("I03_markFirstFrame", () =>
                new ReplayScriptBuilder(session, 1000, 8, 20).MarkConcentratedRenewal(0));
            ExpectThrows<ArgumentException>("I03_conflictingMarks", () =>
            {
                ReplayScriptBuilder builder = NewMinimalBuilder();
                builder.MarkConcentratedRenewal(5);
                builder.MarkSameTickExpiry(5);
            });
            ExpectThrows<InvalidOperationException>("I03_renewalNeedsTwoMotions", () =>
            {
                ReplayScriptBuilder builder = NewMinimalBuilder();
                builder.AddEntity(first, 1, default, box);
                builder.AddEntity(second, 2, default, box);
                builder.AddMotion(5, first, new Position(3, 0, 0), 1, 15);
                builder.MarkConcentratedRenewal(5);
                builder.Build(0);
            });
            ExpectThrows<InvalidOperationException>("I03_expiryNeedsTwoRealExpiries", () =>
            {
                ReplayScriptBuilder builder = NewMinimalBuilder();
                builder.AddEntity(first, 1, default, box);
                builder.AddEntity(second, 2, default, box);
                builder.AddMotion(0, first, new Position(3, 0, 0), 1, 5);
                builder.MarkSameTickExpiry(5);
                builder.Build(0);
            });
        });
    }

    /// <summary>核对非负 64 位种子域、负种子拒绝与完整生成回放一致性。</summary>
    private static void RunSeedMatrixCases()
    {
        long[] negativeSeeds = { -1, long.MinValue };
        RunCase("S01_NegativeSeedRejection", () =>
        {
            foreach (long seed in negativeSeeds)
            {
                ExpectThrows<ArgumentOutOfRangeException>("S01_generated" + seed, () =>
                    ReplayScenario.Generated(seed));
                ExpectThrows<ArgumentOutOfRangeException>("S01_generatedOwner" + seed, () =>
                    ReplayScenario.Generated(seed, session));
                ExpectThrows<ArgumentOutOfRangeException>("S01_build" + seed, () =>
                    NewMinimalBuilder().Build(seed));
            }
        });

        long[] positiveSeeds = { 0, 1, 4294967296L, 4294967297L, long.MaxValue };
        foreach (long seed in positiveSeeds)
        {
            RunCase("S02_Seed_" + seed, () => CheckSeedConsistency(seed));
        }

        RunCase("S03_SeedSensitivityNo32BitTruncation", () =>
        {
            HashSet<string> fingerprints = new HashSet<string>();
            HashSet<string> digests = new HashSet<string>();
            foreach (long seed in positiveSeeds)
            {
                ReplayScript script = ReplayScenario.Generated(seed, session);
                fingerprints.Add(IndependentTruth.Fingerprint(script));
                digests.Add(script.Digest);
            }
            Require(fingerprints.Count == positiveSeeds.Length, "S03", "独立指纹必须区分全部种子");
            Require(digests.Count == positiveSeeds.Length, "S03", "产品摘要必须区分全部种子");
            Require(IndependentTruth.Fingerprint(ReplayScenario.Generated(1, session)) !=
                IndependentTruth.Fingerprint(ReplayScenario.Generated(4294967297L, session)),
                "S03", "1 与 2^32+1 不得折叠为同一流");
            Require(IndependentTruth.Fingerprint(ReplayScenario.Generated(0, session)) !=
                IndependentTruth.Fingerprint(ReplayScenario.Generated(4294967296L, session)),
                "S03", "0 与 2^32 不得折叠为同一流");
        });
    }

    /// <summary>核对固定轨迹断点、瞬移、重生、负坐标、双观察者与同刻事件。</summary>
    private static void RunTrajectoryAndTruthCases()
    {
        RunCase("T01_M01ContinuousBreakpoints", () =>
        {
            ReplayScript script = ReplayScenario.M01Fixed(session);
            EntityHandle entity = new EntityHandle(session, 0, 1);
            ObserverHandle firstObserver = new ObserverHandle(session, 0, 1);
            ObserverHandle secondObserver = new ObserverHandle(session, 1, 1);
            double[] expectedX = { 1, 1.5, 2, 2.25, 2.5, 2.25, 2 };
            long[] ticks = { 0, 100, 200, 250, 300, 350, 400 };
            Require(script.FrameCount == 401 && script.FrameKind(0) == ReplayFrameKind.First,
                "T01_header", "M01 帧数与首帧类别不符");
            for (int index = 0; index < ticks.Length; index++)
            {
                long tick = ticks[index];
                double segmentMath = tick <= 200
                    ? 1 + 5.0 * tick / 1000
                    : tick <= 300
                        ? 2 + 5.0 * (tick - 200) / 1000
                        : 2.5 - 5.0 * (tick - 300) / 1000;
                Require(Math.Abs(segmentMath - expectedX[index]) < PositionTolerance,
                    "T01_math" + tick, $"分段闭式 {segmentMath} 不等于手算 {expectedX[index]}");
                Require(Math.Abs(TruthOf(script).PositionAt(tick, entity).X - expectedX[index]) < PositionTolerance,
                    "T01_actual" + tick, $"真值 X 不等于手算 {expectedX[index]}");
            }

            Require(Close(ReplayTruthPosition(script, entity, 0), 1, 0), "T01_x0", "t0 应为 1");
            Require(Close(ReplayTruthPosition(script, entity, 200), 2, 0), "T01_x200", "t200 应为当前位置 2");
            Require(Close(ReplayTruthPosition(script, entity, 300), 2.5, 0), "T01_x300", "t300 应为 2.5");
            Require(Close(ReplayTruthPosition(script, entity, 400), 2, 0), "T01_x400", "t400 应回到 2");
            string? truthError = CompareAllFrames("T01", script);
            Require(truthError is null, "T01_truth", truthError ?? string.Empty);
            Require(ContinuityOracle.FindFirstDiscontinuity(script, entity, t => TruthOf(script).PositionAt(t, entity)) is null,
                "T01_continuity", "连续轨迹不得出现无豁免跳变");
            TruthFrame frame0 = TruthOf(script).FrameAt(0);
            Require(frame0.ZoneOf(firstObserver, entity) == Zone.Visible, "T01_obs0", "观察者0应 Visible");
            Require(frame0.ZoneOf(secondObserver, entity) == Zone.Hidden, "T01_obs1", "观察者1应 Hidden");
            Require(frame0.ChangesOf(firstObserver).Length == 1, "T01_change0", "首帧观察者0应一条净变化");
            Require(frame0.ChangesOf(secondObserver).Length == 1 &&
                frame0.ChangesOf(secondObserver).Span[0].Old == Zone.NotFound &&
                frame0.ChangesOf(secondObserver).Span[0].New == Zone.Hidden,
                "T01_change1", "首帧观察者1应产生一条 NotFound→Hidden 净变化");
        });

        RunCase("T02_ExplicitTeleportException", () =>
        {
            ReplayScript script = ReplayScenario.TeleportFixed(session);
            EntityHandle entity = new EntityHandle(session, 0, 1);
            Require(Close(TruthOf(script).PositionAt(99, entity), 1.495, 0), "T02_x99", "瞬移前应按速度到 1.495");
            Require(Close(TruthOf(script).PositionAt(100, entity), 20, 0), "T02_x100", "显式瞬移到 20");
            Require(Close(TruthOf(script).PositionAt(150, entity), 20, 0), "T02_x150", "瞬移后从新位置起算");
            Require(Close(TruthOf(script).PositionAt(200, entity), 20.5, 0), "T02_x200", "150ms 后 10m/s 应到 20.5");
            Require(Close(TruthOf(script).PositionAt(300, entity), 21.5, 0), "T02_x300", "300ms 应到 21.5");
            Require(ContinuityOracle.IsExplicitJump(script, entity, 100), "T02_jump", "100ms 应有显式跳变豁免");
            Require(!ContinuityOracle.IsExplicitJump(script, entity, 200), "T02_noJump", "200ms 不得豁免");
            Require(ContinuityOracle.FindFirstDiscontinuity(script, entity, t => TruthOf(script).PositionAt(t, entity)) is null,
                "T02_continuity", "含显式瞬移的轨迹应通过连续性审计");
            string? truthError = CompareAllFrames("T02", script);
            Require(truthError is null, "T02_truth", truthError ?? string.Empty);
        });

        RunCase("T03_DeathRespawnDistinctLifetime", () =>
        {
            ReplayScript script = ReplayScenario.RespawnFixed(session);
            EntityHandle oldHandle = new EntityHandle(session, 0, 1);
            EntityHandle newHandle = new EntityHandle(session, 0, 2);
            ObserverHandle firstObserver = new ObserverHandle(session, 0, 1);
            ObserverHandle secondObserver = new ObserverHandle(session, 1, 1);
            Require(!ReplayIdentity.IsSameLifetime(oldHandle, newHandle), "T03_lifetime", "同槽异代不得同生命期");
            Require(TruthOf(script).ZoneAt(99, firstObserver, oldHandle) != Zone.NotFound, "T03_beforeDeath", "死亡前应存活");
            Require(TruthOf(script).ZoneAt(100, firstObserver, oldHandle) == Zone.NotFound, "T03_dead", "死亡后旧柄 NotFound");
            Require(TruthOf(script).ZoneAt(119, secondObserver, newHandle) == Zone.NotFound, "T03_beforeSpawn", "出生前新柄 NotFound");
            Require(TruthOf(script).ZoneAt(120, secondObserver, newHandle) == Zone.Visible, "T03_spawn", "新柄应按新视域可见");
            Require(TruthOf(script).ZoneAt(120, firstObserver, oldHandle) == Zone.NotFound, "T03_oldStillDead", "旧柄不得复活");
            Position x200 = TruthOf(script).PositionAt(200, newHandle);
            Require(Close(x200, 20.2, 20), "T03_x200", $"160ms 起 5m/s 走 40ms 应到 (20.2, 0, 20)，实际 {x200}");
            string? truthError = CompareAllFrames("T03", script);
            Require(truthError is null, "T03_truth", truthError ?? string.Empty);
            Require(ContinuityOracle.FindFirstDiscontinuity(script, oldHandle, t => PositionIfAlive(script, oldHandle, t)) is null,
                "T03_continuityOld", "旧生命期连续段不得跳变");
            Require(ContinuityOracle.FindFirstDiscontinuity(script, newHandle, t => PositionIfAlive(script, newHandle, t)) is null,
                "T03_continuityNew", "新生命期连续段不得跳变");
        });

        RunCase("T04_NegativeCoordinatesAndDualObservers", () =>
        {
            ReplayScriptBuilder builder = new ReplayScriptBuilder(new WorldSession(9, 3), 1000, 8, 100);
            EntityHandle entity = new EntityHandle(new WorldSession(9, 3), 0, 1);
            EntityHandle secondEntity = new EntityHandle(new WorldSession(9, 3), 1, 1);
            ObserverHandle firstObserver = new ObserverHandle(new WorldSession(9, 3), 0, 1);
            ObserverHandle secondObserver = new ObserverHandle(new WorldSession(9, 3), 1, 1);
            ShapeConfig box = new ShapeConfig(ShapeKind.Box, default, new Position(2, 1, 2), 0, 0);
            ViewSpec viewNear = new ViewSpec(new ViewRect(-16, -12, -8, -4), new ViewRect(-20, -16, -4, 0));
            ViewSpec viewFar = new ViewSpec(new ViewRect(8, 8, 16, 16), new ViewRect(4, 4, 20, 20));
            builder.AddEntity(entity, 1, new Position(-12, 0, -9), box);
            builder.AddEntity(secondEntity, 2, new Position(0, 0, 0), box);
            builder.AddObserver(firstObserver, viewNear);
            builder.AddObserver(secondObserver, viewFar);
            builder.AddMotion(0, entity, new Position(-4, 0, -9), 60, 1000);
            builder.AddObserverUpdate(50, secondObserver, viewNear);
            ReplayScript script = builder.Build(3141592653589793L);
            ReplayTruth truth = TruthOf(script);

            TruthEntityFrame initial = truth.FrameAt(0).Entities[0];
            Require(initial.Cells.Length == 2, "T04_cells", "负坐标盒应占两格");
            HashSet<string> expectedCells = new HashSet<string> { "-2:-2", "-2:-1" };
            for (int index = 0; index < initial.Cells.Length; index++)
            {
                Require(expectedCells.Remove(initial.Cells.Span[index].X + ":" + initial.Cells.Span[index].Z),
                    "T04_cellSet", "负坐标格映射不符");
            }
            Require(expectedCells.Count == 0, "T04_cellSet", "负坐标格映射有遗漏");
            Require(truth.ZoneAt(0, firstObserver, entity) == Zone.Visible, "T04_obs0", "近观察者应 Visible");
            Require(truth.ZoneAt(49, secondObserver, entity) == Zone.Hidden, "T04_obs1Before", "远观察者更新前应 Hidden");
            Require(truth.ZoneAt(50, secondObserver, entity) == Zone.Visible, "T04_obs1After", "远观察者更新后应 Visible");
            Require(truth.ZoneAt(49, firstObserver, secondEntity) == truth.ZoneAt(50, firstObserver, secondEntity) &&
                truth.ZoneAt(49, firstObserver, entity) == truth.ZoneAt(50, firstObserver, entity) &&
                ViewOf(truth.FrameAt(49), secondObserver) != ViewOf(truth.FrameAt(50), secondObserver),
                "T04_independence", "观察者1更新不得改变观察者0的视域与区带");
            string? truthError = CompareAllFrames("T04", script);
            Require(truthError is null, "T04_truth", truthError ?? string.Empty);
            Require(ContinuityOracle.FindFirstDiscontinuity(script, entity, t => TruthOf(script).PositionAt(t, entity)) is null,
                "T04_continuity", "负坐标连续运动不得跳变");
        });

        RunCase("T05_GeneratedSameTickAndFrameKinds", () =>
        {
            long[] seeds = { 0, 4294967297L };
            foreach (long seed in seeds)
            {
                ReplayScript script = ReplayScenario.Generated(seed, session);
                Require(script.FrameKind(0) == ReplayFrameKind.First, "T05_first", "首帧类别");
                Require(script.FrameKind(ReplayScenario.GeneratedRenewalTick) == ReplayFrameKind.ConcentratedRenewal,
                    "T05_renewalKind", "集中续签帧类别");
                Require(script.FrameKind(ReplayScenario.GeneratedExpiryTick) == ReplayFrameKind.SameTickExpiry,
                    "T05_expiryKind", "真实同刻到期帧类别");
                for (int tick = 1; tick < script.FrameCount; tick++)
                {
                    if (tick != ReplayScenario.GeneratedRenewalTick && tick != ReplayScenario.GeneratedExpiryTick)
                    {
                        Require(script.FrameKind(tick) == ReplayFrameKind.Normal, "T05_normalKind", "其余帧应为普通帧");
                    }
                }

                int renewalMotions = 0;
                ReadOnlySpan<ReplayEvent> renewalEvents = script.EventsAt(ReplayScenario.GeneratedRenewalTick);
                for (int index = 0; index < renewalEvents.Length; index++)
                {
                    if (renewalEvents[index].Kind == ReplayEventKind.Motion)
                    {
                        renewalMotions++;
                    }
                    Require(renewalEvents[index].Sequence == index, "T05_sequence", "同刻事件顺序应从 0 连续递增");
                }
                Require(renewalMotions >= 2, "T05_renewalCount", "集中续签帧应至少两个同刻运动");

                Dictionary<EntityHandle, long> activeExpiry = new Dictionary<EntityHandle, long>();
                HashSet<EntityHandle> motionAtExpiryTick = new HashSet<EntityHandle>();
                ReadOnlySpan<ReplayEvent> allEvents = script.Events.Span;
                long lastTick = -1;
                for (int index = 0; index < allEvents.Length; index++)
                {
                    ReplayEvent value = allEvents[index];
                    Require(value.Tick >= lastTick, "T05_order", "事件时刻必须非递减");
                    lastTick = value.Tick;
                    if (value.Kind == ReplayEventKind.Motion)
                    {
                        if (value.Tick == ReplayScenario.GeneratedExpiryTick)
                        {
                            motionAtExpiryTick.Add(value.Entity);
                        }
                        else if (value.Tick < ReplayScenario.GeneratedExpiryTick)
                        {
                            activeExpiry[value.Entity] = value.ValidUntilTick;
                        }
                    }
                    else if (value.Kind == ReplayEventKind.Death)
                    {
                        activeExpiry.Remove(value.Entity);
                    }
                }
                int realExpiries = 0;
                foreach (KeyValuePair<EntityHandle, long> pair in activeExpiry)
                {
                    if (pair.Value == ReplayScenario.GeneratedExpiryTick && !motionAtExpiryTick.Contains(pair.Key))
                    {
                        realExpiries++;
                    }
                }
                Require(realExpiries >= 2, "T05_expiryCount", "真实同刻到期应至少两个未续签计划");
                Require(script.InitialObservers.Length == 2, "T05_dualObservers", "应有两个独立观察者");
                ReplayTruth truth = TruthOf(script);
                EntityHandle entityOne = new EntityHandle(session, 1, 1);
                EntityHandle entityTwo = new EntityHandle(session, 2, 1);
                Require(ClosePosition(truth.PositionAt(160, entityOne), truth.PositionAt(175, entityOne)),
                    "T05_freeze", "同刻到期后未续签计划位置应冻结");
                Require(ClosePosition(truth.PositionAt(160, entityTwo), truth.PositionAt(175, entityTwo)),
                    "T05_freeze2", "第二实体到期后位置应冻结");
                string? truthError = CompareAllFrames("T05_" + seed, script);
                Require(truthError is null, "T05_truth", truthError ?? string.Empty);
            }
        });
    }

    /// <summary>设计分册 26 的可验收反例与比较器自身负控。</summary>
    private static void RunNegativeControls()
    {
        RunCase("N01_ResetToSpawnCaught", () =>
        {
            ReplayScript script = ReplayScenario.M01Fixed(session);
            EntityHandle entity = new EntityHandle(session, 0, 1);
            Func<long, Position> bad = t =>
            {
                if (t == 200)
                {
                    return new Position(1, 0, 0);
                }
                return TruthOf(script).PositionAt(t, entity);
            };
            string? violation = ContinuityOracle.FindFirstDiscontinuity(script, entity, bad);
            Require(violation is not null && violation.Contains("tick 200", StringComparison.Ordinal),
                "N01", "负控：第二条指令起点写回出生点必须被连续性审计判红");
        });

        RunCase("N02_ExtraDrawOrMutatedEventCaught", () =>
        {
            ReplayScript baseline = NewGeneratedLikeBuilder().Build(1);
            ReplayScriptBuilder builder = NewGeneratedLikeBuilder();
            builder.AddMotion(0, new EntityHandle(session, 0, 1), new Position(33, 0, -7), 5, 160);
            ReplayScript mutated = builder.Build(1);
            Require(baseline.Digest != mutated.Digest, "N02_productDigest", "负控：事件走偏必须改变产品摘要");
            Require(IndependentTruth.Fingerprint(baseline) != IndependentTruth.Fingerprint(mutated),
                "N02_independentFingerprint", "负控：事件走偏必须改变独立流指纹");
            Require(ReplayScenario.Generated(1, session).Digest != ReplayScenario.Generated(4294967297L, session).Digest,
                "N02_seedDigest", "负控：不同高 32 位种子必须有不同摘要");
        });

        RunCase("N03_RespawnGenerationConfusionCaught", () =>
        {
            ReplayScript script = ReplayScenario.RespawnFixed(session);
            EntityHandle oldHandle = new EntityHandle(session, 0, 1);
            EntityHandle newHandle = new EntityHandle(session, 0, 2);
            ObserverHandle observer = new ObserverHandle(session, 1, 1);
            Require(!ReplayIdentity.IsSameLifetime(oldHandle, newHandle), "N03_identity", "负控：旧新世代不得混同");
            Require(TruthOf(script).ZoneAt(120, observer, oldHandle) == Zone.NotFound &&
                TruthOf(script).ZoneAt(120, observer, newHandle) == Zone.Visible,
                "N03_zone", "负控：旧柄 NotFound 与新柄 Visible 必须可区分");
        });

        RunCase("N04_TruthComparatorDetectsCorruption", () =>
        {
            ReplayScript script = ReplayScenario.M01Fixed(session);
            EntityHandle handle = new EntityHandle(session, 0, 1);
            EntityTruth expected = new IndependentTruth(script).FrameAt(200).Entities[handle];
            TruthFrame productFrame = TruthOf(script).FrameAt(200);
            bool found = productFrame.TryGetEntity(handle, out TruthEntityFrame actual);
            Require(found, "N04_actual", "产品真值帧缺少待比较实体");
            if (!found)
            {
                return;
            }
            string? normalError = CompareEntity("N04_normal", expected, actual);
            Require(normalError is null, "N04_normal", normalError ?? "正常比对路径不应报错");
            EntityTruth corrupted = new EntityTruth(
                handle,
                expected.Alive,
                new Position(expected.Position.X + 0.5, expected.Position.Y, expected.Position.Z),
                expected.Cells);
            string? error = CompareEntity("N04_corrupt", corrupted, actual);
            Require(error is not null && error.Contains("坐标", StringComparison.Ordinal),
                "N04", "负控：坐标篡改经正常路径 CompareEntity 必须判红");
            Console.WriteLine("FAULT_CONTROL N04 comparator=CompareEntity normal=PASS corruptedPosition=FAIL");
        });

        RunCase("N05_ProductNegativeSeedEntryControl", () =>
        {
            ReplayScript valid = NewGeneratedLikeBuilder().Build(0);
            Require(valid.Seed == 0 && valid.InitialEntities.Length == 2 && valid.FrameCount == 240,
                "N05_positive", "同一有效构建器使用合法种子 0 应成功构建");
            ExpectArgumentOutOfRangeWithParam("N05_negative", "seed",
                () => NewGeneratedLikeBuilder().Build(-1));
            Console.WriteLine("FAULT_CONTROL N05 entry=ReplayScriptBuilder.Build populated=true negativeSeed=-1 rejected=seed validSeed=0=PASS");
        });

        RunCase("N06_32BitTruncationWouldBeCaught", () =>
        {
            ReplayScript one = ReplayScenario.Generated(1, session);
            ReplayScript plus32 = ReplayScenario.Generated(4294967297L, session);
            Require((1L & 0xFFFFFFFFL) == (4294967297L & 0xFFFFFFFFL),
                "N06_maskCollision", "模拟 32 位截断时两种子应折叠为同一低 32 位");
            Require(IndependentTruth.Fingerprint(one) != IndependentTruth.Fingerprint(plus32),
                "N06_full", "完整 64 位种子应区分 1 与 2^32+1");
            Require(one.Digest != plus32.Digest, "N06_productDigest", "产品摘要应区分 1 与 2^32+1");
        });
    }

    /// <summary>独立构造 footprint 摘要、真值敏感性与未来探针隔离用例。</summary>
    private static void RunFootprintDigestCases()
    {
        RunCase("FP01_FootprintClassificationSensitivity", () =>
        {
            EntityHandle entity = new EntityHandle(session, 0, 1);
            ObserverHandle observer = new ObserverHandle(session, 0, 1);
            ViewRect visibleRect = new ViewRect(0, 0, 4, 4);
            ViewRect preloadRect = new ViewRect(-8, -8, 16, 16);
            CellSetFootprint inside = new CellSetFootprint(7, 8, new GridCell(0, 0));
            CellSetFootprint outside = new CellSetFootprint(7, 8);
            CellSetFootprint equivalent = new CellSetFootprint(7, 8, new GridCell(0, 0));
            CellSetFootprint extraUnoccupied = new CellSetFootprint(7, 8, new GridCell(0, 0), new GridCell(5, 5));
            ViewSpec viewInside = new ViewSpec(visibleRect, preloadRect, inside, null);
            ViewSpec viewOutside = new ViewSpec(visibleRect, preloadRect, outside, null);
            ViewSpec viewEquivalent = new ViewSpec(visibleRect, preloadRect, equivalent, null);
            ViewSpec viewExtra = new ViewSpec(visibleRect, preloadRect, extraUnoccupied, null);
            Require(viewInside.Visible == viewOutside.Visible && viewInside.Preload == viewOutside.Preload &&
                viewInside.VisibleFootprint!.Version == viewOutside.VisibleFootprint!.Version,
                "FP01_sameEnvelope", "两个 footprint 必须同矩形且同 Version");
            ReplayScript scriptInside = NewFootprintBuilder(viewInside).Build(11);
            ReplayScript scriptOutside = NewFootprintBuilder(viewOutside).Build(11);
            ReplayScript scriptEquivalent = NewFootprintBuilder(viewEquivalent).Build(11);
            ReplayScript scriptExtra = NewFootprintBuilder(viewExtra).Build(11);
            IndependentTruth truthInside = new IndependentTruth(scriptInside);
            IndependentTruth truthOutside = new IndependentTruth(scriptOutside);
            Require(truthInside.FrameAt(0).Entities[entity].Cells.SetEquals(new HashSet<GridCell> { new GridCell(0, 0) }),
                "FP01_occupied", "夹具实体应只占用格 0:0");
            Require(IndependentTruth.Classify(truthInside.FrameAt(0).Entities[entity].Cells, viewInside, scriptInside.CellSize) == Zone.Visible &&
                IndependentTruth.Classify(truthOutside.FrameAt(0).Entities[entity].Cells, viewOutside, scriptOutside.CellSize) == Zone.Preload,
                "FP01_independentZone", "独立真值应仅按实际占用格分类得到 Visible 与 Preload");
            ReplayTruth productInside = new ReplayTruth(scriptInside);
            ReplayTruth productOutside = new ReplayTruth(scriptOutside);
            Require(productInside.ZoneAt(0, observer, entity) == Zone.Visible &&
                productOutside.ZoneAt(0, observer, entity) == Zone.Preload,
                "FP01_productZone", "产品真值区带应与独立分类一致");
            string? errorInside = CompareAllFrames("FP01_inside", scriptInside);
            Require(errorInside is null, "FP01_truthInside", errorInside ?? string.Empty);
            string? errorOutside = CompareAllFrames("FP01_outside", scriptOutside);
            Require(errorOutside is null, "FP01_truthOutside", errorOutside ?? string.Empty);
            Require(scriptInside.Digest != scriptOutside.Digest, "FP01_scriptDigest",
                "占用格分类变化必须改变脚本摘要");
            Require(scriptInside.FrameDigest(0) != scriptOutside.FrameDigest(0), "FP01_frameDigest",
                "占用格分类变化必须改变帧输入摘要");
            Require(productInside.FrameDigest(0) != productOutside.FrameDigest(0), "FP01_truthFrameDigest",
                "占用格分类变化必须改变真值帧摘要");
            Require(scriptInside.Digest == scriptEquivalent.Digest && SameFrameInputDigests(scriptInside, scriptEquivalent),
                "FP01_equivalentDigest", "等价 footprint 实例必须保持脚本与全部帧输入摘要");
            Require(productInside.FrameDigest(0) == new ReplayTruth(scriptEquivalent).FrameDigest(0),
                "FP01_equivalentTruthDigest", "等价 footprint 实例必须保持真值帧摘要");
            Require(scriptInside.Digest == scriptExtra.Digest && SameFrameInputDigests(scriptInside, scriptExtra),
                "FP01_unoccupiedDigest", "仅未占用格分类差异不得改变脚本或帧输入摘要");
        });

        RunCase("FP02_FootprintVersionOnly", () =>
        {
            EntityHandle entity = new EntityHandle(session, 0, 1);
            ObserverHandle observer = new ObserverHandle(session, 0, 1);
            ViewRect visibleRect = new ViewRect(0, 0, 4, 4);
            ViewRect preloadRect = new ViewRect(-8, -8, 16, 16);
            CellSetFootprint version7 = new CellSetFootprint(7, 8, new GridCell(0, 0));
            CellSetFootprint version8 = new CellSetFootprint(8, 8, new GridCell(0, 0));
            ViewSpec view7 = new ViewSpec(visibleRect, preloadRect, version7, null);
            ViewSpec view8 = new ViewSpec(visibleRect, preloadRect, version8, null);
            ReplayScript script7 = NewFootprintBuilder(view7).Build(11);
            ReplayScript script8 = NewFootprintBuilder(view8).Build(11);
            Require(IndependentTruth.Classify(new HashSet<GridCell> { new GridCell(0, 0) }, view7, script7.CellSize) == Zone.Visible &&
                IndependentTruth.Classify(new HashSet<GridCell> { new GridCell(0, 0) }, view8, script8.CellSize) == Zone.Visible,
                "FP02_independentZone", "仅 Version 变化时独立真值区带保持不变");
            ReplayTruth product7 = new ReplayTruth(script7);
            ReplayTruth product8 = new ReplayTruth(script8);
            Require(product7.ZoneAt(0, observer, entity) == Zone.Visible && product8.ZoneAt(0, observer, entity) == Zone.Visible,
                "FP02_productZone", "仅 Version 变化时产品真值区带保持不变");
            string? error7 = CompareAllFrames("FP02_v7", script7);
            Require(error7 is null, "FP02_truth7", error7 ?? string.Empty);
            string? error8 = CompareAllFrames("FP02_v8", script8);
            Require(error8 is null, "FP02_truth8", error8 ?? string.Empty);
            Require(script7.Digest != script8.Digest, "FP02_scriptDigest", "仅 Version 变化必须改变脚本摘要");
            Require(script7.FrameDigest(0) != script8.FrameDigest(0), "FP02_frameDigest", "仅 Version 变化必须改变帧输入摘要");
            Require(product7.FrameDigest(0) != product8.FrameDigest(0), "FP02_truthFrameDigest",
                "仅 Version 变化必须改变真值帧摘要");
        });

        RunCase("FP03_FootprintObserverUpdate", () =>
        {
            EntityHandle entity = new EntityHandle(session, 0, 1);
            ObserverHandle observer = new ObserverHandle(session, 0, 1);
            ViewRect visibleRect = new ViewRect(0, 0, 4, 4);
            ViewRect preloadRect = new ViewRect(-8, -8, 16, 16);
            ViewSpec initialView = new ViewSpec(visibleRect, preloadRect);
            ViewSpec updateInside = new ViewSpec(visibleRect, preloadRect, new CellSetFootprint(7, 8, new GridCell(0, 0)), null);
            ViewSpec updateOutside = new ViewSpec(visibleRect, preloadRect, new CellSetFootprint(7, 8), null);
            ViewSpec updateVersion8 = new ViewSpec(visibleRect, preloadRect, new CellSetFootprint(8, 8, new GridCell(0, 0)), null);
            ReplayScriptBuilder builderInside = NewFootprintBuilder(initialView);
            builderInside.AddObserverUpdate(2, observer, updateInside);
            ReplayScript scriptInside = builderInside.Build(11);
            ReplayScriptBuilder builderOutside = NewFootprintBuilder(initialView);
            builderOutside.AddObserverUpdate(2, observer, updateOutside);
            ReplayScript scriptOutside = builderOutside.Build(11);
            ReplayScriptBuilder builderVersion8 = NewFootprintBuilder(initialView);
            builderVersion8.AddObserverUpdate(2, observer, updateVersion8);
            ReplayScript scriptVersion8 = builderVersion8.Build(11);
            ReplayTruth productInside = new ReplayTruth(scriptInside);
            ReplayTruth productOutside = new ReplayTruth(scriptOutside);
            ReplayTruth productVersion8 = new ReplayTruth(scriptVersion8);
            Require(productInside.ZoneAt(0, observer, entity) == Zone.Visible &&
                productInside.ZoneAt(1, observer, entity) == Zone.Visible &&
                productInside.ZoneAt(2, observer, entity) == Zone.Visible &&
                productOutside.ZoneAt(0, observer, entity) == Zone.Visible &&
                productOutside.ZoneAt(1, observer, entity) == Zone.Visible &&
                productOutside.ZoneAt(2, observer, entity) == Zone.Preload &&
                productVersion8.ZoneAt(2, observer, entity) == Zone.Visible,
                "FP03_zones", "更新前两臂应同区带，更新帧应仅因占用格分类变化分化");
            string? errorInside = CompareAllFrames("FP03_inside", scriptInside);
            Require(errorInside is null, "FP03_truthInside", errorInside ?? string.Empty);
            string? errorOutside = CompareAllFrames("FP03_outside", scriptOutside);
            Require(errorOutside is null, "FP03_truthOutside", errorOutside ?? string.Empty);
            string? errorVersion8 = CompareAllFrames("FP03_version8", scriptVersion8);
            Require(errorVersion8 is null, "FP03_truthVersion8", errorVersion8 ?? string.Empty);
            Require(scriptInside.Digest != scriptOutside.Digest && scriptInside.Digest != scriptVersion8.Digest,
                "FP03_scriptDigest", "更新事件 footprint 分类或 Version 变化必须改变脚本摘要");
            Require(scriptInside.FrameDigest(0) == scriptOutside.FrameDigest(0) &&
                scriptInside.FrameDigest(1) == scriptOutside.FrameDigest(1) &&
                scriptInside.FrameDigest(2) != scriptOutside.FrameDigest(2),
                "FP03_updateFrameDigest", "占用格分类变化应仅定位到更新帧输入摘要");
            Require(scriptInside.FrameDigest(0) == scriptVersion8.FrameDigest(0) &&
                scriptInside.FrameDigest(1) == scriptVersion8.FrameDigest(1) &&
                scriptInside.FrameDigest(2) != scriptVersion8.FrameDigest(2),
                "FP03_updateVersionDigest", "更新事件仅 Version 变化应仅定位到更新帧输入摘要");
            Require(productInside.FrameDigest(2) != productOutside.FrameDigest(2) &&
                productInside.FrameDigest(2) != productVersion8.FrameDigest(2),
                "FP03_truthFrameDigest", "更新帧真值摘要必须绑定 footprint 内容与 Version");
        });

        RunCase("FP04_FootprintRepeatDeterminism", () =>
        {
            ViewRect visibleRect = new ViewRect(0, 0, 4, 4);
            ViewRect preloadRect = new ViewRect(-8, -8, 16, 16);
            ViewSpec initialA = new ViewSpec(visibleRect, preloadRect, new CellSetFootprint(7, 8, new GridCell(0, 0)), null);
            ViewSpec initialB = new ViewSpec(visibleRect, preloadRect, new CellSetFootprint(7, 8, new GridCell(0, 0)), null);
            ReplayScript scriptA = NewFootprintBuilder(initialA).Build(11);
            ReplayScript scriptB = NewFootprintBuilder(initialB).Build(11);
            Require(scriptA.Digest == scriptB.Digest && SameFrameInputDigests(scriptA, scriptB),
                "FP04_initialInputDigest", "重复构造初始 footprint 必须得到相同脚本与全部帧输入摘要");
            Require(SameTruthFrameDigests(scriptA, scriptB), "FP04_initialTruthDigest",
                "重复构造初始 footprint 必须得到相同全部真值帧摘要");
            ObserverHandle observer = new ObserverHandle(session, 0, 1);
            ViewSpec initialView = new ViewSpec(visibleRect, preloadRect);
            ReplayScriptBuilder builderA = NewFootprintBuilder(initialView);
            builderA.AddObserverUpdate(2, observer, new ViewSpec(visibleRect, preloadRect, new CellSetFootprint(7, 8, new GridCell(0, 0)), null));
            ReplayScript updateA = builderA.Build(11);
            ReplayScriptBuilder builderB = NewFootprintBuilder(initialView);
            builderB.AddObserverUpdate(2, observer, new ViewSpec(visibleRect, preloadRect, new CellSetFootprint(7, 8, new GridCell(0, 0)), null));
            ReplayScript updateB = builderB.Build(11);
            Require(updateA.Digest == updateB.Digest && SameFrameInputDigests(updateA, updateB),
                "FP04_updateInputDigest", "重复构造更新 footprint 必须得到相同脚本与全部帧输入摘要");
            Require(SameTruthFrameDigests(updateA, updateB), "FP04_updateTruthDigest",
                "重复构造更新 footprint 必须得到相同全部真值帧摘要");
        });

        RunCase("FP05_FutureTrajectoryProbeIsolation", () =>
        {
            EntityHandle entity = new EntityHandle(session, 0, 1);
            ObserverHandle observer = new ObserverHandle(session, 0, 1);
            ViewRect visibleRect = new ViewRect(0, 0, 4, 4);
            ViewRect preloadRect = new ViewRect(-8, -8, 16, 16);
            ViewSpec view = new ViewSpec(visibleRect, preloadRect, new CellSetFootprint(7, 8, new GridCell(0, 0)), null);
            ReplayScript prefix = NewFootprintBuilder(view).Build(11);
            ReplayScriptBuilder futureBuilder = NewFootprintBuilder(view);
            futureBuilder.AddTeleport(4, entity, new Position(41, 0, 41));
            ReplayScript future = futureBuilder.Build(11);
            IndependentTruth prefixTruth = new IndependentTruth(prefix);
            IndependentTruth futureTruth = new IndependentTruth(future);
            bool prefixHasFutureCell = prefixTruth.FrameAt(7).Entities[entity].Cells.Contains(new GridCell(5, 5));
            bool futureHasFutureCell = futureTruth.FrameAt(7).Entities[entity].Cells.Contains(new GridCell(5, 5));
            Require(!prefixHasFutureCell && futureHasFutureCell, "FP05_fixture",
                "分叉脚本必须只在未来帧新增占用格 5:5");
            bool sameTruthPrefix = true;
            for (long tick = 0; tick < 4; tick++)
            {
                EntityTruth prefixEntity = prefixTruth.FrameAt(tick).Entities[entity];
                EntityTruth futureEntity = futureTruth.FrameAt(tick).Entities[entity];
                if (!prefixEntity.Alive || !futureEntity.Alive ||
                    prefixEntity.Position != futureEntity.Position ||
                    !prefixEntity.Cells.SetEquals(futureEntity.Cells) ||
                    prefixTruth.FrameAt(tick).Views[observer] != futureTruth.FrameAt(tick).Views[observer])
                {
                    sameTruthPrefix = false;
                }
            }
            Require(sameTruthPrefix, "FP05_fixturePrefix", "分叉前四帧独立真值输入必须相同");
            string? prefixTruthError = CompareAllFrames("FP05_prefix", prefix);
            Require(prefixTruthError is null, "FP05_prefixTruth", prefixTruthError ?? string.Empty);
            string? futureTruthError = CompareAllFrames("FP05_future", future);
            Require(futureTruthError is null, "FP05_futureTruth", futureTruthError ?? string.Empty);
            bool prefixInputDigestSame = true;
            long firstDifference = -1;
            for (long tick = 0; tick < 4; tick++)
            {
                if (prefix.FrameDigest(tick) != future.FrameDigest(tick))
                {
                    prefixInputDigestSame = false;
                    if (firstDifference < 0)
                    {
                        firstDifference = tick;
                    }
                }
            }
            Console.WriteLine($"FP05_FRAME_DIGEST prefix0={prefix.FrameDigest(0)} future0={future.FrameDigest(0)} prefix4={prefix.FrameDigest(4)} future4={future.FrameDigest(4)} firstDiff={firstDifference}");
            Require(prefixInputDigestSame, "FP05_prefixInputDigest",
                $"分叉前帧输入摘要应保持一致，实际首个差异 tick={firstDifference}");
            Require(prefix.FrameDigest(4) != future.FrameDigest(4), "FP05_divergentDigest",
                "分叉帧输入摘要应不同");
        });
    }

    /// <summary>构造带单一盒体实体与观察者的 8 帧 footprint 摘要测试构建器。</summary>
    private static ReplayScriptBuilder NewFootprintBuilder(ViewSpec initialView)
    {
        ReplayScriptBuilder builder = new ReplayScriptBuilder(session, 1000, 8, 8);
        EntityHandle entity = new EntityHandle(session, 0, 1);
        ObserverHandle observer = new ObserverHandle(session, 0, 1);
        ShapeConfig box = new ShapeConfig(ShapeKind.Box, default, new Position(1, 1, 1), 0, 0);
        builder.AddEntity(entity, 1, new Position(1, 0, 1), box);
        builder.AddObserver(observer, initialView);
        return builder;
    }

    /// <summary>核对两个脚本全部帧输入摘要是否一致。</summary>
    private static bool SameFrameInputDigests(ReplayScript first, ReplayScript second)
    {
        if (first.FrameCount != second.FrameCount)
        {
            return false;
        }
        for (long tick = 0; tick < first.FrameCount; tick++)
        {
            if (first.FrameDigest(tick) != second.FrameDigest(tick))
            {
                return false;
            }
        }
        return true;
    }

    /// <summary>核对两个脚本全部产品真值帧摘要是否一致。</summary>
    private static bool SameTruthFrameDigests(ReplayScript first, ReplayScript second)
    {
        if (first.FrameCount != second.FrameCount)
        {
            return false;
        }
        ReplayTruth firstTruth = new ReplayTruth(first);
        ReplayTruth secondTruth = new ReplayTruth(second);
        for (long tick = 0; tick < first.FrameCount; tick++)
        {
            if (firstTruth.FrameDigest(tick) != secondTruth.FrameDigest(tick))
            {
                return false;
            }
        }
        return true;
    }

    /// <summary>固定版本与固定占用格分类集合的独立 footprint，仅用于摘要与真值核对。</summary>
    private sealed class CellSetFootprint : IViewFootprint
    {
        private readonly long version;
        private readonly double cellSize;
        private readonly HashSet<GridCell> insideCells;

        /// <summary>以版本、格宽与分类为 Inside 的格构造测试 footprint。</summary>
        public CellSetFootprint(long version, double cellSize, params GridCell[] cells)
        {
            this.version = version;
            this.cellSize = cellSize;
            insideCells = new HashSet<GridCell>(cells);
        }

        /// <summary>视域版本号。</summary>
        public long Version => version;

        /// <summary>按闭合格边界匹配格坐标并返回固定分类。</summary>
        public RegionCellRelation ClassifyCell(ViewRect cell)
        {
            int x = (int)Math.Floor(cell.MinX / cellSize);
            int z = (int)Math.Floor(cell.MinZ / cellSize);
            bool aligned = cell.MinX == x * cellSize && cell.MinZ == z * cellSize &&
                cell.MaxX == (x + 1) * cellSize && cell.MaxZ == (z + 1) * cellSize;
            return aligned && insideCells.Contains(new GridCell(x, z))
                ? RegionCellRelation.Inside
                : RegionCellRelation.Outside;
        }
    }

    /// <summary>构造不含额外实体的最小合法构建器，供拒绝用例复用。</summary>
    private static ReplayScriptBuilder NewMinimalBuilder()
    {
        return new ReplayScriptBuilder(session, 1000, 8, 20);
    }

    /// <summary>构造头部一致、仅事件可单独扰动的最小双实体回放构建器。</summary>
    private static ReplayScriptBuilder NewGeneratedLikeBuilder()
    {
        ReplayScriptBuilder builder = new ReplayScriptBuilder(session, 1000, 8, 240);
        ShapeConfig box = new ShapeConfig(ShapeKind.Box, default, new Position(1, 1, 1), 0, 0);
        builder.AddEntity(new EntityHandle(session, 0, 1), 1, new Position(1, 0, 0), box);
        builder.AddEntity(new EntityHandle(session, 1, 1), 2, new Position(-3, 0, 2), box);
        builder.AddObserver(
            new ObserverHandle(session, 0, 1),
            new ViewSpec(new ViewRect(-2, -2, 4, 4), new ViewRect(-4, -4, 8, 8)));
        builder.AddMotion(0, new EntityHandle(session, 0, 1), new Position(9, 0, 0), 5, 160);
        builder.AddMotion(0, new EntityHandle(session, 1, 1), new Position(-9, 0, 2), 5, 160);
        builder.AddMotion(80, new EntityHandle(session, 0, 1), new Position(12, 0, 0), 6, 160);
        builder.AddMotion(80, new EntityHandle(session, 1, 1), new Position(-12, 0, 2), 6, 160);
        builder.MarkConcentratedRenewal(80);
        builder.MarkSameTickExpiry(160);
        return builder;
    }

    /// <summary>核对单个非负种子的生成回放一致性、事件结构、真值与连续性。</summary>
    private static void CheckSeedConsistency(long seed)
    {
        ReplayScript first = ReplayScenario.Generated(seed, session);
        ReplayScript second = ReplayScenario.Generated(seed, session);
        Require(first.Digest == second.Digest, "S02_productDigest", "同种子产品摘要必须一致");
        Require(first.Seed == seed && second.Seed == seed, "S02_seed", "脚本必须保存完整种子");
        Require(IndependentTruth.Fingerprint(first) == IndependentTruth.Fingerprint(second),
            "S02_independentFingerprint", "同种子独立流指纹必须一致");
        Require(SameHeaderAndEvents(first, second), "S02_structure", "同种子事件、初始身份与视域必须逐字段一致");
        for (int tick = 0; tick < first.FrameCount; tick++)
        {
            Require(first.FrameDigest(tick) == second.FrameDigest(tick), "S02_frameDigest", "每帧输入摘要必须一致");
            Require(first.FrameKind(tick) == second.FrameKind(tick), "S02_frameKind", "每帧类别必须一致");
        }

        ReplayTruth truthFirst = TruthOf(first);
        ReplayTruth truthSecond = TruthOf(second);
        for (int tick = 0; tick < first.FrameCount; tick++)
        {
            Require(truthFirst.FrameDigest(tick) == truthSecond.FrameDigest(tick),
                "S02_truthDigest", "同种子独立真值帧摘要必须一致");
        }

        string? truthError = CompareTruth("S02_independentTruth", first, new IndependentTruth(first), truthFirst);
        Require(truthError is null, "S02_truth", truthError ?? string.Empty);

        HashSet<EntityHandle> handles = new HashSet<EntityHandle>();
        ReadOnlySpan<ReplayEntitySeed> initial = first.InitialEntities.Span;
        for (int index = 0; index < initial.Length; index++)
        {
            handles.Add(initial[index].Handle);
        }
        ReadOnlySpan<ReplayEvent> events = first.Events.Span;
        for (int index = 0; index < events.Length; index++)
        {
            if (events[index].Kind == ReplayEventKind.Spawn)
            {
                handles.Add(events[index].Entity);
            }
        }
        foreach (EntityHandle handle in handles)
        {
            string? discontinuity = ContinuityOracle.FindFirstDiscontinuity(
                first, handle, t => PositionIfAlive(first, handle, t));
            Require(discontinuity is null, "S02_continuity", handle + ": " + (discontinuity ?? string.Empty));
        }

        observedDigests.Add(seed, first.Digest);
        observedFingerprints.Add(seed, IndependentTruth.Fingerprint(first));
        Console.WriteLine($"SEED seed={seed} digest={first.Digest} fingerprint={IndependentTruth.Fingerprint(first)} frames={first.FrameCount} events={first.Events.Length}");
    }

    /// <summary>逐字段比较两个同种子脚本的头部、初始集合与全部事件。</summary>
    private static bool SameHeaderAndEvents(ReplayScript first, ReplayScript second)
    {
        if (first.Seed != second.Seed || first.Owner != second.Owner ||
            first.TicksPerSecond != second.TicksPerSecond || first.CellSize != second.CellSize ||
            first.FrameCount != second.FrameCount ||
            first.InitialEntities.Length != second.InitialEntities.Length ||
            first.InitialObservers.Length != second.InitialObservers.Length ||
            first.Events.Length != second.Events.Length)
        {
            return false;
        }
        ReadOnlySpan<ReplayEntitySeed> firstEntities = first.InitialEntities.Span;
        ReadOnlySpan<ReplayEntitySeed> secondEntities = second.InitialEntities.Span;
        for (int index = 0; index < firstEntities.Length; index++)
        {
            if (firstEntities[index] != secondEntities[index])
            {
                return false;
            }
        }
        ReadOnlySpan<ReplayObserverSeed> firstObservers = first.InitialObservers.Span;
        ReadOnlySpan<ReplayObserverSeed> secondObservers = second.InitialObservers.Span;
        for (int index = 0; index < firstObservers.Length; index++)
        {
            if (firstObservers[index] != secondObservers[index])
            {
                return false;
            }
        }
        ReadOnlySpan<ReplayEvent> firstEvents = first.Events.Span;
        ReadOnlySpan<ReplayEvent> secondEvents = second.Events.Span;
        for (int index = 0; index < firstEvents.Length; index++)
        {
            if (firstEvents[index] != secondEvents[index])
            {
                return false;
            }
        }
        return true;
    }

    /// <summary>逐帧对照独立真值与产品真值，返回首个差异。</summary>
    private static string? CompareAllFrames(string name, ReplayScript script)
    {
        return CompareTruth(name, script, new IndependentTruth(script), TruthOf(script));
    }

    /// <summary>逐帧比对坐标、存活、粗格、观察者视域与净变化集合。</summary>
    private static string? CompareTruth(string name, ReplayScript script, IndependentTruth expectedTruth, ReplayTruth actualTruth)
    {
        if (expectedTruth.FrameAt(0).Entities.Count != actualTruth.FrameAt(0).Entities.Length)
        {
            return "初始实体数量不一致";
        }
        if (expectedTruth.FrameAt(0).Views.Count != actualTruth.FrameAt(0).Observers.Length)
        {
            return "初始观察者数量不一致";
        }
        for (long tick = 0; tick < script.FrameCount; tick++)
        {
            FrameTruth expected = expectedTruth.FrameAt(tick);
            TruthFrame actual = actualTruth.FrameAt(tick);
            if (expected.Kind != actual.Kind || expected.Tick != actual.Tick)
            {
                return $"帧 {tick} 类别或帧号不一致";
            }
            if (expected.Entities.Count != actual.Entities.Length ||
                expected.Views.Count != actual.Observers.Length)
            {
                return $"帧 {tick} 实体或观察者数量不一致";
            }
            foreach (TruthEntityFrame item in actual.Entities)
            {
                if (!expected.Entities.TryGetValue(item.Handle, out EntityTruth? sample))
                {
                    return $"帧 {tick} 缺少实体 {item.Handle}";
                }
                string? error = CompareEntity(name + "@" + tick, sample, item);
                if (error is not null)
                {
                    return error;
                }
            }
            for (int index = 0; index < actual.Observers.Length; index++)
            {
                TruthObserverFrame observer = actual.Observers[index];
                ViewSpec expectedView = expected.Views[observer.Observer];
                if (expectedView != observer.View)
                {
                    return $"帧 {tick} 观察者 {observer.Observer} 视域不一致";
                }
                List<ZoneChange> expectedChanges = expected.Changes[observer.Observer];
                ReadOnlyMemory<ZoneChange> actualChanges = observer.Changes;
                if (expectedChanges.Count != actualChanges.Length)
                {
                    return $"帧 {tick} 观察者 {observer.Observer} 净变化数不一致";
                }
                HashSet<ZoneChange> actualSet = new HashSet<ZoneChange>();
                for (int changeIndex = 0; changeIndex < actualChanges.Length; changeIndex++)
                {
                    actualSet.Add(actualChanges.Span[changeIndex]);
                }
                for (int changeIndex = 0; changeIndex < expectedChanges.Count; changeIndex++)
                {
                    if (!actualSet.Remove(expectedChanges[changeIndex]))
                    {
                        return $"帧 {tick} 观察者 {observer.Observer} 净变化集合不一致";
                    }
                }
                foreach (EntityHandle handle in expected.Entities.Keys)
                {
                    Zone expectedZone = expected.Entities[handle].Alive
                        ? IndependentTruth.Classify(expected.Entities[handle].Cells, expectedView, script.CellSize)
                        : Zone.NotFound;
                    if (actual.ZoneOf(observer.Observer, handle) != expectedZone)
                    {
                        return $"帧 {tick} 观察者 {observer.Observer} 对实体 {handle} 粗带不一致";
                    }
                }
            }
        }
        return null;
    }

    /// <summary>比较独立真值与产品真值中的单个实体。</summary>
    private static string? CompareEntity(string context, EntityTruth expected, TruthEntityFrame actual)
    {
        if (expected.Alive != actual.Alive || expected.Handle != actual.Handle)
        {
            return context + " 实体身份或存活状态不一致";
        }
        if (!ClosePosition(expected.Position, actual.Position))
        {
            return context + " 实体坐标不一致";
        }
        HashSet<GridCell> actualCells = new HashSet<GridCell>();
        ReadOnlySpan<ReplayCell> actualSpan = actual.Cells.Span;
        for (int index = 0; index < actualSpan.Length; index++)
        {
            actualCells.Add(new GridCell(actualSpan[index].X, actualSpan[index].Z));
        }
        if (!expected.Cells.SetEquals(actualCells))
        {
            return context + " 实体粗格集合不一致";
        }
        return null;
    }

    /// <summary>读取产品真值帧中指定观察者的当前视域。</summary>
    private static ViewSpec ViewOf(TruthFrame frame, ObserverHandle observer)
    {
        ReadOnlySpan<TruthObserverFrame> observers = frame.Observers;
        for (int index = 0; index < observers.Length; index++)
        {
            if (observers[index].Observer == observer)
            {
                return observers[index].View;
            }
        }
        throw new ArgumentException("observer not found", nameof(observer));
    }

    /// <summary>在实体存活时取产品真值坐标，死亡时返回当前帧附近安全位置供连续性审计。</summary>
    private static Position PositionIfAlive(ReplayScript script, EntityHandle handle, long tick)
    {
        ReplayTruth truth = TruthOf(script);
        TruthFrame frame = truth.FrameAt(tick);
        if (frame.TryGetEntity(handle, out TruthEntityFrame sample) && sample.Alive)
        {
            return sample.Position;
        }
        return default;
    }

    /// <summary>缓存并复用同一份产品真值，避免逐帧重复积分。</summary>
    private static ReplayTruth TruthOf(ReplayScript script)
    {
        if (cachedScript == script && cachedTruth is not null)
        {
            return cachedTruth;
        }
        cachedScript = script;
        cachedTruth = new ReplayTruth(script);
        return cachedTruth;
    }

    private static ReplayScript? cachedScript;
    private static ReplayTruth? cachedTruth;

    private static Position ReplayTruthPosition(ReplayScript script, EntityHandle handle, long tick)
    {
        return TruthOf(script).PositionAt(tick, handle);
    }

    private static bool Close(Position position, double x, double z)
    {
        return Math.Abs(position.X - x) < PositionTolerance && Math.Abs(position.Z - z) < PositionTolerance;
    }

    private static bool ClosePosition(Position first, Position second)
    {
        return Math.Abs(first.X - second.X) < PositionTolerance &&
            Math.Abs(first.Y - second.Y) < PositionTolerance &&
            Math.Abs(first.Z - second.Z) < PositionTolerance;
    }

    /// <summary>输出观测摘要作为证据，不把任何观测值当作期望真值。</summary>
    private static void PrintObservedDigests()
    {
        foreach (KeyValuePair<long, string> pair in observedDigests)
        {
            Console.WriteLine($"OBSERVED seed={pair.Key} productDigest={pair.Value} independentFingerprint={observedFingerprints[pair.Key]}");
        }
    }

    /// <summary>断言指定参数名抛出越界异常，确保负种子由产品入口守卫拒绝。</summary>
    private static void ExpectArgumentOutOfRangeWithParam(string name, string expectedParam, Action action)
    {
        try
        {
            action();
            RecordFailure(name, "期望抛出 ArgumentOutOfRangeException(" + expectedParam + ")，但调用成功");
        }
        catch (ArgumentOutOfRangeException error)
        {
            if (error.ParamName != expectedParam)
            {
                RecordFailure(name, "期望参数名 " + expectedParam + "，实际 " + error.ParamName);
            }
        }
        catch (Exception error)
        {
            RecordFailure(name, "期望 ArgumentOutOfRangeException，实际 " + error.GetType().Name + ": " + error.Message);
        }
    }

    /// <summary>断言指定异常类型被抛出且无其它异常逃逸。</summary>
    private static void ExpectThrows<TException>(string name, Action action) where TException : Exception
    {
        try
        {
            action();
            RecordFailure(name, "期望抛出 " + typeof(TException).Name + "，但调用成功");
        }
        catch (Exception error)
        {
            if (error is not TException)
            {
                RecordFailure(name, "期望 " + typeof(TException).Name + "，实际 " + error.GetType().Name + ": " + error.Message);
            }
        }
    }

    /// <summary>记录失败断言并保留首个关键错误。</summary>
    private static void RecordFailure(string name, string detail)
    {
        failureCount++;
        Console.WriteLine($"FAIL {name}: {detail}");
        if (firstError.Length == 0)
        {
            firstError = name + ": " + detail;
        }
    }

    /// <summary>断言条件成立，否则记录失败。</summary>
    private static void Require(bool condition, string name, string detail)
    {
        if (!condition)
        {
            RecordFailure(name, detail);
        }
    }

    /// <summary>运行具名用例并捕获未处理异常；本用例任一断言失败则标为 FAIL。</summary>
    private static void RunCase(string name, Action body)
    {
        caseCount++;
        int failuresBefore = failureCount;
        try
        {
            body();
            Console.WriteLine(failureCount == failuresBefore ? $"PASS {name}" : $"FAIL {name}");
        }
        catch (Exception error)
        {
            RecordFailure(name, "EXCEPTION " + error.GetType().Name + ": " + error.Message);
        }
    }
}

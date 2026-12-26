using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Runtime.ExceptionServices;
using System.Security.Cryptography;
using WorldSpatial.V1.Contracts;
using WorldSpatial.V1.MovementInput;

namespace WorldSpatial.I05A03.Independent
{
    /// <summary>I05.A03 真实外层快照模式下多次普通局部提交与维护原因屏障的作者自查入口；只调用真实 A03 与真实内部入口，不含替身。</summary>
    internal static class Program
    {
        private const string PureCase = "P-I05.A03.PURE";
        private const string BarrierCase = "P-I05.A03.BARRIER";
        private const string LegacyCase = "N-I05.A03.NO_OUTER";
        private static readonly BindingFlags privateInstance = BindingFlags.Instance | BindingFlags.NonPublic;
        private static readonly Position initialX1 = new(1, 0, 1);
        private static readonly Position otherInitial = new(-7, 2, 9);
        private static readonly ShapeConfig boxA = new(ShapeKind.Box, new Position(0.5, -1, 2), new Position(3, 5, 7), 0, 0);
        private static readonly ShapeConfig boxB = new(ShapeKind.Box, new Position(-1, 0, 1), new Position(2, 2, 2), 0, 0);
        private static readonly MotionPlan plan1 = new(new Position(1.5, 0, -0.5), 1000, 1, MotionTrust.GuaranteedLinear);
        private static readonly MotionPlan plan2 = new(new Position(4, 0.25, 2), 2000, 2, MotionTrust.GuaranteedLinear);
        private static readonly MotionPlan plan3 = new(new Position(-3, 1, 0.75), 3000, 3, MotionTrust.GuaranteedLinear);
        private static int passed;
        private static int failed;
        private static string? firstFailure;

        /// <summary>解析唯一允许的无参数正例或 --legacy-negative 反例，打印真实装配哈希后执行对应真实用例；断言失败返回 1。</summary>
        private static int Main(string[] args)
        {
            Console.Out.WriteLine("I05.A03.ARGV=" + string.Join(" ", args));
            string mode;
            bool legacyNegative;
            if (args.Length == 0)
            {
                mode = "positive";
                legacyNegative = false;
            }
            else if (args.Length == 1 && args[0] == "--legacy-negative")
            {
                mode = LegacyCase;
                legacyNegative = true;
            }
            else
            {
                Console.Out.WriteLine("[FAIL] I05.A03.ARGV.UNKNOWN :: only no-arg or --legacy-negative is accepted");
                return 2;
            }

            Assembly a03 = typeof(MovementInputStore).Assembly;
            string location = a03.Location;
            Console.Out.WriteLine("I05.A03.MODE=" + mode);
            Console.Out.WriteLine("I05.A03.A03_ASSEMBLY=" + location);
            Console.Out.WriteLine("I05.A03.A03_ASSEMBLY_SHA256=" +
                Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(location))).ToLowerInvariant());
            try
            {
                RunPure(legacyNegative);
                if (legacyNegative)
                {
                    Check("N-I05.A03.NO_OUTER.UNEXPECTED_PASS", false,
                        "旧路径负控不应通过真实外层快照纯位置用例");
                }

                RunBarrier();
            }
            catch (AssertionFailure)
            {
                Console.Out.WriteLine("I05.A03.SUMMARY MODE=" + mode + " ASSERTIONS=" + (passed + failed) +
                    " PASSED=" + passed + " FAILED=" + failed + " FIRST_FAIL=" + (firstFailure ?? "NONE"));
                return 1;
            }
            catch (Exception error)
            {
                Console.Error.WriteLine("[ERROR] " + error);
                Console.Out.WriteLine("I05.A03.SUMMARY MODE=" + mode + " ASSERTIONS=" + (passed + failed) +
                    " PASSED=" + passed + " FAILED=" + failed + " FIRST_FAIL=" + (firstFailure ?? "ERROR"));
                return 3;
            }

            Console.Out.WriteLine("I05.A03.SUMMARY MODE=" + mode + " ASSERTIONS=" + (passed + failed) +
                " PASSED=" + passed + " FAILED=" + failed + " FIRST_FAIL=NONE");
            return 0;
        }

        /// <summary>PURE：真实 A03 注册 a/b 后以真实外层快照事务连续执行 3 次普通坐标局部提交，再真实安装并完成；legacyNegative 仅省略真实 BeginSnapshotTransaction。</summary>
        private static void RunPure(bool legacyNegative)
        {
            Console.Out.WriteLine("I05.A03.CASE=" + (legacyNegative ? LegacyCase : PureCase));
            WorldSession owner = new(9101, 31);
            EntitySnapshot initialA = new(initialX1, Rotation.Identity, boxA, false, default, 1, 1);
            EntitySnapshot initialB = new(otherInitial, Rotation.Identity, boxB, false, default, 1, 1);
            Fixture fixture = new Fixture(owner, 6301, 6302, 3, 7, initialX1, boxA, boxB, null);
            InstallSpy spy = new InstallSpy(fixture.Store);
            PropertyInfo hook = HookProperty();
            SetHook(hook, fixture.Store, spy);

            Check(PureCase + ".INITIAL_A", Public(fixture.Store, fixture.A, initialA) &&
                RawPublished(fixture.Store, fixture.A, initialA) && Latest(fixture.Store, fixture.A, initialA),
                "真实 A03 注册 a 初值 x1/PV1/SV1/box/无plan");
            Check(PureCase + ".INITIAL_B", Public(fixture.Store, fixture.B, initialB) &&
                RawPublished(fixture.Store, fixture.B, initialB) && Latest(fixture.Store, fixture.B, initialB),
                "未触及 b 初值完整");
            Check(PureCase + ".INITIAL_IDENTITY", IdentityRows(fixture) && fixture.Store.PendingCount == 0 &&
                PendingIndex(fixture.Store).Count == 0 && Backup(fixture.Store).Count == 0,
                "真实 A01 身份/原行保持且初始日志为空");

            fixture.Store.BeginTransaction();
            if (!legacyNegative)
            {
                InvokeInternal(fixture.Store, "BeginSnapshotTransaction");
            }

            Position[] positions = { new(2, 0, 1), new(3, 0, 1), new(4, 0, 1) };
            EntitySnapshot expected = initialA;
            for (int step = 1; step <= positions.Length; step++)
            {
                string label = PureCase + ".STEP" + step;
                Position target = positions[step - 1];
                expected = initialA with { Position = target, PoseVersion = initialA.PoseVersion + step };
                Check(label + ".QUEUED", fixture.Store.SetPosition(fixture.A, target) == WriteStatus.Queued,
                    "真实 SetPosition 受理为 Queued");
                Check(label + ".LATEST", Latest(fixture.Store, fixture.A, expected) &&
                    expected.PoseVersion == step + 1 && expected.Shape == boxA && expected.ShapeVersion == 1 &&
                    expected.Orientation == Rotation.Identity && !expected.HasMotionPlan,
                    "每次真实最新位置/PV 依次为 2,3,4，shape/SV 不变");
                Check(label + ".PENDING", PendingIs(fixture, fixture.A, MaintenanceReason.Position, expected),
                    "真实 Pending 唯一完整柄、Reason.Position、State 准确");

                fixture.Store.Commit();

                if (step == 1)
                {
                    Check("I05.A03.PURE.LOCAL1.OLD", Public(fixture.Store, fixture.A, initialA) &&
                        RawPublished(fixture.Store, fixture.A, initialA) &&
                        Public(fixture.Store, fixture.B, initialB) &&
                        RawPublished(fixture.Store, fixture.B, initialB),
                        "第一次局部 Commit 后公开与真实 publishedStates 物理仍 x1/PV1 旧完整快照");
                }

                Check(label + ".LOCAL_CLEARED", fixture.Store.PendingCount == 0 &&
                    PendingIndex(fixture.Store).Count == 0, "每次局部 Commit 后 PendingCount 与实际 pendingIndex 清空");
                Check(label + ".LOCAL_CURRENT", Latest(fixture.Store, fixture.A, expected),
                    "局部提交后真实最新值保持该次样本与累计版本");
                Check(label + ".PUBLIC_OLD", Public(fixture.Store, fixture.A, initialA) &&
                    RawPublished(fixture.Store, fixture.A, initialA) &&
                    Public(fixture.Store, fixture.B, initialB) &&
                    RawPublished(fixture.Store, fixture.B, initialB),
                    "公开 TryGetPublished 与 publishedStates 物理仍初值");
                Check(label + ".FIRST_JOURNAL", FirstBackup(fixture.Store, fixture.A, initialA) &&
                    Backup(fixture.Store).Count == 1 && !Backup(fixture.Store).Contains(fixture.B),
                    "同一原 backup 首写快照保持初值 PV1 且仅 1 条");
                Check(label + ".HOOK_ZERO", spy.Writes == 0,
                    "每次局部 Commit 后实际 AfterSnapshotInstallWrite 计数为 0");
            }

            EntitySnapshot finalA = expected;
            Check(PureCase + ".BEFORE_INSTALL", finalA.Position == new Position(4, 0, 1) &&
                finalA.PoseVersion == 4 && Latest(fixture.Store, fixture.A, finalA) &&
                Public(fixture.Store, fixture.A, initialA) && RawPublished(fixture.Store, fixture.A, initialA) &&
                FirstBackup(fixture.Store, fixture.A, initialA) && Backup(fixture.Store).Count == 1 &&
                fixture.Store.PendingCount == 0 && PendingIndex(fixture.Store).Count == 0 && spy.Writes == 0,
                "三次真实普通样本分别保留 PV2/3/4 后才安装，安装前 hook 仍 0 次");

            spy.Arm(fixture.A, initialA, finalA, fixture.B, initialB);
            InvokeInternal(fixture.Store, "InstallSnapshotTransaction");
            Check(PureCase + ".INSTALL_WRITE_ONCE", spy.Writes == 1 && spy.Keys.Count == 1 &&
                spy.Keys[0] == fixture.A, "实际 AfterSnapshotInstallWrite 正好 1 次且 key==a");
            Check(PureCase + ".INSTALL_HOOK_PUBLISHED_FINAL", spy.SawPublishedFinal,
                "hook 实际调用时 publishedStates[a] 已是 x4/PV4 最终快照");
            Check(PureCase + ".INSTALL_HOOK_PUBLIC_OLD", spy.SawPublicOld,
                "hook 实际调用时公开读仍初值");
            Check(PureCase + ".INSTALL_HOOK_B_UNTOUCHED", spy.SawOtherUntouched,
                "hook 中对照 b 物理/公开/最新未动");
            Check(PureCase + ".AFTER_INSTALL_PHYSICAL", RawPublished(fixture.Store, fixture.A, finalA) &&
                RawStaged(fixture.Store, fixture.A, finalA), "真实物理安装最终 x4/PV4");
            Check(PureCase + ".AFTER_INSTALL_PUBLIC_OLD", Public(fixture.Store, fixture.A, initialA) &&
                Public(fixture.Store, fixture.B, initialB), "Complete 前公开读仍旧");
            Check(PureCase + ".AFTER_INSTALL_B", RawPublished(fixture.Store, fixture.B, initialB) &&
                RawStaged(fixture.Store, fixture.B, initialB) && !Backup(fixture.Store).Contains(fixture.B) &&
                !PendingIndex(fixture.Store).Contains(fixture.B), "未触及 b 无备份无 pending 索引");
            Check(PureCase + ".AFTER_INSTALL_JOURNAL", FirstBackup(fixture.Store, fixture.A, initialA) &&
                Backup(fixture.Store).Count == 1 && fixture.Store.PendingCount == 0 &&
                PendingIndex(fixture.Store).Count == 0, "安装后首写旧日志仍保留 1 条待 Complete 清理");

            InvokeInternal(fixture.Store, "CompleteSnapshotTransaction");
            fixture.Store.EndTransaction();
            fixture.Store.Handles.Commit();

            Check(PureCase + ".FINAL_PUBLIC", Public(fixture.Store, fixture.A, finalA) &&
                RawPublished(fixture.Store, fixture.A, finalA) &&
                Public(fixture.Store, fixture.B, initialB) &&
                RawPublished(fixture.Store, fixture.B, initialB), "Complete 后公开最终、对照 b 未动");
            Check(PureCase + ".FINAL_LATEST", Latest(fixture.Store, fixture.A, finalA) &&
                RawStaged(fixture.Store, fixture.A, finalA) && Latest(fixture.Store, fixture.B, initialB),
                "真实工作区与最新值最终完整");
            Check(PureCase + ".FINAL_LOGS", Backup(fixture.Store).Count == 0 &&
                fixture.Store.PendingCount == 0 && PendingIndex(fixture.Store).Count == 0,
                "Complete 后首写日志及 pending/index 清空");
            Check(PureCase + ".FINAL_IDENTITY", IdentityRows(fixture),
                "真实 A01 的 a/b 原行及身份保持");
            Check(PureCase + ".FINAL_HOOK_ONCE", spy.Writes == 1, "Complete 未产生额外实际安装写");
            SetHook(hook, fixture.Store, null);
        }

        /// <summary>BARRIER：全新真实 A03 夹具从可信 plan1 开始，同局部批及后续局部批穿插计划替换/失效与普通位置样本，再真实安装并完成。</summary>
        private static void RunBarrier()
        {
            Console.Out.WriteLine("I05.A03.CASE=" + BarrierCase);
            WorldSession owner = new(9102, 32);
            EntitySnapshot initialA = new(initialX1, Rotation.Identity, boxA, true, plan1, 1, 1);
            EntitySnapshot initialB = new(otherInitial, Rotation.Identity, boxB, false, default, 1, 1);
            Fixture fixture = new Fixture(owner, 6401, 6402, 4, 9, initialX1, boxA, boxB, plan1);
            InstallSpy spy = new InstallSpy(fixture.Store);
            PropertyInfo hook = HookProperty();
            SetHook(hook, fixture.Store, spy);

            Check(BarrierCase + ".INITIAL_A", Public(fixture.Store, fixture.A, initialA) &&
                RawPublished(fixture.Store, fixture.A, initialA) && Latest(fixture.Store, fixture.A, initialA) &&
                initialA.MotionPlan.Revision == 1 && initialA.PoseVersion == 1 && initialA.ShapeVersion == 1,
                "真实 Create/SetMotion/Commit 后 x1/PV1/SV1/固定 shape+orientation/plan1 Revision1");
            Check(BarrierCase + ".INITIAL_B", Public(fixture.Store, fixture.B, initialB) &&
                RawPublished(fixture.Store, fixture.B, initialB) && Latest(fixture.Store, fixture.B, initialB),
                "对照 b 初值完整且无 plan");
            Check(BarrierCase + ".INITIAL_IDENTITY", IdentityRows(fixture) && fixture.Store.PendingCount == 0 &&
                PendingIndex(fixture.Store).Count == 0 && Backup(fixture.Store).Count == 0,
                "真实 A01 身份/原行保持且初始日志为空");

            fixture.Store.BeginTransaction();
            InvokeInternal(fixture.Store, "BeginSnapshotTransaction");

            Position x2 = new(2, 0, 1);
            Position x3 = new(3, 0, 1);
            Position x4 = new(4, 0, 1);
            Position x5 = new(5, 0, 1);
            Position x6 = new(6, 0, 1);

            EntitySnapshot afterX2 = initialA with { Position = x2, PoseVersion = 2 };
            Check(BarrierCase + ".X2.QUEUED", fixture.Store.SetPosition(fixture.A, x2) == WriteStatus.Queued,
                "普通 x2 受理");
            Check(BarrierCase + ".X2.LATEST", Latest(fixture.Store, fixture.A, afterX2) &&
                afterX2.PoseVersion == 2 && afterX2.MotionPlan == plan1 && afterX2.HasMotionPlan,
                "SetPosition x2 后 PV2 且保留原 plan1");
            Check(BarrierCase + ".X2.PENDING", PendingIs(fixture, fixture.A, MaintenanceReason.Position, afterX2),
                "Reason.Position");

            EntitySnapshot afterPlan2 = afterX2 with { HasMotionPlan = true, MotionPlan = plan2 };
            Check(BarrierCase + ".PLAN2.QUEUED", fixture.Store.SetMotion(fixture.A, plan2) == WriteStatus.Queued,
                "设置 plan2 受理");
            Check(BarrierCase + ".PLAN2.LATEST", Latest(fixture.Store, fixture.A, afterPlan2) &&
                afterPlan2.PoseVersion == 2 && afterPlan2.Position == x2 &&
                afterPlan2.MotionPlan.Revision == 2 && afterPlan2.MotionPlan.VelocityPerSecond == new Position(4, 0.25, 2),
                "SetMotion plan2 后 PV 仍 2，plan2 Revision2 不同速度");
            Check(BarrierCase + ".PLAN2.PENDING", PendingIs(fixture, fixture.A, MaintenanceReason.Motion, afterPlan2),
                "Reason.Motion");

            EntitySnapshot afterX3 = afterPlan2 with { Position = x3, PoseVersion = 3 };
            Check(BarrierCase + ".X3.QUEUED", fixture.Store.SetPosition(fixture.A, x3) == WriteStatus.Queued,
                "普通 x3 受理");
            Check(BarrierCase + ".X3.LATEST", Latest(fixture.Store, fixture.A, afterX3) &&
                afterX3.PoseVersion == 3 && afterX3.HasMotionPlan && afterX3.MotionPlan == plan2 &&
                afterX3.Position == x3, "SetPosition x3 后 PV3 且 plan2 仍在");
            Check("I05.A03.BARRIER.PLAN_REASON_RETAINED",
                PendingIs(fixture, fixture.A, MaintenanceReason.Motion, afterX3) &&
                afterX3.MotionPlan.Revision == 2 && afterX3.MotionPlan == plan2,
                "普通样本 x3 后真实 Pending 仍 Reason.Motion 且保留最新真实 plan2");

            EntitySnapshot afterInvalidate = afterX3 with { HasMotionPlan = false, MotionPlan = default };
            Check(BarrierCase + ".INVALIDATE.QUEUED",
                fixture.Store.InvalidateMotion(fixture.A) == WriteStatus.Queued, "InvalidateMotion 受理");
            Check(BarrierCase + ".INVALIDATE.LATEST", Latest(fixture.Store, fixture.A, afterInvalidate) &&
                afterInvalidate.PoseVersion == 3 && !afterInvalidate.HasMotionPlan &&
                afterInvalidate.MotionPlan == default, "InvalidateMotion 后 PV 仍 3、无 plan");
            Check(BarrierCase + ".INVALIDATE.PENDING",
                PendingIs(fixture, fixture.A, MaintenanceReason.ForcedChange, afterInvalidate),
                "Reason.ForcedChange");

            EntitySnapshot afterX4 = afterInvalidate with { Position = x4, PoseVersion = 4 };
            Check(BarrierCase + ".X4.QUEUED", fixture.Store.SetPosition(fixture.A, x4) == WriteStatus.Queued,
                "普通 x4 受理");
            Check(BarrierCase + ".X4.LATEST", Latest(fixture.Store, fixture.A, afterX4) &&
                afterX4.PoseVersion == 4 && !afterX4.HasMotionPlan && afterX4.MotionPlan == default &&
                afterX4.Position == x4, "SetPosition x4 后 PV4、无 plan、不复原");
            Check(BarrierCase + ".X4.PENDING",
                PendingIs(fixture, fixture.A, MaintenanceReason.ForcedChange, afterX4),
                "普通样本后 Reason.ForcedChange 不降级");

            fixture.Store.Commit();
            Check(BarrierCase + ".LOCAL1.CLEARED", fixture.Store.PendingCount == 0 &&
                PendingIndex(fixture.Store).Count == 0 && Latest(fixture.Store, fixture.A, afterX4),
                "本局部提交后 pending/index 清空且最新仍 x4/PV4");
            Check(BarrierCase + ".LOCAL1.JOURNAL", FirstBackup(fixture.Store, fixture.A, initialA) &&
                Backup(fixture.Store).Count == 1 && !Backup(fixture.Store).Contains(fixture.B),
                "局部提交后真实原 backup 仍 1 条原 x1/PV1/plan1");
            Check(BarrierCase + ".LOCAL1.PUBLIC_OLD", Public(fixture.Store, fixture.A, initialA) &&
                RawPublished(fixture.Store, fixture.A, initialA) &&
                Public(fixture.Store, fixture.B, initialB) &&
                RawPublished(fixture.Store, fixture.B, initialB), "公开仍旧");
            Check(BarrierCase + ".LOCAL1.HOOK_ZERO", spy.Writes == 0, "局部提交未触发真实安装写后钩子");

            EntitySnapshot afterPlan3 = afterX4 with { HasMotionPlan = true, MotionPlan = plan3 };
            Check(BarrierCase + ".PLAN3.QUEUED", fixture.Store.SetMotion(fixture.A, plan3) == WriteStatus.Queued,
                "新局部 SetMotion plan3 受理");
            Check(BarrierCase + ".PLAN3.LATEST", Latest(fixture.Store, fixture.A, afterPlan3) &&
                afterPlan3.PoseVersion == 4 && afterPlan3.MotionPlan.Revision == 3 &&
                afterPlan3.Position == x4, "plan3 Revision3 后 PV 仍 4");
            Check(BarrierCase + ".PLAN3.PENDING",
                PendingIs(fixture, fixture.A, MaintenanceReason.Motion, afterPlan3), "本局部 Reason.Motion");

            EntitySnapshot afterX5 = afterPlan3 with { Position = x5, PoseVersion = 5 };
            Check(BarrierCase + ".X5.QUEUED", fixture.Store.SetPosition(fixture.A, x5) == WriteStatus.Queued,
                "普通 x5 受理");
            Check(BarrierCase + ".X5.LATEST", Latest(fixture.Store, fixture.A, afterX5) &&
                afterX5.PoseVersion == 5 && afterX5.HasMotionPlan && afterX5.MotionPlan == plan3 &&
                afterX5.Position == x5, "x5 后 PV5/plan3");
            Check(BarrierCase + ".X5.PENDING",
                PendingIs(fixture, fixture.A, MaintenanceReason.Motion, afterX5),
                "本局部 Reason.Motion 优先于普通位置");
            fixture.Store.Commit();
            Check(BarrierCase + ".LOCAL2.CLEARED", fixture.Store.PendingCount == 0 &&
                PendingIndex(fixture.Store).Count == 0 && Latest(fixture.Store, fixture.A, afterX5),
                "第二局部提交后 pending/index 清空且最新仍 x5/PV5");
            Check(BarrierCase + ".LOCAL2.JOURNAL", FirstBackup(fixture.Store, fixture.A, initialA) &&
                Backup(fixture.Store).Count == 1, "第二局部提交后原 backup 仍 1 条原 x1/PV1/plan1");
            Check(BarrierCase + ".LOCAL2.PUBLIC_OLD", Public(fixture.Store, fixture.A, initialA) &&
                RawPublished(fixture.Store, fixture.A, initialA) &&
                Public(fixture.Store, fixture.B, initialB) &&
                RawPublished(fixture.Store, fixture.B, initialB), "公开仍旧");
            Check(BarrierCase + ".LOCAL2.HOOK_ZERO", spy.Writes == 0, "第二局部提交未触发真实安装写后钩子");

            EntitySnapshot afterRevoke = afterX5 with { HasMotionPlan = false, MotionPlan = default };
            Check(BarrierCase + ".REVOKE.QUEUED",
                fixture.Store.InvalidateMotion(fixture.A) == WriteStatus.Queued, "局部 InvalidateMotion 受理");
            Check(BarrierCase + ".REVOKE.LATEST", Latest(fixture.Store, fixture.A, afterRevoke) &&
                afterRevoke.PoseVersion == 5 && !afterRevoke.HasMotionPlan,
                "局部失效后 PV 仍 5、无 plan");
            Check(BarrierCase + ".REVOKE.PENDING",
                PendingIs(fixture, fixture.A, MaintenanceReason.ForcedChange, afterRevoke),
                "Reason.ForcedChange");

            EntitySnapshot afterX6 = afterRevoke with { Position = x6, PoseVersion = 6 };
            Check(BarrierCase + ".X6.QUEUED", fixture.Store.SetPosition(fixture.A, x6) == WriteStatus.Queued,
                "普通 x6 受理");
            Check(BarrierCase + ".X6.LATEST", Latest(fixture.Store, fixture.A, afterX6) &&
                afterX6.PoseVersion == 6 && afterX6.ShapeVersion == 1 && afterX6.Shape == boxA &&
                !afterX6.HasMotionPlan && afterX6.MotionPlan == default && afterX6.Position == x6,
                "x6 后 PV6、无 plan、形状版本 1");
            Check(BarrierCase + ".X6.PENDING",
                PendingIs(fixture, fixture.A, MaintenanceReason.ForcedChange, afterX6),
                "Reason.ForcedChange 不降级不复原 plan");
            fixture.Store.Commit();
            Check(BarrierCase + ".LOCAL3.CLEARED", fixture.Store.PendingCount == 0 &&
                PendingIndex(fixture.Store).Count == 0 && Latest(fixture.Store, fixture.A, afterX6),
                "第三局部提交后 pending/index 清空且最新仍 x6/PV6");
            Check(BarrierCase + ".LOCAL3.JOURNAL", FirstBackup(fixture.Store, fixture.A, initialA) &&
                Backup(fixture.Store).Count == 1, "第三局部提交后原 backup 仍 1 条原 x1/PV1/plan1");
            Check(BarrierCase + ".LOCAL3.PUBLIC_OLD", Public(fixture.Store, fixture.A, initialA) &&
                RawPublished(fixture.Store, fixture.A, initialA) &&
                Public(fixture.Store, fixture.B, initialB) &&
                RawPublished(fixture.Store, fixture.B, initialB), "公开仍旧");
            Check(BarrierCase + ".LOCAL3.HOOK_ZERO", spy.Writes == 0, "第三局部提交未触发真实安装写后钩子");

            Check(BarrierCase + ".BEFORE_INSTALL", spy.Writes == 0 && fixture.Store.PendingCount == 0 &&
                PendingIndex(fixture.Store).Count == 0 && FirstBackup(fixture.Store, fixture.A, initialA) &&
                Backup(fixture.Store).Count == 1 && Latest(fixture.Store, fixture.A, afterX6),
                "三次局部提交后安装前真实状态");

            spy.Arm(fixture.A, initialA, afterX6, fixture.B, initialB);
            InvokeInternal(fixture.Store, "InstallSnapshotTransaction");
            Check(BarrierCase + ".INSTALL_WRITE_ONCE", spy.Writes == 1 && spy.Keys.Count == 1 &&
                spy.Keys[0] == fixture.A, "实际 AfterSnapshotInstallWrite 正好 1 次且 key==a");
            Check(BarrierCase + ".INSTALL_HOOK_PUBLISHED_FINAL", spy.SawPublishedFinal,
                "hook 中实际物理已 x6/PV6/无plan/SV1");
            Check(BarrierCase + ".INSTALL_HOOK_PUBLIC_OLD", spy.SawPublicOld,
                "hook 中公开读仍旧");
            Check(BarrierCase + ".INSTALL_HOOK_B_UNTOUCHED", spy.SawOtherUntouched,
                "hook 中对照 b 未动");
            Check(BarrierCase + ".AFTER_INSTALL_PHYSICAL", RawPublished(fixture.Store, fixture.A, afterX6) &&
                RawStaged(fixture.Store, fixture.A, afterX6) &&
                RawPublished(fixture.Store, fixture.B, initialB) &&
                RawStaged(fixture.Store, fixture.B, initialB),
                "真实物理最终 x6/PV6/无plan/SV1，b 未动");
            Check(BarrierCase + ".AFTER_INSTALL_PUBLIC_OLD", Public(fixture.Store, fixture.A, initialA) &&
                Public(fixture.Store, fixture.B, initialB), "Complete 前公开仍旧");
            Check(BarrierCase + ".AFTER_INSTALL_JOURNAL", FirstBackup(fixture.Store, fixture.A, initialA) &&
                Backup(fixture.Store).Count == 1 && fixture.Store.PendingCount == 0 &&
                PendingIndex(fixture.Store).Count == 0, "安装后首写旧日志仍 1 条");

            InvokeInternal(fixture.Store, "CompleteSnapshotTransaction");
            fixture.Store.EndTransaction();
            fixture.Store.Handles.Commit();

            Check(BarrierCase + ".FINAL_PUBLIC", Public(fixture.Store, fixture.A, afterX6) &&
                RawPublished(fixture.Store, fixture.A, afterX6) &&
                Public(fixture.Store, fixture.B, initialB) &&
                RawPublished(fixture.Store, fixture.B, initialB), "Complete 才发布最终");
            Check(BarrierCase + ".FINAL_LATEST", Latest(fixture.Store, fixture.A, afterX6) &&
                RawStaged(fixture.Store, fixture.A, afterX6) &&
                Latest(fixture.Store, fixture.B, initialB) &&
                RawStaged(fixture.Store, fixture.B, initialB), "真实工作区与最新值最终完整");
            Check(BarrierCase + ".FINAL_LOGS", Backup(fixture.Store).Count == 0 &&
                fixture.Store.PendingCount == 0 && PendingIndex(fixture.Store).Count == 0,
                "Complete 后日志与 pending/index 清空");
            Check(BarrierCase + ".FINAL_IDENTITY", IdentityRows(fixture),
                "真实 A01 的 a/b 原行及身份保持");
            Check(BarrierCase + ".FINAL_HOOK_ONCE", spy.Writes == 1, "Complete 未产生额外实际安装写");
            SetHook(hook, fixture.Store, null);
        }

        /// <summary>断言唯一标签：通过则打印 PASS，失败则打印 FAIL 并立即终止保留唯一首红与真实计数。</summary>
        private static void Check(string label, bool condition, string note)
        {
            if (condition)
            {
                passed++;
                Console.Out.WriteLine("[PASS] " + label);
                return;
            }

            failed++;
            firstFailure ??= label;
            Console.Out.WriteLine("[FAIL] " + label + " :: " + note);
            throw new AssertionFailure(label);
        }

        /// <summary>真实条件程序集内部写后钩子属性；缺失时按测试装配错误抛出而不伪装通过。</summary>
        private static PropertyInfo HookProperty()
        {
            PropertyInfo? property = typeof(MovementInputStore).GetProperty("AfterSnapshotInstallWrite", privateInstance);
            if (property == null || property.PropertyType != typeof(Action<EntityHandle>) ||
                property.SetMethod == null || !property.SetMethod.IsAssembly)
            {
                throw new InvalidOperationException("Real conditional internal AfterSnapshotInstallWrite hook is unavailable.");
            }

            return property;
        }

        /// <summary>设置或清除真实 AfterSnapshotInstallWrite 钩子回调。</summary>
        private static void SetHook(PropertyInfo property, MovementInputStore store, InstallSpy? spy)
        {
            property.SetValue(store, spy == null ? null : new Action<EntityHandle>(spy.HandleWrite));
        }

        /// <summary>经反射调用真实 internal 无参快照方法，并原样传播内部异常。</summary>
        private static void InvokeInternal(MovementInputStore store, string name)
        {
            MethodInfo? method = typeof(MovementInputStore).GetMethod(name, privateInstance);
            if (method == null || !method.IsAssembly || method.ReturnType != typeof(void) ||
                method.GetParameters().Length != 0)
            {
                throw new InvalidOperationException("Expected real internal snapshot method " + name + ".");
            }

            try
            {
                method.Invoke(store, null);
            }
            catch (TargetInvocationException error) when (error.InnerException != null)
            {
                ExceptionDispatchInfo.Capture(error.InnerException).Throw();
            }
        }

        private static T ReadField<T>(object source, string name)
        {
            FieldInfo? field = source.GetType().GetField(name, privateInstance);
            if (field == null)
            {
                throw new InvalidOperationException("Missing real field " + name + ".");
            }

            object? value = field.GetValue(source);
            if (value is T typed)
            {
                return typed;
            }

            throw new InvalidOperationException("Real field " + name + " cannot be read as " + typeof(T).Name + ".");
        }

        private static Dictionary<EntityHandle, EntitySnapshot> Published(MovementInputStore store)
        {
            return ReadField<Dictionary<EntityHandle, EntitySnapshot>>(store, "publishedStates");
        }

        private static Dictionary<EntityHandle, EntitySnapshot> Staged(MovementInputStore store)
        {
            return ReadField<Dictionary<EntityHandle, EntitySnapshot>>(store, "stagedStates");
        }

        private static IDictionary Backup(MovementInputStore store)
        {
            return ReadField<IDictionary>(store, "backup");
        }

        private static IDictionary PendingIndex(MovementInputStore store)
        {
            return ReadField<IDictionary>(store, "pendingIndex");
        }

        private static bool Public(MovementInputStore store, EntityHandle handle, EntitySnapshot expected)
        {
            return store.TryGetPublished(handle, out EntitySnapshot actual) && actual == expected;
        }

        private static bool Latest(MovementInputStore store, EntityHandle handle, EntitySnapshot expected)
        {
            return store.TryGetLatest(handle, out EntitySnapshot actual) && actual == expected;
        }

        private static bool RawPublished(MovementInputStore store, EntityHandle handle, EntitySnapshot expected)
        {
            return Published(store).TryGetValue(handle, out EntitySnapshot actual) && actual == expected;
        }

        private static bool RawStaged(MovementInputStore store, EntityHandle handle, EntitySnapshot expected)
        {
            return Staged(store).TryGetValue(handle, out EntitySnapshot actual) && actual == expected;
        }

        private static bool FirstBackup(MovementInputStore store, EntityHandle handle, EntitySnapshot expected)
        {
            object? entry = Backup(store)[handle];
            if (entry == null)
            {
                return false;
            }

            Type type = entry.GetType();
            PropertyInfo? hadValue = type.GetProperty("HadValue");
            PropertyInfo? value = type.GetProperty("Value");
            if (hadValue == null || value == null)
            {
                return false;
            }

            object? had = hadValue.GetValue(entry);
            object? snapshot = value.GetValue(entry);
            return had is bool flag && flag && snapshot is EntitySnapshot actual && actual == expected;
        }

        private static bool PendingIs(Fixture fixture, EntityHandle handle, MaintenanceReason reason, EntitySnapshot expected)
        {
            bool found = fixture.Store.TryGetPending(handle, out PendingMaintenance row);
            IDictionary index = PendingIndex(fixture.Store);
            IList list = ReadField<IList>(fixture.Store, "pending");
            return found && row.Entity == handle && row.Reason == reason && row.Alive && row.State == expected &&
                fixture.Store.PendingCount == 1 && list.Count == 1 && index.Count == 1 && index.Contains(handle) &&
                index[handle] is int slotIndex && slotIndex == 0;
        }

        /// <summary>核对真实 A01 已提交/可写行映射与原身份均保持，不读写替身。</summary>
        private static bool IdentityRows(Fixture fixture)
        {
            return fixture.Store.Handles.Count == 2 &&
                fixture.Store.TryFindById(fixture.IdA, out EntityHandle a) && a == fixture.A &&
                fixture.Store.TryFindById(fixture.IdB, out EntityHandle b) && b == fixture.B &&
                fixture.Store.Handles.TryResolveCommitted(fixture.A, out int committedA) && committedA == fixture.RowA &&
                fixture.Store.Handles.TryResolveCommitted(fixture.B, out int committedB) && committedB == fixture.RowB &&
                fixture.Store.Handles.TryResolveWritable(fixture.A, out int writableA) && writableA == fixture.RowA &&
                fixture.Store.Handles.TryResolveWritable(fixture.B, out int writableB) && writableB == fixture.RowB;
        }

        /// <summary>断言失败时立即中止当前用例，保留唯一首红标签与真实断言计数。</summary>
        private sealed class AssertionFailure : Exception
        {
            public AssertionFailure(string label)
                : base(label)
            {
            }
        }

        /// <summary>真实 A03 夹具：经公开 Create/可选 SetMotion/Commit 注册 a 与未触及 b，保留真实句柄和已知行号。</summary>
        private sealed class Fixture
        {
            public Fixture(WorldSession owner, long idA, long idB, int rowA, int rowB,
                Position aPosition, ShapeConfig aShape, ShapeConfig bShape, MotionPlan? initialPlan)
            {
                IdA = idA;
                IdB = idB;
                RowA = rowA;
                RowB = rowB;
                Store = new MovementInputStore(owner, 4);
                EntityHandle a = Store.Create(idA, aPosition, aShape, rowA);
                EntityHandle b = Store.Create(idB, otherInitial, bShape, rowB);
                if (a == default || b == default)
                {
                    throw new InvalidOperationException("Real A03 fixture failed to stage entity creation.");
                }

                if (initialPlan.HasValue && Store.SetMotion(a, initialPlan.Value) != WriteStatus.Queued)
                {
                    throw new InvalidOperationException("Real A03 fixture failed to stage initial motion plan.");
                }

                Store.Commit();
                A = a;
                B = b;
            }

            public MovementInputStore Store { get; }

            public EntityHandle A { get; }

            public EntityHandle B { get; }

            public long IdA { get; }

            public long IdB { get; }

            public int RowA { get; }

            public int RowB { get; }
        }

        /// <summary>由真实 AfterSnapshotInstallWrite 回调驱动：只累计实际安装写并在回调内直接读取真实物理容器与公开读，不模拟安装。</summary>
        private sealed class InstallSpy
        {
            private readonly MovementInputStore store;
            private EntityHandle target;
            private EntitySnapshot oldTarget;
            private EntitySnapshot expectedTarget;
            private EntityHandle other;
            private EntitySnapshot expectedOther;
            private bool armed;

            public InstallSpy(MovementInputStore store)
            {
                this.store = store;
            }

            public int Writes { get; private set; }

            public List<EntityHandle> Keys { get; } = new List<EntityHandle>();

            public bool SawPublishedFinal { get; private set; }

            public bool SawPublicOld { get; private set; }

            public bool SawOtherUntouched { get; private set; }

            /// <summary>在真实 Install 前记录本次回调应抓取的旧值、期望终值与未触及对照。</summary>
            public void Arm(EntityHandle targetHandle, EntitySnapshot oldTargetState, EntitySnapshot expectedTargetState,
                EntityHandle otherHandle, EntitySnapshot expectedOtherState)
            {
                target = targetHandle;
                oldTarget = oldTargetState;
                expectedTarget = expectedTargetState;
                other = otherHandle;
                expectedOther = expectedOtherState;
                armed = true;
            }

            /// <summary>真实安装写后回调入口：累计调用并仅在当前已布置目标上抓取实时观察结果。</summary>
            public void HandleWrite(EntityHandle handle)
            {
                Writes++;
                Keys.Add(handle);
                if (!armed || handle != target)
                {
                    return;
                }

                SawPublishedFinal = RawPublished(store, target, expectedTarget) &&
                    RawStaged(store, target, expectedTarget);
                SawPublicOld = Public(store, target, oldTarget);
                SawOtherUntouched = RawPublished(store, other, expectedOther) &&
                    RawStaged(store, other, expectedOther) && Public(store, other, expectedOther) &&
                    Latest(store, other, expectedOther);
            }
        }
    }
}

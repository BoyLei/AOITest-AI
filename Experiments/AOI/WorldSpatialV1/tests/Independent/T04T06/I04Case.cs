using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.ExceptionServices;
using WorldSpatial.V1.Contracts;
using WorldSpatial.V1.MovementInput;

namespace WorldSpatial.T04T06.Independent
{
    /// <summary>真实 A03 权威姿态与冷形状首写快照独验，不接宿主或启用 X01。</summary>
    internal static class I04Case
    {
        private static readonly BindingFlags privateInstance = BindingFlags.Instance | BindingFlags.NonPublic;
        private static readonly WorldSession owner = new(904, 28);
        private static readonly long[] ids = { 6101, 6102, 6103 };
        private static readonly Rotation turnX = new(1, 0, 0, 0);
        private static readonly Rotation turnY = new(0, 1, 0, 0);
        private static readonly Rotation turnZ = new(0, 0, 1, 0);
        private static readonly Position nextA = new(17, -3, 41);
        private static readonly Position nextB = new(-52, 19, 13);
        private static readonly ShapeConfig bigA = new(ShapeKind.Capsule, new Position(2, -1, 3), default, 2.5, 9);
        private static readonly ShapeConfig bigB = new(ShapeKind.Sphere, new Position(-4, 5, -6), default, 7.5, 0);
        private const long NewId = 6199;

        /// <summary>仅由实际安装写后钩子抛出，区分夹具异常与预定故障。</summary>
        private sealed class InjectedSnapshotFailure : Exception
        {
        }

        /// <summary>三原实体的业务真值由已知输入和契约构造，不读取作者输出作为期望。</summary>
        private sealed class Fixture
        {
            public Fixture()
            {
                Store = new MovementInputStore(owner, 4);
                Handles = new EntityHandle[3];
                Old = new EntitySnapshot[3];
                for (int i = 0; i < Handles.Length; i++)
                {
                    int n = i + 1;
                    Position position = new(n * 10, n * -2, n * 3);
                    ShapeConfig shape = new(ShapeKind.Box, new Position(n, -n, n * 2), new Position(n + 1, n + 2, n + 3), 0, 0);
                    Rotation orientation = i == 0 ? turnX : i == 1 ? turnY : turnZ;
                    MotionPlan motion = new(new Position(n, -n * 2, n * 3), n * 100, n + 17, MotionTrust.GuaranteedLinear);
                    EntityHandle handle = Store.Create(ids[i], position, shape, i + 3);
                    if (handle == default || Store.SetOrientation(handle, orientation) != WriteStatus.Queued ||
                        Store.SetMotion(handle, motion) != WriteStatus.Queued)
                    {
                        throw new InvalidOperationException("I04 fixture failed to stage real identity/pose.");
                    }

                    Handles[i] = handle;
                    Old[i] = new EntitySnapshot(position, orientation, shape, true, motion, 2, 1);
                }

                Store.Commit();
                Published = Read<Dictionary<EntityHandle, EntitySnapshot>>(Store, "publishedStates");
                Staged = Read<Dictionary<EntityHandle, EntitySnapshot>>(Store, "stagedStates");
                Backup = Read<IDictionary>(Store, "backup");
                PendingIndex = Read<IDictionary>(Store, "pendingIndex");
            }

            public MovementInputStore Store { get; }
            public EntityHandle[] Handles { get; }
            public EntitySnapshot[] Old { get; }
            public Dictionary<EntityHandle, EntitySnapshot> Published { get; }
            public Dictionary<EntityHandle, EntitySnapshot> Staged { get; }
            public IDictionary Backup { get; }
            public IDictionary PendingIndex { get; }
            public EntityHandle A => Handles[0];
            public EntityHandle B => Handles[1];
            public EntityHandle C => Handles[2];

            public void Begin()
            {
                Store.BeginTransaction();
                Invoke(Store, "BeginSnapshotTransaction");
            }

            public bool IdentityRows()
            {
                if (Store.Handles.Count != 3)
                {
                    return false;
                }

                for (int i = 0; i < Handles.Length; i++)
                {
                    if (!Store.TryFindById(ids[i], out EntityHandle handle) || handle != Handles[i] ||
                        !Store.Handles.TryResolveCommitted(Handles[i], out int row) || row != i + 3)
                    {
                        return false;
                    }
                }

                return true;
            }

            public bool PublicOld()
            {
                for (int i = 0; i < Handles.Length; i++)
                {
                    if (!Public(Store, Handles[i], Old[i]))
                    {
                        return false;
                    }
                }

                return true;
            }

            public bool EmptyLogs()
            {
                return Backup.Count == 0 && Store.PendingCount == 0 && PendingIndex.Count == 0;
            }

            public bool LocalCleared(int entries)
            {
                return Backup.Count == entries && Store.PendingCount == 0 && PendingIndex.Count == 0;
            }

            public bool RestoreExact()
            {
                if (!PublicOld() || !IdentityRows() || !EmptyLogs() ||
                    Published.Count != Handles.Length || Staged.Count != Handles.Length ||
                    !ReferenceEquals(Published, Read<Dictionary<EntityHandle, EntitySnapshot>>(Store, "publishedStates")) ||
                    !ReferenceEquals(Staged, Read<Dictionary<EntityHandle, EntitySnapshot>>(Store, "stagedStates")) ||
                    !ReferenceEquals(Backup, Read<IDictionary>(Store, "backup")))
                {
                    return false;
                }

                for (int i = 0; i < Handles.Length; i++)
                {
                    if (!Latest(Store, Handles[i], Old[i]) || !Raw(Published, Handles[i], Old[i]) ||
                        !Raw(Staged, Handles[i], Old[i]))
                    {
                        return false;
                    }
                }

                return true;
            }
        }

        internal static void Run(Action<string, bool, string> check)
        {
            ArgumentNullException.ThrowIfNull(check);
            PropertyInfo hook = typeof(MovementInputStore).GetProperty("AfterSnapshotInstallWrite", privateInstance)!;
            check("P-I04.CONDITIONAL_INTERNAL_HOOK", hook?.PropertyType == typeof(Action<EntityHandle>) &&
                hook.SetMethod?.IsAssembly == true && typeof(MovementInputStore).GetProperty("AfterSnapshotInstallWrite") == null,
                "实际条件程序集内部写后Hook；普通构建另验不存在");
            string[] methods = { "BeginSnapshotTransaction", "InstallSnapshotTransaction", "CompleteSnapshotTransaction", "RollbackSnapshotTransaction" };
            foreach (string method in methods)
            {
                MethodInfo? member = typeof(MovementInputStore).GetMethod(method, privateInstance);
                check("P-I04.INTERNAL_" + method, member?.IsAssembly == true && member.ReturnType == typeof(void) &&
                    member.GetParameters().Length == 0 && typeof(MovementInputStore).GetMethod(method) == null, "真实内部入口而非公共接口");
            }

            Success(check, hook!);
            UninstalledRollback(check);
            Fault(check, hook!, 1);
            Fault(check, hook!, 2);
            InstalledRollback(check, hook!);
            NewGhostFault(check, hook!);
            Legacy(check);
        }

        private static T Read<T>(object source, string name)
        {
            return (T)source.GetType().GetField(name, privateInstance)!.GetValue(source)!;
        }

        private static void Invoke(MovementInputStore store, string name)
        {
            MethodInfo info = typeof(MovementInputStore).GetMethod(name, privateInstance)!;
            if (!info.IsAssembly)
            {
                throw new InvalidOperationException("Expected actual internal snapshot method.");
            }

            try
            {
                info.Invoke(store, null);
            }
            catch (TargetInvocationException error) when (error.InnerException != null)
            {
                ExceptionDispatchInfo.Capture(error.InnerException).Throw();
            }
        }

        private static bool Public(MovementInputStore store, EntityHandle handle, EntitySnapshot expected)
        {
            return store.TryGetPublished(handle, out EntitySnapshot value) && value == expected;
        }

        private static bool Latest(MovementInputStore store, EntityHandle handle, EntitySnapshot expected)
        {
            return store.TryGetLatest(handle, out EntitySnapshot value) && value == expected;
        }

        private static bool Raw(Dictionary<EntityHandle, EntitySnapshot> states, EntityHandle handle, EntitySnapshot expected)
        {
            return states.TryGetValue(handle, out EntitySnapshot value) && value == expected;
        }

        private static bool FirstBackup(Fixture fixture, EntityHandle handle, EntitySnapshot expected)
        {
            object? row = fixture.Backup[handle];
            return row != null && (bool)row.GetType().GetProperty("HadValue")!.GetValue(row)! &&
                (EntitySnapshot)row.GetType().GetProperty("Value")!.GetValue(row)! == expected;
        }

        private static bool NewBackup(Fixture fixture, EntityHandle handle)
        {
            object? row = fixture.Backup[handle];
            return row != null && !(bool)row.GetType().GetProperty("HadValue")!.GetValue(row)!;
        }

        private static bool Pending(MovementInputStore store, EntityHandle handle, MaintenanceReason reason, EntitySnapshot expected)
        {
            return store.TryGetPending(handle, out PendingMaintenance row) && row.Entity == handle &&
                row.Reason == reason && row.Alive && row.State == expected;
        }

        private static void Initial(Fixture fixture, Action<string, bool, string> check, string label)
        {
            check(label + ".INITIAL_EXACT", fixture.RestoreExact(), "已知非默认位姿/冷形状/计划/版本及三真实A01行");
        }

        private static EntitySnapshot MoveA(Fixture fixture)
        {
            return fixture.Old[0] with { Position = nextA, PoseVersion = 3 };
        }

        private static EntitySnapshot RotateA(Fixture fixture)
        {
            return MoveA(fixture) with { Orientation = turnZ, PoseVersion = 4 };
        }

        private static EntitySnapshot ShapeA(Fixture fixture)
        {
            return RotateA(fixture) with { Shape = bigA, ShapeVersion = 2 };
        }

        private static EntitySnapshot ShapeB(Fixture fixture)
        {
            return fixture.Old[1] with { Shape = bigB, ShapeVersion = 2 };
        }

        private static void StageThree(Fixture fixture, Action<string, bool, string> check, string label)
        {
            MovementInputStore store = fixture.Store;
            check(label + ".POSITION_ACCEPTED", store.SetPosition(fixture.A, nextA) == WriteStatus.Queued, "");
            check(label + ".POSITION_LATEST", Latest(store, fixture.A, MoveA(fixture)) &&
                Pending(store, fixture.A, MaintenanceReason.Position, MoveA(fixture)) && store.PendingCount == 1, "只增加PoseVersion");
            check(label + ".POSITION_PUBLIC_OLD", fixture.PublicOld() && FirstBackup(fixture, fixture.A, fixture.Old[0]), "");
            store.Commit();
            check(label + ".LOCAL1", fixture.LocalCleared(1) && fixture.PublicOld() &&
                Raw(fixture.Published, fixture.A, fixture.Old[0]) && FirstBackup(fixture, fixture.A, fixture.Old[0]), "");

            check(label + ".ORIENTATION_ACCEPTED", store.SetOrientation(fixture.A, turnZ) == WriteStatus.Queued, "");
            check(label + ".ORIENTATION_LATEST", Latest(store, fixture.A, RotateA(fixture)) &&
                Pending(store, fixture.A, MaintenanceReason.Orientation, RotateA(fixture)), "朝向单独推进PoseVersion，不变ShapeVersion");
            store.Commit();
            check(label + ".LOCAL2", fixture.LocalCleared(1) && fixture.PublicOld() &&
                FirstBackup(fixture, fixture.A, fixture.Old[0]), "同一柄保留首次旧值，不得改成上一局部提交");

            check(label + ".SHAPE_A_ACCEPTED", store.SetShape(fixture.A, bigA) == WriteStatus.Queued, "");
            check(label + ".SHAPE_B_ACCEPTED", store.SetShape(fixture.B, bigB) == WriteStatus.Queued, "");
            check(label + ".SHAPES_LATEST", Latest(store, fixture.A, ShapeA(fixture)) && Latest(store, fixture.B, ShapeB(fixture)) &&
                Pending(store, fixture.A, MaintenanceReason.Shape, ShapeA(fixture)) &&
                Pending(store, fixture.B, MaintenanceReason.Shape, ShapeB(fixture)) && store.PendingCount == 2, "形状、LocalCenter、半径、高度、版本完整");
            check(label + ".THIRD_UNTOUCHED", Latest(store, fixture.C, fixture.Old[2]) &&
                !store.TryGetPending(fixture.C, out _) && !fixture.Backup.Contains(fixture.C), "");
            store.Commit();
            check(label + ".LOCAL3", fixture.LocalCleared(2) && fixture.PublicOld() &&
                FirstBackup(fixture, fixture.A, fixture.Old[0]) && FirstBackup(fixture, fixture.B, fixture.Old[1]) &&
                Raw(fixture.Published, fixture.A, fixture.Old[0]) && Raw(fixture.Published, fixture.B, fixture.Old[1]),
                "两不同实体工作终值保留；真实published字典尚未写");
            check(label + ".IDENTITY_UNCHANGED", fixture.IdentityRows(), "A01已提交身份与行独立不变");
        }

        private static void Success(Action<string, bool, string> check, PropertyInfo hook)
        {
            const string Label = "P-I04.SUCCESS";
            Fixture fixture = new();
            Initial(fixture, check, Label);
            fixture.Begin();
            StageThree(fixture, check, Label);
            int writes = 0;
            HashSet<EntityHandle> seen = new();
            hook.SetValue(fixture.Store, (Action<EntityHandle>)(key =>
            {
                writes++;
                EntitySnapshot expected = key == fixture.A ? ShapeA(fixture) : ShapeB(fixture);
                check(Label + ".ACTUAL_WRITE_" + writes, (key == fixture.A || key == fixture.B) &&
                    seen.Add(key) && Raw(fixture.Published, key, expected) &&
                    Latest(fixture.Store, key, expected) && fixture.PublicOld(),
                    $"real published key {key.Slot} already written; all public reads retain old; count={writes}");
            }));
            Invoke(fixture.Store, "InstallSnapshotTransaction");
            hook.SetValue(fixture.Store, null);
            check(Label + ".INSTALLED_NOT_PUBLIC", writes == 2 && seen.SetEquals(new[] { fixture.A, fixture.B }) &&
                Raw(fixture.Published, fixture.A, ShapeA(fixture)) && Raw(fixture.Published, fixture.B, ShapeB(fixture)) &&
                fixture.PublicOld() && fixture.LocalCleared(2), "完整真实安装后仍读旧，禁止提前丢首写记录");
            Invoke(fixture.Store, "CompleteSnapshotTransaction");
            fixture.Store.EndTransaction();
            fixture.Store.Handles.Commit();
            check(Label + ".FINAL_ALL_FIELDS", Public(fixture.Store, fixture.A, ShapeA(fixture)) &&
                Public(fixture.Store, fixture.B, ShapeB(fixture)) && Latest(fixture.Store, fixture.A, ShapeA(fixture)) &&
                Latest(fixture.Store, fixture.B, ShapeB(fixture)), "只有Complete后才发布全部新值");
            check(Label + ".FINAL_C_AND_LOGS", fixture.EmptyLogs() && fixture.IdentityRows() &&
                Public(fixture.Store, fixture.C, fixture.Old[2]) && Latest(fixture.Store, fixture.C, fixture.Old[2]), "");
        }

        private static void UninstalledRollback(Action<string, bool, string> check)
        {
            const string Label = "N-I04.PRE_INSTALL_ABORT";
            Fixture fixture = new();
            Initial(fixture, check, Label);
            fixture.Begin();
            StageThree(fixture, check, Label);
            // 同一外层最后一个局部批尚未Commit，Abort必须一并清理。
            check(Label + ".UNCOMMITTED_LAST", fixture.Store.SetPosition(fixture.B, nextB) == WriteStatus.Queued &&
                fixture.Store.PendingCount == 1 && Latest(fixture.Store, fixture.B, ShapeB(fixture) with { Position = nextB, PoseVersion = 3 }), "");
            fixture.Store.AbortPending();
            fixture.Store.EndTransaction();
            check(Label + ".EXACT_ROLLBACK", fixture.RestoreExact(), "无Install时跨多个局部Commit恢复首次旧值");
        }

        private static void Fault(Action<string, bool, string> check, PropertyInfo hook, int failAt)
        {
            string label = "N-I04.INSTALL_FAULT_" + failAt;
            Fixture fixture = new();
            Initial(fixture, check, label);
            fixture.Begin();
            StageThree(fixture, check, label);
            // 第三条写为真实新柄；第二次故障必须留住尚未写的第三条记录。
            EntityHandle fresh = fixture.Store.Create(NewId, nextB, bigB, 9);
            EntitySnapshot freshExpected = new(nextB, Rotation.Identity, bigB, false, default, 1, 1);
            check(label + ".NEW_STAGED", fresh != default && NewBackup(fixture, fresh) &&
                Latest(fixture.Store, fresh, freshExpected) && !fixture.Store.TryGetPublished(fresh, out _) &&
                !fixture.Store.TryFindById(NewId, out _), "真正A01待创建身份及A03工作快照");
            fixture.Store.Commit();
            check(label + ".THREE_WRITESET", fixture.LocalCleared(3) && fixture.Published.Count == 3, "");
            int writes = 0;
            HashSet<EntityHandle> installed = new();
            bool injected = false;
            hook.SetValue(fixture.Store, (Action<EntityHandle>)(key =>
            {
                writes++;
                EntitySnapshot expected = key == fixture.A ? ShapeA(fixture) : key == fixture.B ? ShapeB(fixture) : freshExpected;
                check(label + ".WITNESS_" + writes, (key == fixture.A || key == fixture.B || key == fresh) &&
                    installed.Add(key) && Raw(fixture.Published, key, expected) && fixture.PublicOld() &&
                    !fixture.Store.TryGetPublished(fresh, out _),
                    $"actual post-write key={key.Slot} index={writes} published count={fixture.Published.Count}");
                if (writes == failAt)
                {
                    injected = true;
                    throw new InjectedSnapshotFailure();
                }
            }));
            bool propagated = false;
            try
            {
                Invoke(fixture.Store, "InstallSnapshotTransaction");
            }
            catch (InjectedSnapshotFailure)
            {
                propagated = true;
            }

            hook.SetValue(fixture.Store, null);
            check(label + ".REAL_FAULT", propagated && injected && writes == failAt &&
                installed.Count == failAt && fixture.PublicOld() && fixture.Backup.Count == 3 &&
                !fixture.Store.TryGetPublished(fresh, out _), $"actual fault after {writes} written keys, retained backup");
            check(label + ".EXACT_PREFIX", installed.Contains(fixture.A) &&
                installed.Contains(fixture.B) == (failAt == 2) && !installed.Contains(fresh) &&
                Raw(fixture.Published, fixture.A, ShapeA(fixture)) &&
                Raw(fixture.Published, fixture.B, failAt == 2 ? ShapeB(fixture) : fixture.Old[1]) &&
                !fixture.Published.ContainsKey(fresh), "真实前缀写入，不冒称尚未执行第三条");
            Invoke(fixture.Store, "RollbackSnapshotTransaction");
            fixture.Store.Handles.AbortPending();
            fixture.Store.EndTransaction();
            check(label + ".EXACT_OLD", fixture.RestoreExact() && !fixture.Store.TryGetPublished(fresh, out _) &&
                !fixture.Store.TryGetLatest(fresh, out _) && !fixture.Store.Handles.TryResolveWritable(fresh, out _) &&
                !fixture.Store.TryFindById(NewId, out _), "公开/工作/真实字典全部恢复，无新柄幽灵");
            Retry(fixture, check, label);
        }

        private static void InstalledRollback(Action<string, bool, string> check, PropertyInfo hook)
        {
            const string Label = "N-I04.FULL_INSTALL_ROLLBACK";
            Fixture fixture = new();
            Initial(fixture, check, Label);
            fixture.Begin();
            StageThree(fixture, check, Label);
            // A01生命周期仍由真实外层持有，I04只验A03删除恢复。
            check(Label + ".REMOVE_STAGED", fixture.Store.Handles.StageRemove(fixture.C) &&
                fixture.Store.Remove(fixture.C) == WriteStatus.Queued && !fixture.Store.TryGetLatest(fixture.C, out _) &&
                Public(fixture.Store, fixture.C, fixture.Old[2]), "真实旧键准备删除而公开旧值保留");
            fixture.Store.Commit();
            int writes = 0;
            bool removed = false;
            hook.SetValue(fixture.Store, (Action<EntityHandle>)(key =>
            {
                writes++;
                if (key == fixture.C)
                {
                    removed = !fixture.Published.ContainsKey(fixture.C) && Public(fixture.Store, fixture.C, fixture.Old[2]);
                }

                check(Label + ".WRITE_" + writes, fixture.PublicOld(), $"write/delete key={key.Slot}");
            }));
            Invoke(fixture.Store, "InstallSnapshotTransaction");
            hook.SetValue(fixture.Store, null);
            check(Label + ".INSTALLED_DELETE", writes == 3 && removed && fixture.Published.Count == 2 && fixture.PublicOld() &&
                !fixture.Published.ContainsKey(fixture.C) && FirstBackup(fixture, fixture.C, fixture.Old[2]), "实际删除后旧公开仍可见");
            fixture.Store.AbortPending();
            fixture.Store.EndTransaction();
            check(Label + ".EXACT_OLD", fixture.RestoreExact(), "完整安装后外层失败，实际已删除键也恢复");
            Retry(fixture, check, Label);
        }

        private static void NewGhostFault(Action<string, bool, string> check, PropertyInfo hook)
        {
            const string Label = "N-I04.NEW_KEY_WRITTEN";
            Fixture fixture = new();
            Initial(fixture, check, Label);
            fixture.Begin();
            EntityHandle added = fixture.Store.Handles.StageCreate(NewId, 12);
            EntitySnapshot initial = new(nextB, Rotation.Identity, bigB, false, default, 1, 1);
            check(Label + ".CREATE_RESERVED", added != default &&
                fixture.Store.CreateReserved(added, nextB, bigB) == WriteStatus.Queued &&
                NewBackup(fixture, added) && Latest(fixture.Store, added, initial), "真实已预留柄进入A03，不假造Handle");
            fixture.Store.Commit();
            check(Label + ".UPDATE_EXISTING", fixture.Store.SetPosition(fixture.A, nextA) == WriteStatus.Queued, "");
            fixture.Store.Commit();
            int writes = 0;
            bool newWritten = false;
            bool oldWritten = false;
            hook.SetValue(fixture.Store, (Action<EntityHandle>)(key =>
            {
                writes++;
                if (key == added)
                {
                    newWritten = Raw(fixture.Published, added, initial) &&
                        !fixture.Store.TryGetPublished(added, out _) && NewBackup(fixture, added);
                }
                else if (key == fixture.A)
                {
                    oldWritten = Raw(fixture.Published, fixture.A, MoveA(fixture)) && fixture.PublicOld();
                }

                if (writes == 2)
                {
                    throw new InjectedSnapshotFailure();
                }
            }));
            bool threw = false;
            try
            {
                Invoke(fixture.Store, "InstallSnapshotTransaction");
            }
            catch (InjectedSnapshotFailure)
            {
                threw = true;
            }

            hook.SetValue(fixture.Store, null);
            check(Label + ".REAL_NEW_AND_OLD", threw && writes == 2 && newWritten && oldWritten &&
                fixture.Published.Count == 4 && fixture.PublicOld() && !fixture.Store.TryGetPublished(added, out _),
                "增加后的真实字典已有新键，不能从公开读取；第二次实际写后抛错");
            fixture.Store.AbortPending();
            fixture.Store.EndTransaction();
            check(Label + ".NO_GHOST", fixture.RestoreExact() && !fixture.Published.ContainsKey(added) &&
                !fixture.Staged.ContainsKey(added) && !fixture.Store.TryGetLatest(added, out _) &&
                !fixture.Store.TryGetPublished(added, out _) && !fixture.Store.TryFindById(NewId, out _),
                "快照与真实A01状态均无幽灵");
            EntityHandle replacement = fixture.Store.Create(NewId, nextB, bigB, 12);
            check(Label + ".RETRY_NEW_ID", replacement != default && replacement != added &&
                !fixture.Store.Handles.TryResolveWritable(added, out _), "真实重新注册不复用失效柄");
            fixture.Store.Commit();
            check(Label + ".RETRY_NEW_PUBLIC", Public(fixture.Store, replacement, initial) &&
                !fixture.Store.TryGetPublished(added, out _) && fixture.Store.TryFindById(NewId, out EntityHandle current) &&
                current == replacement && fixture.Store.Handles.TryResolveCommitted(replacement, out int row) && row == 12 &&
                fixture.EmptyLogs(), "");
        }

        private static void Retry(Fixture fixture, Action<string, bool, string> check, string label)
        {
            fixture.Begin();
            check(label + ".RETRY_ACCEPTED", fixture.Store.SetPosition(fixture.A, nextA) == WriteStatus.Queued &&
                fixture.Store.SetShape(fixture.B, bigB) == WriteStatus.Queued &&
                Latest(fixture.Store, fixture.A, MoveA(fixture)) && Latest(fixture.Store, fixture.B, ShapeB(fixture)), "从失败前真实版本重新递增");
            fixture.Store.Commit();
            Invoke(fixture.Store, "InstallSnapshotTransaction");
            check(label + ".RETRY_OLD_BEFORE_COMPLETE", fixture.PublicOld(), "");
            Invoke(fixture.Store, "CompleteSnapshotTransaction");
            fixture.Store.EndTransaction();
            fixture.Store.Handles.Commit();
            check(label + ".RETRY_EXACT_NEW", Public(fixture.Store, fixture.A, MoveA(fixture)) &&
                Public(fixture.Store, fixture.B, ShapeB(fixture)) && Public(fixture.Store, fixture.C, fixture.Old[2]) &&
                fixture.IdentityRows() && fixture.EmptyLogs(), "正确完成，不继承失败轮姿态版本/朝向/形状");
        }

        private static void Legacy(Action<string, bool, string> check)
        {
            const string Label = "P-I04.LEGACY";
            Fixture fixture = new();
            Initial(fixture, check, Label);
            check(Label + ".STAGE", fixture.Store.SetPosition(fixture.A, nextA) == WriteStatus.Queued &&
                Latest(fixture.Store, fixture.A, MoveA(fixture)) && fixture.PublicOld(), "");
            fixture.Store.Commit();
            check(Label + ".ORDINARY_COMMIT", Public(fixture.Store, fixture.A, MoveA(fixture)) && fixture.EmptyLogs(), "");
            check(Label + ".SHAPE_STAGE", fixture.Store.SetShape(fixture.A, bigA) == WriteStatus.Queued, "");
            fixture.Store.AbortPending();
            check(Label + ".ORDINARY_ABORT", Public(fixture.Store, fixture.A, MoveA(fixture)) &&
                Latest(fixture.Store, fixture.A, MoveA(fixture)) && fixture.EmptyLogs(), "");
            fixture.Store.BeginTransaction();
            EntitySnapshot rotated = MoveA(fixture) with { Orientation = turnZ, PoseVersion = 4 };
            check(Label + ".OLD_TRANSACTION_STAGE", fixture.Store.SetOrientation(fixture.A, turnZ) == WriteStatus.Queued &&
                Public(fixture.Store, fixture.A, MoveA(fixture)), "");
            fixture.Store.Commit();
            check(Label + ".OLD_TRANSACTION_LOCAL_PUBLISH", Public(fixture.Store, fixture.A, rotated) &&
                Latest(fixture.Store, fixture.A, rotated) && fixture.EmptyLogs(), "旧BeginTransaction不启用snapshot，局部Commit仍即时公布");
            fixture.Store.EndTransaction();
            fixture.Store.Handles.Commit();
            check(Label + ".OLD_TRANSACTION_FINAL", fixture.IdentityRows() && Public(fixture.Store, fixture.A, rotated) &&
                Public(fixture.Store, fixture.B, fixture.Old[1]) && Public(fixture.Store, fixture.C, fixture.Old[2]), "");
        }
    }
}

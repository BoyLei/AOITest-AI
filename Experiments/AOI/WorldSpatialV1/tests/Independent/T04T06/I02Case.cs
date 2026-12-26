using System;
using System.Collections.Generic;
using System.Reflection;
using WorldSpatial.V1.Contracts;
using WorldSpatial.V1.Storage.Handles;

namespace WorldSpatial.T04T06.Independent
{
    /// <summary>独立 I02 真实 A01 业务映射安装及写后故障恢复，不调用 I03 密集行尾换或宿主 Tick。</summary>
    internal static class I02Case
    {
        private static readonly WorldSession owner = new(703, 91);

        /// <summary>用真实公共 Stage/Commit 建立三条已提交映射及本批变更，不模拟身份表。</summary>
        private sealed class Fixture
        {
            public Fixture()
            {
                Store = new EntityHandleStore(owner, 0);
                A = Store.StageCreate(101, 10);
                B = Store.StageCreate(102, 20);
                C = Store.StageCreate(103, 30);
                Store.Commit();
            }

            public EntityHandleStore Store { get; }
            public EntityHandle A { get; }
            public EntityHandle B { get; }
            public EntityHandle C { get; }
            public EntityHandle NewA { get; private set; }
            public EntityHandle NewB { get; private set; }

            public bool Stage()
            {
                bool removedA = Store.StageRemove(A);
                NewA = Store.StageCreate(201, 14);
                bool removedB = Store.StageRemove(B);
                NewB = Store.StageCreate(102, 24);
                bool remapped = Store.StageRemap(C, 34);
                return removedA && removedB && remapped &&
                    NewA.Owner == owner && NewA.Slot == A.Slot && NewA.Generation > A.Generation &&
                    NewB.Owner == owner && NewB.Slot == B.Slot && NewB.Generation > B.Generation &&
                    Written(Store, NewA, 14) && Written(Store, NewB, 24) && Written(Store, C, 34);
            }
        }

        internal static void Run(Action<string, bool, string> check)
        {
            ArgumentNullException.ThrowIfNull(check);
            var hook = typeof(EntityHandleStore).GetProperty("AfterCommitWrite",
                BindingFlags.Instance | BindingFlags.NonPublic);
            check("P-I02.REAL_TEST_COMPILE_HOOK", hook != null && hook.PropertyType == typeof(Action<string>) &&
                hook.SetMethod != null && hook.SetMethod.IsAssembly &&
                typeof(EntityHandleStore).GetProperty("AfterCommitWrite", BindingFlags.Instance | BindingFlags.Public) == null,
                "real conditional internal product hook; not public");
            var field = typeof(EntityHandleStore).GetField("committedById", BindingFlags.Instance | BindingFlags.NonPublic);
            check("P-I02.REAL_MAPPING_FIELD", field != null && field.FieldType == typeof(Dictionary<long, int>),
                "test-only observation of committed actual map writes");

            SameIdAndCrossIdSuccess(check);
            FailAfter("mapping-remove", "MAP_REMOVE", hook!, field!, check);
            FailAfter("mapping-add", "MAP_ADD", hook!, field!, check);
            FailAfter("slot-install", "SLOT_INSTALL", hook!, field!, check);
            InsertConflict(hook!, field!, check);
        }

        private static void SameIdAndCrossIdSuccess(Action<string, bool, string> check)
        {
            var fixture = new Fixture();
            CheckOldState(fixture, check, "P-I02.SUCCESS_SEED");
            check("P-I02.SUCCESS_STAGE", fixture.Stage(), "cross ID 101→201, sameID102 new generation, C staged row remap");
            CheckOldReadOnly(fixture, check, "P-I02.SUCCESS_BEFORE");
            fixture.Store.Commit();
            CheckInstalled(fixture, check, "N-I02.SUCCESS_INSTALL");

            // 代次上限1使同 ID 再创建必须换槽，不能仅通过同槽覆盖碰巧正确。
            var limited = new EntityHandleStore(owner, 0, 1);
            EntityHandle previous = limited.StageCreate(401, 7);
            EntityHandle neighbor = limited.StageCreate(402, 9);
            limited.Commit();
            check("P-I02.CROSS_SLOT_SEED", previous != default && neighbor != default &&
                Find(limited, 401, previous) && Committed(limited, previous, 7), "real initial map");
            check("P-I02.CROSS_SLOT_REMOVE", limited.StageRemove(previous), "remove exhausted original slot");
            EntityHandle current = limited.StageCreate(401, 8);
            check("P-I02.CROSS_SLOT_RESERVED", current.Owner == owner && current.Slot != previous.Slot &&
                current.Generation == 1 && Written(limited, current, 8) && Committed(limited, current, -1) &&
                Find(limited, 401, previous), "new slot reserved for same business ID");
            limited.Commit();
            check("N-I02.CROSS_SLOT_INSTALL", limited.Count == 2 && Find(limited, 401, current) &&
                Committed(limited, current, 8) && Written(limited, current, 8) &&
                Committed(limited, previous, -1) && Written(limited, previous, -1) &&
                Find(limited, 402, neighbor) && Committed(limited, neighbor, 9),
                "same ID mapped to new slot, old handle dead, untouched neighbor intact");
        }

        private static void FailAfter(string stage, string suffix, PropertyInfo hook, FieldInfo field,
            Action<string, bool, string> check)
        {
            var fixture = new Fixture();
            CheckOldState(fixture, check, "P-I02." + suffix + "_SEED");
            check("P-I02." + suffix + "_STAGE", fixture.Stage(), "real working mutations accepted");
            CheckOldReadOnly(fixture, check, "P-I02." + suffix + "_BEFORE");
            var mapping = (Dictionary<long, int>)field.GetValue(fixture.Store)!;
            var fault = new InvalidOperationException("I02 exact post-write fault " + stage);
            int hits = 0;
            bool observed = false;
            Action<string> afterWrite = actual =>
            {
                if (actual != stage)
                {
                    return;
                }

                hits++;
                if (stage == "mapping-remove")
                {
                    observed = !mapping.ContainsKey(101) && !mapping.ContainsKey(201) &&
                        Committed(fixture.Store, fixture.A, 10) && Committed(fixture.Store, fixture.B, 20);
                }
                else if (stage == "mapping-add")
                {
                    observed = !mapping.ContainsKey(101) && mapping.TryGetValue(201, out int slot) &&
                        slot == fixture.NewA.Slot && Committed(fixture.Store, fixture.A, 10) &&
                        Committed(fixture.Store, fixture.NewA, -1);
                }
                else
                {
                    int installed = (Committed(fixture.Store, fixture.NewA, 14) ? 1 : 0) +
                        (Committed(fixture.Store, fixture.NewB, 24) ? 1 : 0) +
                        (Committed(fixture.Store, fixture.C, 34) ? 1 : 0);
                    observed = installed == 1 && !mapping.ContainsKey(101) &&
                        mapping.TryGetValue(201, out int slot) && slot == fixture.NewA.Slot;
                }
                throw fault;
            };
            hook.SetValue(fixture.Store, afterWrite);
            bool thrown = false;
            try
            {
                fixture.Store.Commit();
            }
            catch (InvalidOperationException error) when (ReferenceEquals(error, fault))
            {
                thrown = true;
            }
            finally
            {
                hook.SetValue(fixture.Store, null);
            }

            check("P-I02." + suffix + "_ACTUAL_FAULT_HIT", thrown && hits == 1 && observed,
                "actual product map/slot already wrote before exact exception; not an unhit injection");
            CheckRollbackAndRetry(fixture, check, "N-I02.ROLLBACK_" + suffix);
        }

        private static void InsertConflict(PropertyInfo hook, FieldInfo field, Action<string, bool, string> check)
        {
            var fixture = new Fixture();
            CheckOldState(fixture, check, "P-I02.CONFLICT_SEED");
            check("P-I02.CONFLICT_STAGE", fixture.Stage(), "real working mutations accepted");
            CheckOldReadOnly(fixture, check, "P-I02.CONFLICT_BEFORE");
            var mapping = (Dictionary<long, int>)field.GetValue(fixture.Store)!;
            int injected = 0;
            bool actualRemoval = false;
            int successfulAdds = 0;
            Action<string> afterWrite = stage =>
            {
                if (stage == "mapping-remove")
                {
                    actualRemoval = !mapping.ContainsKey(101) && !mapping.ContainsKey(201) &&
                        Committed(fixture.Store, fixture.A, 10);
                    mapping.Add(201, fixture.C.Slot);
                    if (mapping.TryGetValue(201, out int wrong) && wrong == fixture.C.Slot &&
                        wrong != fixture.NewA.Slot)
                    {
                        injected++;
                    }
                }
                if (stage == "mapping-add")
                {
                    successfulAdds++;
                }
            };
            hook.SetValue(fixture.Store, afterWrite);
            string failure = "";
            try
            {
                fixture.Store.Commit();
            }
            catch (InvalidOperationException error)
            {
                failure = error.Message;
            }
            finally
            {
                hook.SetValue(fixture.Store, null);
            }

            check("P-I02.CONFLICT_ACTUAL_FAULT_HIT", actualRemoval && injected == 1 && successfulAdds == 0 &&
                failure == "Committed business identity insertion conflict.",
                "real touched-key mapping collision caused production TryAdd rejection, no synthetic throw");
            CheckRollbackAndRetry(fixture, check, "N-I02.ROLLBACK_CONFLICT");
        }

        private static void CheckOldReadOnly(Fixture fixture, Action<string, bool, string> check, string label)
        {
            check(label + ".MAP", fixture.Store.Count == 3 && Find(fixture.Store, 101, fixture.A) &&
                Find(fixture.Store, 102, fixture.B) && Find(fixture.Store, 103, fixture.C) &&
                Find(fixture.Store, 201, default), "old ID→handle mappings before commit");
            check(label + ".ROWS", Committed(fixture.Store, fixture.A, 10) &&
                Committed(fixture.Store, fixture.B, 20) && Committed(fixture.Store, fixture.C, 30) &&
                Committed(fixture.Store, fixture.NewA, -1) && Committed(fixture.Store, fixture.NewB, -1),
                "old committed rows remain readable");
        }

        private static void CheckOldState(Fixture fixture, Action<string, bool, string> check, string label)
        {
            check(label + ".MAP", fixture.Store.Count == 3 && Find(fixture.Store, 101, fixture.A) &&
                Find(fixture.Store, 102, fixture.B) && Find(fixture.Store, 103, fixture.C) &&
                Find(fixture.Store, 201, default), "exact original committed IDs");
            check(label + ".ROWS", Committed(fixture.Store, fixture.A, 10) &&
                Committed(fixture.Store, fixture.B, 20) && Committed(fixture.Store, fixture.C, 30) &&
                Written(fixture.Store, fixture.A, 10) && Written(fixture.Store, fixture.B, 20) &&
                Written(fixture.Store, fixture.C, 30), "exact old committed AND writable row bindings");
        }

        private static void CheckInstalled(Fixture fixture, Action<string, bool, string> check, string label)
        {
            check(label + ".MAP", fixture.Store.Count == 3 && Find(fixture.Store, 101, default) &&
                Find(fixture.Store, 201, fixture.NewA) && Find(fixture.Store, 102, fixture.NewB) &&
                Find(fixture.Store, 103, fixture.C), "actual final cross-ID/same-ID mappings");
            check(label + ".ROWS", Committed(fixture.Store, fixture.NewA, 14) &&
                Committed(fixture.Store, fixture.NewB, 24) && Committed(fixture.Store, fixture.C, 34) &&
                Written(fixture.Store, fixture.NewA, 14) && Written(fixture.Store, fixture.NewB, 24) &&
                Written(fixture.Store, fixture.C, 34), "actual new row identities installed");
            check(label + ".OLD_DEAD", Committed(fixture.Store, fixture.A, -1) &&
                Committed(fixture.Store, fixture.B, -1) && Written(fixture.Store, fixture.A, -1) &&
                Written(fixture.Store, fixture.B, -1) && !fixture.Store.StageRemove(fixture.A) &&
                !fixture.Store.StageRemove(fixture.B), "old generations permanently dead after successful install");
        }

        private static void CheckRollbackAndRetry(Fixture fixture, Action<string, bool, string> check, string label)
        {
            EntityHandle failedA = fixture.NewA;
            EntityHandle failedB = fixture.NewB;
            check(label + ".RESTORED", fixture.Store.Count == 3 &&
                Find(fixture.Store, 101, fixture.A) && Find(fixture.Store, 102, fixture.B) &&
                Find(fixture.Store, 103, fixture.C) && Find(fixture.Store, 201, default) &&
                Committed(fixture.Store, fixture.A, 10) && Committed(fixture.Store, fixture.B, 20) &&
                Committed(fixture.Store, fixture.C, 30) && Written(fixture.Store, fixture.A, 10) &&
                Written(fixture.Store, fixture.B, 20) && Written(fixture.Store, fixture.C, 30),
                "restored every original committed mapping and row, independent of touched-slot enumeration");
            CheckOldState(fixture, check, label);
            check(label + ".FAILED_DEAD", Committed(fixture.Store, failedA, -1) &&
                Committed(fixture.Store, failedB, -1) && Written(fixture.Store, failedA, -1) &&
                Written(fixture.Store, failedB, -1) && RecordedDead(fixture.Store, failedA) &&
                RecordedDead(fixture.Store, failedB) && !fixture.Store.StageRemove(failedA) &&
                !fixture.Store.StageRemove(failedB), "failed candidates and working records cleared");
            fixture.Store.Commit();
            CheckOldState(fixture, check, label + ".EMPTY_RETRY");
            check(label + ".RESTAGE", fixture.Stage(), "same operations accepted after actual rollback");
            check(label + ".NO_GENERATION_REWIND", fixture.NewA.Slot == failedA.Slot &&
                fixture.NewB.Slot == failedB.Slot && fixture.NewA.Generation > failedA.Generation &&
                fixture.NewB.Generation > failedB.Generation && Written(fixture.Store, failedA, -1) &&
                Written(fixture.Store, failedB, -1), "already issued generations not reused");
            fixture.Store.Commit();
            CheckInstalled(fixture, check, label + ".RETRY_INSTALLED");
        }

        private static bool Find(EntityHandleStore store, long id, EntityHandle expected)
        {
            bool found = store.TryFindById(id, out EntityHandle actual);
            return found == (expected != default) && actual == expected;
        }

        private static bool Committed(EntityHandleStore store, EntityHandle handle, int expected)
        {
            bool found = store.TryResolveCommitted(handle, out int actual);
            return found == (expected >= 0) && actual == expected;
        }

        private static bool Written(EntityHandleStore store, EntityHandle handle, int expected)
        {
            bool found = store.TryResolveWritable(handle, out int actual);
            return found == (expected >= 0) && actual == expected;
        }

        private static bool RecordedDead(EntityHandleStore store, EntityHandle handle)
        {
            return !store.TryResolveRecordedRow(handle, out int row) && row == -1;
        }
    }
}

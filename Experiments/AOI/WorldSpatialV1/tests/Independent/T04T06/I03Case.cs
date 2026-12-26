using System;
using System.Collections;
using System.Reflection;
using WorldSpatial.V1.Contracts;
using WorldSpatial.V1.Ports;
using WorldSpatial.V1.Storage.Handles;
using WorldSpatial.V1.Storage.Rows;

namespace WorldSpatial.T04T06.Independent
{
    /// <summary>独立验证实际密集行两次变更、逆序恢复及绑定的冷行；不建立世界事务或调度。</summary>
    internal static class I03Case
    {
        private static readonly WorldSession owner = new(903, 27);
        private static readonly BindingFlags privateInstance = BindingFlags.Instance | BindingFlags.NonPublic;
        private static readonly long[] ids = { 5101, 5102, 5103, 5104, 5105 };

        /// <summary>行事务不应访问姿态；本外部输入端口在被误读时直接失败。</summary>
        private sealed class NoPoseReader : ICommittedPoseReader
        {
            public bool TryRead(EntityHandle entity, out RealPose pose)
            {
                throw new InvalidOperationException("I03 must not read pose.");
            }
        }

        /// <summary>真实产品写后条件入口抛出的唯一故障类型。</summary>
        private sealed class InjectedRowFailure : Exception
        {
        }

        /// <summary>建立五个实际已提交实体及手写独立真值，反射只访问原产品引用。</summary>
        private sealed class Fixture
        {
            public Fixture()
            {
                Store = new DynamicRowStore(owner, new NoPoseReader(), 0);
                Handles = Field<EntityHandleStore>(Store, "handles");
                Rows = Field<DenseHandleRows>(Store, "hotRows");
                ColdRecords = Field<IDictionary>(Store, "coldRows");
                Original = new EntityHandle[5];
                ExpectedCold = new ColdShapeRow[5];
                for (int i = 0; i < Original.Length; i++)
                {
                    ShapeConfig shape = Shape(i + 1);
                    EntityHandle handle = Store.Create(ids[i], shape);
                    Original[i] = handle;
                    ExpectedCold[i] = new ColdShapeRow(handle, shape, 1);
                }
            }

            public DynamicRowStore Store { get; }
            public EntityHandleStore Handles { get; }
            public DenseHandleRows Rows { get; }
            public IDictionary ColdRecords { get; }
            public EntityHandle[] Original { get; }
            public ColdShapeRow[] ExpectedCold { get; }

            public EntityHandle A => Original[0];
            public EntityHandle B => Original[1];
            public EntityHandle C => Original[2];
            public EntityHandle D => Original[3];
            public EntityHandle E => Original[4];

            public void UpdateE(Action<string, bool, string> check, string label)
            {
                ShapeConfig shape = Shape(17);
                check(label, Store.SetShape(E, shape) == WriteStatus.Queued, "update E via actual cold store");
                ExpectedCold[4] = new ColdShapeRow(E, shape, ExpectedCold[4].ShapeVersion + 1);
            }
        }

        internal static void Run(Action<string, bool, string> check)
        {
            ArgumentNullException.ThrowIfNull(check);
            PropertyInfo? rowHook = typeof(DenseHandleRows).GetProperty("AfterRowWrite", privateInstance);
            PropertyInfo? identityHook = typeof(EntityHandleStore).GetProperty("AfterCommitWrite", privateInstance);
            check("P-I03.CONDITIONAL_INTERNAL_HOOKS", IsInternalHook(rowHook) && IsInternalHook(identityHook) &&
                typeof(DenseHandleRows).GetProperty("AfterRowWrite", BindingFlags.Instance | BindingFlags.Public) == null,
                "actual test symbol only; ordinary build checked separately");
            Success(check, rowHook!);
            SecondSwapRollback(check, rowHook!);
            DirectRemoveRollback(check, identityHook!);
            DirectAppendRollback(check, rowHook!);
        }

        private static ShapeConfig Shape(int ordinal)
        {
            return new ShapeConfig(ShapeKind.Box, new Position(ordinal * 0.1, 0, -ordinal * 0.2),
                new Position(ordinal + 1, ordinal + 2, ordinal + 3), 0, 0);
        }

        private static T Field<T>(object source, string name)
        {
            return (T)source.GetType().GetField(name, privateInstance)!.GetValue(source)!;
        }

        private static bool IsInternalHook(PropertyInfo? hook)
        {
            return hook?.PropertyType == typeof(Action<string>) && hook.SetMethod?.IsAssembly == true;
        }

        private static void RowTransaction(DenseHandleRows rows, string method)
        {
            MethodInfo info = typeof(DenseHandleRows).GetMethod(method, privateInstance)!;
            if (!info.IsAssembly)
            {
                throw new InvalidOperationException("Expected actual internal row transaction method.");
            }
            info.Invoke(rows, null);
        }

        private static bool RowOrder(DenseHandleRows rows, params EntityHandle[] expected)
        {
            if (rows.Count != expected.Length)
            {
                return false;
            }
            for (int i = 0; i < expected.Length; i++)
            {
                if (rows[i] != expected[i])
                {
                    return false;
                }
            }
            return true;
        }

        private static bool Writable(Fixture fixture, EntityHandle handle, int expectedRow)
        {
            return fixture.Handles.TryResolveWritable(handle, out int row) && row == expectedRow;
        }

        private static bool Committed(Fixture fixture, EntityHandle handle, int expectedRow)
        {
            return fixture.Handles.TryResolveCommitted(handle, out int row) && row == expectedRow;
        }

        /// <summary>逐行验证物理热表、提交映射、反向映射、冷体型及版本，拒绝失效身份。</summary>
        private static void CheckState(Fixture fixture, EntityHandle[] expected, string label,
            Action<string, bool, string> check)
        {
            check(label + ".COUNT", fixture.Store.Count == expected.Length && fixture.Handles.Count == expected.Length &&
                RowOrder(fixture.Rows, expected), "dense row order and committed count");
            for (int i = 0; i < expected.Length; i++)
            {
                EntityHandle handle = expected[i];
                check(label + ".INDEX." + i, fixture.Store.TryGetHotAt(i, out HotRow forward) &&
                    forward == new HotRow(handle, i) && fixture.Store.TryGetHot(handle, out HotRow reverse) &&
                    reverse == forward && Committed(fixture, handle, i) && Writable(fixture, handle, i),
                    "actual forward/reverse row and both identity maps");
            }
            check(label + ".OUTSIDE", !fixture.Store.TryGetHotAt(-1, out _) &&
                !fixture.Store.TryGetHotAt(expected.Length, out _), "valid row span only");
            for (int i = 0; i < fixture.Original.Length; i++)
            {
                EntityHandle handle = fixture.Original[i];
                int index = Array.IndexOf(expected, handle);
                if (index >= 0)
                {
                    check(label + ".ID." + i, fixture.Store.TryFindById(ids[i], out EntityHandle found) && found == handle &&
                        fixture.Store.TryGetCold(handle, out ColdShapeRow cold) && cold == fixture.ExpectedCold[i],
                        "original business key and exact shape/version");
                }
                else
                {
                    check(label + ".ABSENT." + i, !fixture.Store.TryFindById(ids[i], out _) &&
                        !fixture.Store.TryGetHot(handle, out _) && !fixture.Store.TryGetCold(handle, out _) &&
                        !fixture.Handles.TryResolveCommitted(handle, out _) && !fixture.Handles.TryResolveWritable(handle, out _),
                        "removed identity cannot resolve by key, row or cold lookup");
                }
            }
        }

        private static void Success(Action<string, bool, string> check, PropertyInfo rowHook)
        {
            var fixture = new Fixture();
            CheckState(fixture, fixture.Original, "P-I03.SEED", check);
            var phases = new System.Collections.Generic.List<string>();
            rowHook.SetValue(fixture.Rows, (Action<string>)phases.Add);
            long reads = fixture.Store.ColdShapeReads;
            check("P-I03.REMOVE_B", fixture.Store.Remove(fixture.B) == WriteStatus.Queued, "middle B replaced by E");
            check("N-I03.SUCCESS_FIRST_REMAP", RowOrder(fixture.Rows, fixture.A, fixture.E, fixture.C, fixture.D) &&
                Committed(fixture, fixture.E, 1), "E must now resolve to the B hole");
            check("P-I03.REMOVE_D", fixture.Store.Remove(fixture.D) == WriteStatus.Queued, "D now actually final row");
            check("P-I03.SUCCESS_REAL_PHASES", phases.Count == 2 && phases[0] == "remove-swap" &&
                phases[1] == "remove-tail" && fixture.Rows.TailSwaps == 1 && fixture.Rows.RemapFailures == 0,
                "two different real deletion paths; no fabricated second swap");
            check("P-I03.COLD_UNTOUCHED_DURING_REMOVE", reads == fixture.Store.ColdShapeReads &&
                fixture.ColdRecords.Count == 3 && !fixture.ColdRecords.Contains(fixture.B) &&
                !fixture.ColdRecords.Contains(fixture.D), "remove does not materialize or move remaining cold shapes");
            fixture.UpdateE(check, "P-I03.UPDATE_E");
            CheckState(fixture, new[] {fixture.A, fixture.E, fixture.C}, "P-I03.SUCCESS", check);
            rowHook.SetValue(fixture.Rows, null);
        }

        private static void SecondSwapRollback(Action<string, bool, string> check, PropertyInfo rowHook)
        {
            var fixture = new Fixture();
            fixture.UpdateE(check, "P-I03.ROLLBACK_PREEXISTING_VERSION");
            CheckState(fixture, fixture.Original, "P-I03.ROLLBACK_SEED", check);
            long coldReads = fixture.Store.ColdShapeReads;
            int swaps = 0;
            rowHook.SetValue(fixture.Rows, (Action<string>)(phase =>
            {
                check("P-I03.ACTUAL_SWAP_PHASE." + swaps, phase == "remove-swap", "actual write completed");
                swaps++;
                if (swaps == 1)
                {
                    check("P-I03.ACTUAL_FIRST_SWAP", RowOrder(fixture.Rows, fixture.A, fixture.E, fixture.C, fixture.D) &&
                        Writable(fixture, fixture.E, 1) && Committed(fixture, fixture.E, 4) &&
                        !fixture.Handles.TryResolveWritable(fixture.B, out _), "first hole replaced; committed row still old");
                }
                else if (swaps == 2)
                {
                    check("P-I03.ACTUAL_SECOND_SWAP", RowOrder(fixture.Rows, fixture.A, fixture.E, fixture.D) &&
                        Writable(fixture, fixture.D, 2) && Committed(fixture, fixture.D, 3) &&
                        !fixture.Handles.TryResolveWritable(fixture.C, out _) && fixture.Rows.TailSwaps == 2,
                        "second physical hole and tail already written; I02 mapping still committed");
                    throw new InjectedRowFailure();
                }
            }));
            RowTransaction(fixture.Rows, "BeginRowTransaction");
            bool fault = false;
            try
            {
                check("P-I03.STAGE_FIRST_DELETE", fixture.Handles.StageRemove(fixture.B) &&
                    fixture.Rows.TryRemove(fixture.B, 1), "actual first delete");
                check("P-I03.STAGE_SECOND_DELETE", fixture.Handles.StageRemove(fixture.C), "actual second delete stage");
                fixture.Rows.TryRemove(fixture.C, 2);
            }
            catch (InjectedRowFailure)
            {
                fault = true;
            }
            check("P-I03.SECOND_SWAP_FAULT", fault && swaps == 2 && fixture.Handles.Count == 5 &&
                fixture.Rows.Count == 3 && fixture.Store.ColdShapeReads == coldReads && fixture.ColdRecords.Count == 5,
                "failure demonstrably after two actual mutations, not a no-op");
            RowTransaction(fixture.Rows, "RollbackRowTransaction");
            fixture.Handles.AbortPending();
            rowHook.SetValue(fixture.Rows, null);
            check("N-I03.SECOND_SWAP_ROLLBACK_ROWS", RowOrder(fixture.Rows, fixture.Original),
                "must restore both holes and tails, in original order");
            check("N-I03.SECOND_SWAP_ROLLBACK_COUNTS", fixture.Rows.TailSwaps == 0 &&
                fixture.Rows.RemapFailures == 0 && fixture.ColdRecords.Count == 5,
                "count, counters and cold cardinality restored");
            CheckState(fixture, fixture.Original, "P-I03.RESTORED", check);

            // 对真正第二次删除的错误孔洞索引应拒绝，先前写入可以撤销。
            RowTransaction(fixture.Rows, "BeginRowTransaction");
            check("P-I03.REJECT_FIRST_SWAP", fixture.Handles.StageRemove(fixture.B) && fixture.Rows.TryRemove(fixture.B, 1),
                "previous write applied");
            check("P-I03.REJECT_WRONG_HOLE", !fixture.Rows.TryRemove(fixture.C, 3) &&
                RowOrder(fixture.Rows, fixture.A, fixture.E, fixture.C, fixture.D) && fixture.Rows.TailSwaps == 1,
                "second wrong hole rejected without altering row");
            RowTransaction(fixture.Rows, "RollbackRowTransaction");
            fixture.Handles.AbortPending();
            CheckState(fixture, fixture.Original, "P-I03.REJECT_RESTORED", check);
            check("P-I03.REJECT_COUNTERS", fixture.Rows.TailSwaps == 0 && fixture.Rows.RemapFailures == 0,
                "reject restores diagnostic counters");

            // 同一行事务重试；身份提交与行确认分别真实执行。外层仍不负责冷行清理。
            RowTransaction(fixture.Rows, "BeginRowTransaction");
            check("P-I03.RETRY_B", fixture.Handles.StageRemove(fixture.B) && fixture.Rows.TryRemove(fixture.B, 1),
                "first swap again");
            check("P-I03.RETRY_C", fixture.Handles.StageRemove(fixture.C) && fixture.Rows.TryRemove(fixture.C, 2),
                "second swap again");
            fixture.Handles.Commit();
            RowTransaction(fixture.Rows, "CompleteRowTransaction");
            check("P-I03.RETRY_COUNTERS", fixture.Rows.TailSwaps == 2 && fixture.Rows.RemapFailures == 0,
                "successful counters retained");
            CheckState(fixture, new[] {fixture.A, fixture.E, fixture.D}, "P-I03.RETRY", check);
        }

        private static void DirectRemoveRollback(Action<string, bool, string> check, PropertyInfo identityHook)
        {
            var fixture = new Fixture();
            fixture.UpdateE(check, "P-I03.DIRECT_UPDATE_E");
            bool hit = false;
            identityHook.SetValue(fixture.Handles, (Action<string>)(phase =>
            {
                if (phase == "mapping-remove")
                {
                    hit = true;
                    check("P-I03.DIRECT_ACTUAL_ROW_AND_MAPPING_WRITE", RowOrder(fixture.Rows, fixture.A, fixture.E, fixture.C, fixture.D) &&
                        !fixture.Store.TryFindById(ids[1], out _) && fixture.ColdRecords.Contains(fixture.B),
                        "identity map removal follows actual row swap, preceding cold erase");
                    throw new InjectedRowFailure();
                }
            }));
            bool fault = false;
            try
            {
                fixture.Store.Remove(fixture.B);
            }
            catch (InjectedRowFailure)
            {
                fault = true;
            }
            check("P-I03.DIRECT_REMOVE_PROPAGATES", hit && fault, "actual public Remove reaches and propagates identity write fault");
            identityHook.SetValue(fixture.Handles, null);
            CheckState(fixture, fixture.Original, "P-I03.DIRECT_REMOVE_RESTORED", check);
            check("P-I03.DIRECT_REMOVE_RETRY", fixture.Store.Remove(fixture.B) == WriteStatus.Queued &&
                fixture.Rows.TailSwaps == 1 && fixture.ColdRecords.Count == 4 && !fixture.ColdRecords.Contains(fixture.B),
                "real public completion after prior failure");
            CheckState(fixture, new[] {fixture.A, fixture.E, fixture.C, fixture.D}, "P-I03.DIRECT_REMOVE_DONE", check);
        }

        private static void DirectAppendRollback(Action<string, bool, string> check, PropertyInfo rowHook)
        {
            var fixture = new Fixture();
            EntityHandle failed = default;
            rowHook.SetValue(fixture.Rows, (Action<string>)(phase =>
            {
                failed = fixture.Rows[5];
                check("P-I03.DIRECT_APPEND_WRITE", phase == "append" && failed.Owner == owner &&
                    fixture.Rows.Count == 6 && fixture.ColdRecords.Count == 6 &&
                    fixture.ColdRecords.Contains(failed) && Writable(fixture, failed, 5) &&
                    !fixture.Handles.TryResolveCommitted(failed, out _), "actual hot and cold added before identity commit");
                throw new InjectedRowFailure();
            }));
            bool fault = false;
            try
            {
                fixture.Store.Create(5199, Shape(29));
            }
            catch (InjectedRowFailure)
            {
                fault = true;
            }
            rowHook.SetValue(fixture.Rows, null);
            check("P-I03.DIRECT_APPEND_FAULT", fault && failed != default, "actual append fault propagated");
            CheckState(fixture, fixture.Original, "P-I03.DIRECT_APPEND_RESTORED", check);
            check("P-I03.NO_COLD_GHOST", fixture.ColdRecords.Count == 5 && !fixture.ColdRecords.Contains(failed) &&
                !fixture.Store.TryFindById(5199, out _) && !fixture.Handles.TryResolveWritable(failed, out _),
                "unpublished candidate removed from physical cold store and identity mapping");
            ShapeConfig shape = Shape(29);
            EntityHandle retry = fixture.Store.Create(5199, shape);
            check("P-I03.APPEND_RETRY", retry != default && retry != failed && retry.Slot == failed.Slot &&
                retry.Generation > failed.Generation && fixture.Rows.Count == 6 && fixture.Handles.Count == 6 &&
                fixture.Rows[5] == retry && fixture.Store.TryFindById(5199, out EntityHandle found) && found == retry &&
                fixture.Store.TryGetCold(retry, out ColdShapeRow cold) && cold == new ColdShapeRow(retry, shape, 1),
                "retry appends fresh generation, actual cold shape retained");
        }
    }
}

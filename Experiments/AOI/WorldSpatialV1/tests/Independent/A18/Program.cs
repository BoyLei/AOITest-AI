using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using WorldSpatial.V1.Contracts;
using WorldSpatial.V1.Ports;
using WorldSpatial.V1.Publication;

namespace Independent.A18
{
    /// <summary>故障注入格成员存储：在不改变公开契约的前提下于写操作前注入查询、异常或重入。</summary>
    internal sealed class FaultStore : ICellMembershipStore
    {
        private readonly MembershipBuckets inner = new();
        private readonly List<Action<string, CellKey, EntityHandle>> hooks = new();

        public void AddHook(Action<string, CellKey, EntityHandle> hook)
        {
            hooks.Add(hook);
        }

        public void ClearHooks()
        {
            hooks.Clear();
        }

        public void Add(CellKey cell, EntityHandle entity)
        {
            foreach (Action<string, CellKey, EntityHandle> hook in hooks.ToArray())
            {
                hook("Add", cell, entity);
            }

            inner.Add(cell, entity);
        }

        public void Remove(CellKey cell, EntityHandle entity)
        {
            foreach (Action<string, CellKey, EntityHandle> hook in hooks.ToArray())
            {
                hook("Remove", cell, entity);
            }

            inner.Remove(cell, entity);
        }

        public bool Contains(CellKey cell, EntityHandle entity)
        {
            return inner.Contains(cell, entity);
        }

        public int Count(CellKey cell)
        {
            return inner.Count(cell);
        }

        public int CopyMembers(CellKey cell, Span<EntityHandle> destination)
        {
            return inner.CopyMembers(cell, destination);
        }
    }

    /// <summary>独立快照真值：仅在预期提交成功时按手算结果更新，不读取产品内部成员。</summary>
    internal sealed class SnapshotModel
    {
        private readonly Dictionary<CellKey, HashSet<EntityHandle>> cells = new();

        public void Set(CellKey cell, EntityHandle entity, bool present)
        {
            if (present)
            {
                if (!cells.TryGetValue(cell, out HashSet<EntityHandle>? members))
                {
                    members = new HashSet<EntityHandle>();
                    cells.Add(cell, members);
                }

                members.Add(entity);
                return;
            }

            if (cells.TryGetValue(cell, out HashSet<EntityHandle>? existing))
            {
                existing.Remove(entity);
                if (existing.Count == 0)
                {
                    cells.Remove(cell);
                }
            }
        }

        public int Count(CellKey cell)
        {
            return cells.TryGetValue(cell, out HashSet<EntityHandle>? members) ? members.Count : 0;
        }

        public string Members(CellKey cell)
        {
            if (!cells.TryGetValue(cell, out HashSet<EntityHandle>? members))
            {
                return string.Empty;
            }

            return string.Join(";", members.Select(m => m.Slot + ":" + m.Generation).OrderBy(s => s, StringComparer.Ordinal));
        }
    }

    /// <summary>A18 独立几何执行席：以独立真值和故障注入核查事务隔离、失败回滚、回调重入与游标断版。</summary>
    internal static class Program
    {
        private static readonly WorldSession own = new(11, 1);
        private static readonly WorldSession otherWorld = new(12, 1);
        private static readonly ObserverHandle obsA = new(own, 0, 1);
        private static readonly ObserverHandle obsB = new(own, 1, 1);
        private static readonly ObserverHandle obsC = new(own, 2, 1);
        private static readonly EntityHandle e1 = new(own, 2, 7);
        private static readonly EntityHandle e2 = new(own, 5, 3);
        private static readonly CellKey c0 = new(IndexLayer.Fine, 0, 0);
        private static readonly CellKey c1 = new(IndexLayer.Fine, 1, 0);
        private static readonly CellKey c2 = new(IndexLayer.Fine, 2, 0);
        private static readonly CellKey c3 = new(IndexLayer.Fine, 3, 0);
        private static readonly CellKey c4 = new(IndexLayer.Coarse, 2, 0);
        private static readonly CellKey c5 = new(IndexLayer.Static, -1, 3);
        private static readonly CellKey c6 = new(IndexLayer.Large, 0, 0);
        private static readonly CellKey c9 = new(IndexLayer.Fine, 9, 9);

        private static int checks;
        private static int failures;
        private static string firstError = string.Empty;

        private static void Expect<T>(string label, T expected, T actual)
        {
            checks++;
            bool ok = EqualityComparer<T>.Default.Equals(expected, actual);
            if (!ok && firstError.Length == 0)
            {
                failures++;
                firstError = label + ": expected=" + expected + " actual=" + actual;
            }
            else if (!ok)
            {
                failures++;
            }

            Console.WriteLine(JsonSerializer.Serialize(new { kind = "assert", id = label, expected, actual, ok }));
        }

        private static void AssertTrue(string label, bool condition)
        {
            Expect(label, true, condition);
        }

        private static TException? ExpectThrows<TException>(string label, Action action) where TException : Exception
        {
            try
            {
                action();
                Expect(label, typeof(TException).Name, "no-exception");
                return null;
            }
            catch (TException error)
            {
                Expect(label, typeof(TException).Name, error.GetType().Name);
                return error;
            }
            catch (Exception other)
            {
                Expect(label, typeof(TException).Name, other.GetType().Name);
                return null;
            }
        }

        private static CellDelta Delta(EntityHandle entity, CellKey cell, bool added)
        {
            return new CellDelta(entity, cell, added);
        }

        private static string DeltasKey(IEnumerable<CellDelta> deltas)
        {
            return string.Join("|", deltas.Select(d =>
                d.Cell.Layer + ":" + d.Cell.X + ":" + d.Cell.Z + "/" + d.Entity.Slot + ":" + d.Entity.Generation + "/" + d.Added)
                .OrderBy(s => s, StringComparer.Ordinal));
        }

        private static void ExpectCell(string label, SpatialPublication publication, SnapshotModel model, CellKey cell)
        {
            Span<EntityHandle> buffer = stackalloc EntityHandle[8];
            ReadCount result = publication.ReadCell(cell, buffer);
            Expect(label + ".status", ReadStatus.Complete, result.Status);
            Expect(label + ".version", publication.PublishedVersion, result.Version);
            Expect(label + ".count", model.Count(cell), result.Written);
            string actual = string.Join(";", buffer.Slice(0, result.Written).ToArray().Select(m => m.Slot + ":" + m.Generation).OrderBy(s => s, StringComparer.Ordinal));
            Expect(label + ".members", model.Members(cell), actual);
        }

        /// <summary>场景 1：删旧/加新之间注入外部查询，读者只能见上次完整批；提交一次才见多层全格。</summary>
        private static void CaseMidMigrationIsolation()
        {
            var primary = new FaultStore();
            var secondary = new FaultStore();
            var publication = new SpatialPublication(own, primary, secondary);
            var model = new SnapshotModel();

            Expect("ISO.base.stage1", WriteStatus.Queued, publication.Stage(Delta(e1, c0, true)));
            Expect("ISO.base.stage2", WriteStatus.Queued, publication.Stage(Delta(e2, c5, true)));
            Expect("ISO.base.commit", PublishStatus.Published, publication.Commit());
            Expect("ISO.base.version", 1L, publication.PublishedVersion);
            model.Set(c0, e1, true);
            model.Set(c5, e2, true);
            ExpectCell("ISO.base.c0", publication, model, c0);
            ExpectCell("ISO.base.c5", publication, model, c5);
            Expect("ISO.registerA", WriteStatus.Queued, publication.RegisterObserver(obsA));
            Expect("ISO.registerB", WriteStatus.Queued, publication.RegisterObserver(obsB));

            int hooksFired = 0;
            Action<string, CellKey, EntityHandle> probe = (op, cell, entity) =>
            {
                // 仅在当前版本仍为 1 时触发，确保发生在 ApplyPending 的删旧/加新之间而非交换后的同步。
                if (op != "Add" || cell != c1 || entity != e1 || publication.PublishedVersion != 1 || hooksFired != 0)
                {
                    return;
                }

                hooksFired++;
                Span<EntityHandle> buffer = stackalloc EntityHandle[8];
                ReadCount oldRead = publication.ReadCell(c0, buffer);
                Expect("ISO.mid.version", 1L, publication.PublishedVersion);
                Expect("ISO.mid.status", ReadStatus.Complete, oldRead.Status);
                Expect("ISO.mid.oldCellCount", 1, oldRead.Written);
                Expect("ISO.mid.oldCellEntity", e1, buffer[0]);
                Expect("ISO.mid.oldContains", true, publication.Contains(c0, e1));
                Expect("ISO.mid.newContains", false, publication.Contains(c1, e1));
                Expect("ISO.mid.staticContains", true, publication.Contains(c5, e2));
                Expect("ISO.mid.coarseContains", false, publication.Contains(c4, e1));
            };
            primary.AddHook(probe);
            secondary.AddHook(probe);

            // 同批删旧格 c0、加新格 c1 与跨层 c4/c6；工作副本 Add 钩子在提交前做外部读。
            Expect("ISO.move.rmOld", WriteStatus.Queued, publication.Stage(Delta(e1, c0, false)));
            Expect("ISO.move.addNew", WriteStatus.Queued, publication.Stage(Delta(e1, c1, true)));
            Expect("ISO.move.addCoarse", WriteStatus.Queued, publication.Stage(Delta(e1, c4, true)));
            Expect("ISO.move.addLarge", WriteStatus.Queued, publication.Stage(Delta(e2, c6, true)));
            Expect("ISO.move.commit", PublishStatus.Published, publication.Commit());
            Expect("ISO.move.probeFired", 1, hooksFired);
            Expect("ISO.move.version", 2L, publication.PublishedVersion);
            model.Set(c0, e1, false);
            model.Set(c1, e1, true);
            model.Set(c4, e1, true);
            model.Set(c6, e2, true);
            ExpectCell("ISO.after.c0", publication, model, c0);
            ExpectCell("ISO.after.c1", publication, model, c1);
            ExpectCell("ISO.after.c4", publication, model, c4);
            ExpectCell("ISO.after.c5", publication, model, c5);
            ExpectCell("ISO.after.c6", publication, model, c6);
            ExpectCell("ISO.repeat.c1", publication, model, c1);

            CellDelta[] expected =
            {
                Delta(e1, c0, false),
                Delta(e1, c1, true),
                Delta(e1, c4, true),
                Delta(e2, c6, true)
            };
            Span<CellDelta> consumed = stackalloc CellDelta[8];
            ObserverConsumeResult ca = publication.ConsumeObserver(obsA, consumed);
            Expect("ISO.consumeA.status", ObserverConsumeStatus.Delivered, ca.Status);
            Expect("ISO.consumeA.cursor", 2L, ca.CursorAfter);
            Expect("ISO.consumeA.deltas", DeltasKey(expected), DeltasKey(consumed.Slice(0, ca.Written).ToArray()));
            ObserverConsumeResult cb = publication.ConsumeObserver(obsB, consumed);
            Expect("ISO.consumeB.status", ObserverConsumeStatus.Delivered, cb.Status);
            Expect("ISO.consumeB.cursor", 2L, cb.CursorAfter);
            Expect("ISO.consumeB.deltas", DeltasKey(expected), DeltasKey(consumed.Slice(0, cb.Written).ToArray()));
        }

        /// <summary>场景 2：工作副本写失败回滚、Abort 不泄漏与后续正常提交。</summary>
        private static void CaseWorkingFailureRollback()
        {
            var primary = new FaultStore();
            var secondary = new FaultStore();
            var publication = new SpatialPublication(own, primary, secondary);
            var model = new SnapshotModel();
            Expect("RB.base.commit", PublishStatus.Published, StageCommit(publication, Delta(e1, c0, true)));
            model.Set(c0, e1, true);

            int thrown = 0;
            Action<string, CellKey, EntityHandle> inject = (op, cell, entity) =>
            {
                if (op == "Add" && cell == c1 && entity == e1 && publication.PublishedVersion == 1 && thrown == 0)
                {
                    thrown++;
                    throw new InvalidOperationException("injected working failure");
                }
            };
            primary.AddHook(inject);
            secondary.AddHook(inject);
            publication.Stage(Delta(e1, c0, false));
            publication.Stage(Delta(e1, c1, true));
            publication.Stage(Delta(e2, c2, true));
            InvalidOperationException? error = ExpectThrows<InvalidOperationException>("RB.commit.throws", () => publication.Commit());
            Expect("RB.error.message", "injected working failure", error?.Message);
            Expect("RB.version", 1L, publication.PublishedVersion);
            ExpectCell("RB.c0", publication, model, c0);
            ExpectCell("RB.c1", publication, model, c1);
            ExpectCell("RB.c2", publication, model, c2);
            secondary.ClearHooks();

            // 回滚后重试同一批：工作副本已与已提交副本一致，提交应得到三条净差。
            publication.Stage(Delta(e1, c0, false));
            publication.Stage(Delta(e1, c1, true));
            publication.Stage(Delta(e2, c2, true));
            Expect("RB.retry", PublishStatus.Published, publication.Commit());
            Expect("RB.retry.version", 2L, publication.PublishedVersion);
            model.Set(c0, e1, false);
            model.Set(c1, e1, true);
            model.Set(c2, e2, true);
            ExpectCell("RB.retry.c0", publication, model, c0);
            ExpectCell("RB.retry.c1", publication, model, c1);
            ExpectCell("RB.retry.c2", publication, model, c2);

            publication.Stage(Delta(e1, c3, true));
            publication.Stage(Delta(e1, c1, false));
            publication.AbortPending();
            Expect("RB.abort.commit", PublishStatus.Unchanged, publication.Commit());
            Expect("RB.abort.version", 2L, publication.PublishedVersion);
            ExpectCell("RB.abort.c1", publication, model, c1);
            ExpectCell("RB.abort.c3", publication, model, c3);
            Expect("RB.next", PublishStatus.Published, StageCommit(publication, Delta(e1, c3, true)));
            Expect("RB.next.version", 3L, publication.PublishedVersion);
            model.Set(c3, e1, true);
            ExpectCell("RB.next.c3", publication, model, c3);
        }

        /// <summary>场景 3：交换后同步下一工作副本失败时已发布版不回拨，后续提交报 Conflict。</summary>
        private static void CasePostSwapReplayFailure()
        {
            var primary = new FaultStore();
            var secondary = new FaultStore();
            var publication = new SpatialPublication(own, primary, secondary);
            var model = new SnapshotModel();
            Expect("PS.base", PublishStatus.Published, StageCommit(publication, Delta(e1, c0, true)));
            Expect("PS.registerA", WriteStatus.Queued, publication.RegisterObserver(obsA));

            int fired = 0;
            Action<string, CellKey, EntityHandle> inject = (op, cell, entity) =>
            {
                // 仅在版本交换完成后（PublishedVersion==2）的 SyncWorking 阶段触发。
                if (op == "Add" && publication.PublishedVersion == 2 && fired == 0)
                {
                    fired++;
                    throw new InvalidOperationException("injected post-swap replay failure");
                }
            };
            primary.AddHook(inject);
            secondary.AddHook(inject);
            Expect("PS.stage.rm", WriteStatus.Queued, publication.Stage(Delta(e1, c0, false)));
            Expect("PS.stage.add", WriteStatus.Queued, publication.Stage(Delta(e1, c1, true)));
            InvalidOperationException? error = ExpectThrows<InvalidOperationException>("PS.commit.throws", () => publication.Commit());
            AssertTrue("PS.error.inner", error?.InnerException is InvalidOperationException && error.InnerException.Message == "injected post-swap replay failure");
            Expect("PS.fired", 1, fired);
            Expect("PS.version.kept", 2L, publication.PublishedVersion);
            model.Set(c0, e1, false);
            model.Set(c1, e1, true);
            ExpectCell("PS.read.c0", publication, model, c0);
            ExpectCell("PS.read.c1", publication, model, c1);
            ExpectCell("PS.read.c1.repeat", publication, model, c1);
            Expect("PS.stage.conflict", WriteStatus.Conflict, publication.Stage(Delta(e2, c2, true)));
            Expect("PS.commit.conflict", PublishStatus.Conflict, publication.Commit());

            Span<CellDelta> consumed = stackalloc CellDelta[8];
            ObserverConsumeResult result = publication.ConsumeObserver(obsA, consumed);
            Expect("PS.consume.status", ObserverConsumeStatus.Delivered, result.Status);
            Expect("PS.consume.cursor", 2L, result.CursorAfter);
            Expect("PS.consume.deltas", DeltasKey(new[] { Delta(e1, c0, false), Delta(e1, c1, true) }),
                DeltasKey(consumed.Slice(0, result.Written).ToArray()));
        }

        /// <summary>场景 4：回调读完整新版本、重入提交被拒、回调写入排到下一事务、异常不阻断其他观察者。</summary>
        private static void CaseCallbackReentrancyAndException()
        {
            var publication = SpatialPublication.Create(own);
            var model = new SnapshotModel();
            Expect("CB.base", PublishStatus.Published, StageCommit(publication, Delta(e1, c0, true)));
            model.Set(c0, e1, true);

            var notices = new List<string>();
            publication.RegisterObserver(obsA, (observer, version) =>
            {
                notices.Add("A:" + observer.Slot + ":" + version);
                Expect("CB.A.version", publication.PublishedVersion, version);
                if (version == 2)
                {
                    AssertTrue("CB.A.fullSnapshot", publication.Contains(c1, e1) && !publication.Contains(c0, e1) && publication.Contains(c2, e2));
                    Expect("CB.A.reentrant", PublishStatus.Reentrant, publication.Commit());
                    Expect("CB.A.stageNext", WriteStatus.Queued, publication.Stage(Delta(e2, c3, true)));
                }
            });
            publication.RegisterObserver(obsB, (observer, version) =>
            {
                notices.Add("B:" + observer.Slot + ":" + version);
                Expect("CB.B.version", publication.PublishedVersion, version);
                if (version == 2)
                {
                    Expect("CB.B.stageAborted", WriteStatus.Queued, publication.Stage(Delta(e1, c9, true)));
                    publication.AbortPending();
                    Expect("CB.B.stageSurvives", WriteStatus.Queued, publication.Stage(Delta(e2, c4, true)));
                    throw new ApplicationException("observer callback boom");
                }
            });
            publication.RegisterObserver(obsC);

            publication.Stage(Delta(e1, c0, false));
            publication.Stage(Delta(e1, c1, true));
            publication.Stage(Delta(e2, c2, true));
            ApplicationException? error = ExpectThrows<ApplicationException>("CB.throws", () => publication.Commit());
            Expect("CB.error.message", "observer callback boom", error?.Message);
            Expect("CB.notices", "A:0:2|B:1:2", string.Join("|", notices));
            Expect("CB.version", 2L, publication.PublishedVersion);
            model.Set(c0, e1, false);
            model.Set(c1, e1, true);
            model.Set(c2, e2, true);
            ExpectCell("CB.c0", publication, model, c0);
            ExpectCell("CB.c1", publication, model, c1);
            ExpectCell("CB.c2", publication, model, c2);

            // 回调内 AbortPending 清理整批待提交写入（含同批先前观察者登记的 c3 与 c9）；仅余 c4 落入下一事务。
            Expect("CB.next.commit", PublishStatus.Published, publication.Commit());
            Expect("CB.next.notices", "A:0:2|B:1:2|A:0:3|B:1:3", string.Join("|", notices));
            Expect("CB.next.version", 3L, publication.PublishedVersion);
            model.Set(c4, e2, true);
            ExpectCell("CB.next.c3", publication, model, c3);
            ExpectCell("CB.next.c4", publication, model, c4);
            ExpectCell("CB.next.c9", publication, model, c9);

            Span<CellDelta> consumed = stackalloc CellDelta[8];
            ObserverConsumeResult ca = publication.ConsumeObserver(obsA, consumed);
            Expect("CB.consumeA.v2", ObserverConsumeStatus.Delivered, ca.Status);
            Expect("CB.consumeA.cursor2", 2L, ca.CursorAfter);
            ObserverConsumeResult cb = publication.ConsumeObserver(obsB, consumed);
            Expect("CB.consumeB.v2", ObserverConsumeStatus.Delivered, cb.Status);
            Expect("CB.consumeB.cursor2", 2L, cb.CursorAfter);
        }

        /// <summary>场景 5：无净差不升版、不发通知、不写日志。</summary>
        private static void CaseNoNetChange()
        {
            var publication = SpatialPublication.Create(own);
            var model = new SnapshotModel();
            int noticeCount = 0;
            publication.RegisterObserver(obsA, (observer, version) => noticeCount++);
            Expect("NOOP.base", PublishStatus.Published, StageCommit(publication, Delta(e1, c0, true)));
            model.Set(c0, e1, true);
            Expect("NOOP.base.notices", 1, noticeCount);

            publication.Stage(Delta(e1, c0, false));
            publication.Stage(Delta(e1, c0, true));
            Expect("NOOP.roundTrip", PublishStatus.Unchanged, publication.Commit());
            Expect("NOOP.roundTrip.version", 1L, publication.PublishedVersion);
            Expect("NOOP.roundTrip.notices", 1, noticeCount);

            publication.Stage(Delta(e2, c1, true));
            publication.Stage(Delta(e2, c1, false));
            Expect("NOOP.addRemove", PublishStatus.Unchanged, publication.Commit());
            Expect("NOOP.addRemove.version", 1L, publication.PublishedVersion);
            Expect("NOOP.duplicateAdd", PublishStatus.Unchanged, StageCommit(publication, Delta(e1, c0, true)));
            Expect("NOOP.missingRemove", PublishStatus.Unchanged, StageCommit(publication, Delta(e2, c0, false)));
            Expect("NOOP.emptyCommit", PublishStatus.Unchanged, publication.Commit());
            Expect("NOOP.notices", 1, noticeCount);
            ExpectCell("NOOP.c0", publication, model, c0);
            ExpectCell("NOOP.c1", publication, model, c1);

            Expect("NOOP.realChange", PublishStatus.Published, StageCommit(publication, Delta(e1, c1, true)));
            Expect("NOOP.realChange.version", 2L, publication.PublishedVersion);
            Expect("NOOP.realChange.notices", 2, noticeCount);
        }

        /// <summary>场景 6：观察者独立游标、断版 Gap、容量不足不前进与局部重建不串扰。</summary>
        private static void CaseCursorGapAndRebuild()
        {
            var publication = SpatialPublication.Create(own, journalCapacity: 2);
            Expect("CUR.registerA", WriteStatus.Queued, publication.RegisterObserver(obsA));
            Expect("CUR.registerB", WriteStatus.Queued, publication.RegisterObserver(obsB));
            Span<CellDelta> consumed = stackalloc CellDelta[8];

            Expect("CUR.v1", PublishStatus.Published, StageCommit(publication, Delta(e1, c1, true)));
            ObserverConsumeResult b1 = publication.ConsumeObserver(obsB, consumed);
            Expect("CUR.B.v1", ObserverConsumeStatus.Delivered, b1.Status);
            Expect("CUR.B.cursor1", 1L, b1.CursorAfter);
            Expect("CUR.v2", PublishStatus.Published, StageCommit(publication, Delta(e1, c2, true)));
            ObserverConsumeResult b2 = publication.ConsumeObserver(obsB, consumed);
            Expect("CUR.B.v2", ObserverConsumeStatus.Delivered, b2.Status);
            Expect("CUR.B.cursor2", 2L, b2.CursorAfter);
            Expect("CUR.v3", PublishStatus.Published, StageCommit(publication, Delta(e1, c3, true)));
            ObserverConsumeResult b3 = publication.ConsumeObserver(obsB, consumed);
            Expect("CUR.B.v3", ObserverConsumeStatus.Delivered, b3.Status);
            Expect("CUR.B.cursor3", 3L, b3.CursorAfter);

            // 日志容量 2 已逐出 v1；慢观察者 A 游标仍为 0，应 Gap 且不前进。
            ObserverConsumeResult gap = publication.ConsumeObserver(obsA, consumed);
            Expect("CUR.A.gap", ObserverConsumeStatus.Gap, gap.Status);
            Expect("CUR.A.gap.before", 0L, gap.CursorBefore);
            Expect("CUR.A.gap.after", 0L, gap.CursorAfter);
            Expect("CUR.A.gap.written", 0, gap.Written);
            Expect("CUR.A.rebuild", true, publication.RebuildObserver(obsA));
            ObserverConsumeResult upToDate = publication.ConsumeObserver(obsA, consumed);
            Expect("CUR.A.upToDate", ObserverConsumeStatus.UpToDate, upToDate.Status);
            Expect("CUR.A.cursor", 3L, upToDate.CursorAfter);
            Expect("CUR.B.cursorIntact", 3L, publication.ConsumeObserver(obsB, consumed).CursorAfter);

            // v4 有两条净差；容量不足不前进也不改写目标缓冲。
            publication.Stage(Delta(e2, c4, true));
            publication.Stage(Delta(e1, c2, false));
            Expect("CUR.v4", PublishStatus.Published, publication.Commit());
            Span<CellDelta> narrow = stackalloc CellDelta[1];
            narrow[0] = Delta(e1, c9, true);
            ObserverConsumeResult insufficient = publication.ConsumeObserver(obsB, narrow);
            Expect("CUR.B.insufficient", ObserverConsumeStatus.InsufficientCapacity, insufficient.Status);
            Expect("CUR.B.required", 2, insufficient.Required);
            Expect("CUR.B.written", 0, insufficient.Written);
            Expect("CUR.B.cursorStill", 3L, insufficient.CursorAfter);
            Expect("CUR.B.bufferUntouched", DeltasKey(new[] { Delta(e1, c9, true) }), DeltasKey(new[] { narrow[0] }));

            ObserverConsumeResult a4 = publication.ConsumeObserver(obsA, consumed);
            Expect("CUR.A.v4", ObserverConsumeStatus.Delivered, a4.Status);
            Expect("CUR.A.v4.cursor", 4L, a4.CursorAfter);
            Expect("CUR.A.v4.deltas", DeltasKey(new[] { Delta(e2, c4, true), Delta(e1, c2, false) }),
                DeltasKey(consumed.Slice(0, a4.Written).ToArray()));
            ObserverConsumeResult b4 = publication.ConsumeObserver(obsB, consumed);
            Expect("CUR.B.v4", ObserverConsumeStatus.Delivered, b4.Status);
            Expect("CUR.B.v4.cursor", 4L, b4.CursorAfter);
            Expect("CUR.unregisterB", WriteStatus.Queued, publication.UnregisterObserver(obsB));
            Expect("CUR.B.invalid", ObserverConsumeStatus.InvalidObserver, publication.ConsumeObserver(obsB, consumed).Status);
            Expect("CUR.B.rebuildFalse", false, publication.RebuildObserver(obsB));
            Expect("CUR.A.intact", ObserverConsumeStatus.UpToDate, publication.ConsumeObserver(obsA, consumed).Status);
        }

        /// <summary>场景 7：构造、句柄、层级与读容量负控。</summary>
        private static void CaseNegativeControls()
        {
            ExpectThrows<ArgumentOutOfRangeException>("NEG.ownerWorld", () => new SpatialPublication(new WorldSession(0, 1), new MembershipBuckets(), new MembershipBuckets()));
            ExpectThrows<ArgumentOutOfRangeException>("NEG.ownerSession", () => new SpatialPublication(new WorldSession(11, 0), new MembershipBuckets(), new MembershipBuckets()));
            ExpectThrows<ArgumentNullException>("NEG.nullCommitted", () => new SpatialPublication(own, null!, new MembershipBuckets()));
            ExpectThrows<ArgumentNullException>("NEG.nullWorking", () => new SpatialPublication(own, new MembershipBuckets(), null!));
            var same = new MembershipBuckets();
            ExpectThrows<ArgumentException>("NEG.sameStore", () => new SpatialPublication(own, same, same));
            ExpectThrows<ArgumentOutOfRangeException>("NEG.capacityZero", () => SpatialPublication.Create(own, 0));
            ExpectThrows<ArgumentOutOfRangeException>("NEG.initialVersion", () => SpatialPublication.Create(own, 4, -1));

            var publication = SpatialPublication.Create(own);
            Expect("NEG.stage.otherWorld", WriteStatus.InvalidHandle, publication.Stage(Delta(new EntityHandle(otherWorld, 2, 7), c1, true)));
            Expect("NEG.stage.negSlot", WriteStatus.InvalidHandle, publication.Stage(Delta(new EntityHandle(own, -1, 1), c1, true)));
            Expect("NEG.stage.zeroGen", WriteStatus.InvalidHandle, publication.Stage(Delta(new EntityHandle(own, 2, 0), c1, true)));
            Expect("NEG.stage.badLayer", WriteStatus.InvalidInput, publication.Stage(Delta(e1, new CellKey((IndexLayer)9, 0, 0), true)));
            Expect("NEG.invalidCommit", PublishStatus.Unchanged, publication.Commit());
            Expect("NEG.version", 0L, publication.PublishedVersion);

            Expect("NEG.register.badObserver", WriteStatus.InvalidHandle, publication.RegisterObserver(new ObserverHandle(otherWorld, 0, 1)));
            Expect("NEG.register.A", WriteStatus.Queued, publication.RegisterObserver(obsA));
            Expect("NEG.register.dup", WriteStatus.Conflict, publication.RegisterObserver(obsA));
            Expect("NEG.unregister.unknown", WriteStatus.InvalidHandle, publication.UnregisterObserver(obsB));
            Span<CellDelta> unused = stackalloc CellDelta[4];
            Expect("NEG.consume.unknown", ObserverConsumeStatus.InvalidObserver, publication.ConsumeObserver(obsB, unused).Status);
            Expect("NEG.rebuild.unknown", false, publication.RebuildObserver(obsB));

            Expect("NEG.base", PublishStatus.Published, StageCommit(publication, Delta(e1, c0, true), Delta(e2, c0, true)));
            Span<EntityHandle> tiny = stackalloc EntityHandle[1];
            tiny[0] = e2;
            ReadCount small = publication.ReadCell(c0, tiny);
            Expect("NEG.read.insufficient", ReadStatus.InsufficientCapacity, small.Status);
            Expect("NEG.read.required", 2, small.Required);
            Expect("NEG.read.written", 0, small.Written);
            Expect("NEG.read.version", 1L, small.Version);
            Expect("NEG.read.bufferUntouched", e2, tiny[0]);
            Span<EntityHandle> empty = Span<EntityHandle>.Empty;
            ReadCount zero = publication.ReadCell(c1, empty);
            Expect("NEG.read.empty", ReadStatus.Complete, zero.Status);
            Expect("NEG.read.emptyWritten", 0, zero.Written);
        }

        private static PublishStatus StageCommit(SpatialPublication publication, params CellDelta[] deltas)
        {
            foreach (CellDelta delta in deltas)
            {
                WriteStatus status = publication.Stage(delta);
                if (status != WriteStatus.Queued)
                {
                    throw new InvalidOperationException("unexpected stage status: " + status);
                }
            }

            return publication.Commit();
        }

        private static int Main()
        {
            CaseMidMigrationIsolation();
            CaseWorkingFailureRollback();
            CasePostSwapReplayFailure();
            CaseCallbackReentrancyAndException();
            CaseNoNetChange();
            CaseCursorGapAndRebuild();
            CaseNegativeControls();

            Console.WriteLine(JsonSerializer.Serialize(new
            {
                kind = "summary",
                checks,
                failures,
                firstError,
                result = failures == 0 ? "PASS" : "FAIL"
            }));
            return failures == 0 ? 0 : 1;
        }
    }
}

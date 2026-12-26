using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using WorldSpatial.V1.Contracts;
using WorldSpatial.V1.Deadline;
using WorldSpatial.V1.Integration.Deadline;
using WorldSpatial.V1.Integration.PublicFacade;
using WorldSpatial.V1.Membership.LayerRouter;
using WorldSpatial.V1.MovementInput;
using WorldSpatial.V1.Ports;
using WorldSpatial.V1.Publication;
using WorldSpatial.V1.StaticIndex;

namespace Independent.SingleState
{
    /// <summary>逐个独立世界核对公开受理、生命周期、真实通知与故障停用，保留首差和实际观测。</summary>
    internal static partial class Checks
    {
        /// <summary>与已审双流夹具相同的单格静态实体，提供空的原始网格。</summary>
        private sealed class Scene : IStaticSceneData
        {
            private readonly BakedCell[] cells = { new(0, 0) };
            public long SceneId => 7101;
            public int Count => 1;
            public StaticEntity At(int index) => new(81, X(4), Unit with { Size = new Position(2, 2, 2) });
            public ReadOnlySpan<BakedCell> OccupiedCells(int index) => cells;
            public ReadOnlySpan<Position> OriginalVertices(int index) => ReadOnlySpan<Position>.Empty;
            public ReadOnlySpan<int> OriginalTriangles(int index) => ReadOnlySpan<int>.Empty;
        }

        private static object DefaultArgument(Type type)
        {
            Type argument = type.IsByRef ? type.GetElementType() : type;
            return argument.IsValueType ? Activator.CreateInstance(argument) : null;
        }

        /// <summary>把每个订阅者接收的实值复制到独立账本。断言失败也保存在外部，以免被回调异常隔离吞掉。</summary>
        private sealed class Delivery : IDisposable
        {
            internal readonly PublicAoiWorld World = NewWorld();
            internal readonly PublicFacadeDiagnostics Cached;
            internal readonly object OriginalHost;
            internal readonly ObserverHandle[] Observers;
            internal readonly EntityHandle Entity;
            internal readonly StaticKey Key;
            internal readonly long Stamp;
            internal readonly bool Dual;
            internal readonly List<string> Seen = new();
            internal Action<string> AfterRead;
            internal Exception CallbackError;

            internal Delivery(bool dual)
            {
                Dual = dual;
                Cached = World.Diagnostics;
                OriginalHost = Host(World);
                Entity = World.Create(71, X(20), Unit);
                Key = new StaticKey(World.Owner, 7101, 81, 1);
                Observers = [World.RegisterObserver(View), World.RegisterObserver(View)];
                Verify(Entity != default && Observers.All(x => x != default) && Observers.Distinct().Count() == 2, "registration");
                for (int i = 0; i < 2; i++)
                {
                    int subscriber = i;
                    World.Changed += (o, v, span) => Receive("D", subscriber, o, v, span.ToArray(), null);
                    World.StaticChanged += (o, v, span) => Receive("S", subscriber, o, v, null, span.ToArray());
                }
                Equal(World.Tick(0), TickStatus.Published, "initial registration");
                Equal(Seen.Count, 0, "silent subscription");
                Verify(!World.TryFindStatic(7101, 81, out _), "not imported");
                Stamp = World.PublishedVersion + 1;
                foreach (ObserverHandle o in Observers)
                {
                    Equal(World.GetState(o, Entity), Zone.Hidden, "dynamic hidden");
                    Equal(World.GetStaticState(o, Key), Zone.NotFound, "static not found");
                }
            }

            internal void Publish()
            {
                if (Dual)
                {
                    Equal(World.SetPosition(Entity, X(4)), WriteStatus.Queued, "dynamic queued");
                    Equal(World.ImportStatic(new Scene()), WriteStatus.Queued, "static queued");
                    Equal(World.Tick(20), TickStatus.Published, "compatibility publish");
                }
                else
                {
                    Move(World, 20, [Entity], [X(4)]);
                }
            }

            private void Receive(string stream, int subscriber, ObserverHandle o, long version,
                ZoneChange[] changes, StaticZoneChange[] staticChanges)
            {
                int index = Array.IndexOf(Observers, o);
                string id = stream + index + subscriber;
                Facts.Add(new { id, o, version, changes, staticChanges, sequence = Seen.Count });
                Seen.Add(id);
                try
                {
                    Verify(index >= 0, "observer identity");
                    Equal(World.PublishedVersion, version, "whole frame visible");
                    Equal(Cached.ActiveCallbackLeaseCount, 1, "one lease during dispatch");
                    if (World.NowTick == 40)
                    {
                        Equal(version, Stamp + 1, "one later stamp");
                        Verify(changes != null && changes.Length == 1, "one queued net change");
                        Equal(changes[0], new ZoneChange(Entity, Zone.Visible, Zone.Preload), "next frame only");
                        return;
                    }
                    Equal(version, Stamp, "delivery stamp");
                    if (stream == "D")
                    {
                        Equal(changes.Length, 1, "one dynamic change");
                        Equal(changes[0], new ZoneChange(Entity, Zone.Hidden, Zone.Visible), "dynamic value");
                    }
                    else
                    {
                        Verify(Dual, "no static batch on pure position");
                        Equal(staticChanges.Length, 1, "one static change");
                        Equal(staticChanges[0], new StaticZoneChange(Key, Zone.NotFound, Zone.Visible), "static value");
                    }
                    CheckVisible();
                    Equal(World.Tick(-1), TickStatus.Reentrant, "nested Tick");
#if CANDIDATE
                    if (direct)
                    {
                        Result(World.AdvancePositions(-1, [Entity], []), "Reentrant");
                    }
#endif
                }
                catch (Exception error)
                {
                    CallbackError ??= error;
                    throw;
                }
                AfterRead?.Invoke(id);
            }

            internal void CheckVisible()
            {
                Equal(World.NowTick, 20L, "committed tick");
                Equal(World.PublishedVersion, Stamp, "one full stamp");
                HostEntitySnapshot snap = Read(World, Entity);
                Equal(snap.X, 4d, "complete frame position");
                Equal(snap.PoseVersion, 2L, "committed version");
                Verify(World.TryFindById(71, out EntityHandle live) && live == Entity, "id lookup");
                Equal(World.TryFindStatic(7101, 81, out StaticKey key), Dual, "static presence");
                if (Dual)
                {
                    Equal(key, Key, "static key");
                }
                ReadCount one = new(ReadStatus.Complete, 1, 1, Stamp);
                ReadCount empty = new(ReadStatus.Complete, 0, 0, Stamp);
                var dynamicItems = new EntityHandle[1];
                var staticItems = new StaticKey[1];
                Equal(World.ReadPublishedCell(Cell(0), dynamicItems), one, "published cell");
                Equal(dynamicItems[0], Entity, "cell member");
                foreach (ObserverHandle watcher in Observers)
                {
                    Equal(World.GetState(watcher, Entity), Zone.Visible, "dynamic coarse");
                    Equal(World.GetVisible(watcher, dynamicItems), one, "dynamic visible");
                    Equal(dynamicItems[0], Entity, "visible entity");
                    Equal(World.GetPreload(watcher, dynamicItems), empty, "dynamic exclusive");
                    Equal(World.GetStaticState(watcher, Key), Dual ? Zone.Visible : Zone.NotFound, "static coarse");
                    Equal(World.GetStaticVisible(watcher, staticItems), Dual ? one : empty, "static visible");
                    if (Dual)
                    {
                        Equal(staticItems[0], Key, "visible key");
                    }
                    Equal(World.GetStaticPreload(watcher, staticItems), empty, "static exclusive");
                }
            }

            internal void VerifySeen()
            {
                if (CallbackError != null)
                {
                    throw new InvalidOperationException("callback assertion", CallbackError);
                }
                string visits = "D00 D01 D10 D11" + (Dual ? " S00 S01 S10 S11" : "");
                Equal(string.Join(" ", Seen), visits, "observer and subscriber order");
                Equal(((IList)Field(OriginalHost, "publishedBatches")).Count, 0, "dynamic drained");
                Equal(((IList)Field(World, "preparedStaticBatches")).Count, 0, "static drained");
                PoolsReleased(World);
            }

            public void Dispose() => World.Dispose();
        }

        private static void PoolsReleased(PublicAoiWorld w)
        {
            foreach (string name in new[] { "callbackPool", "staticCallbackPool" })
            {
                object pool = Field(w, name);
                Equal(Convert.ToInt32(pool.GetType().GetProperty("ActiveLeaseCount", Members).GetValue(pool)), 0, name);
            }
        }
        private static void RunDispatch()
        {
            foreach (string mode in new[] { "normal", "user-dynamic", "user-static", "pure", "next", "abort", "dispose" })
            {
                bool dual = mode == "normal" || mode.StartsWith("user-", StringComparison.Ordinal);
                Scenario("D04-" + mode, "x20 to x4; two observers, two subscribers, dual=" + dual,
                    "x20->4 on t20 with scene7101/local81 in dual only, D00 D01 D10 D11 then S00 S01 S10 S11 on dual only; " + mode
                    + (mode == "next" ? "; callback x12 and Tick40 once, visible->preload, pose3" : ""), () =>
                    {
                        using var test = new Delivery(dual);
                        PublicAoiWorld w = test.World;
                        int calls = 0;
                        test.AfterRead = id =>
                        {
                            if (id != (mode == "user-static" ? "S00" : "D00"))
                            {
                                return;
                            }
                            calls++;
                            if (mode.StartsWith("user-", StringComparison.Ordinal))
                            {
                                throw new ApplicationException("ordinary subscriber " + mode);
                            }
                            if (mode is "next" or "abort" or "dispose")
                            {
                                Equal(w.SetPosition(test.Entity, X(12)), WriteStatus.Queued, "queue next position");
                                Equal(w.PendingStagedCount, 1, "one next entry");
                                if (mode == "abort")
                                {
                                    w.AbortPending();
                                    Equal(w.PendingStagedCount, 0, "next entry discarded");
                                }
                                if (mode == "dispose")
                                {
                                    w.Dispose();
                                    Equal(w.PublishedVersion, test.Stamp, "delayed during callback");
                                }
                            }
                        };
                        test.Publish();
                        Equal(calls, 1, "one targeted subscriber");
                        test.VerifySeen();
                        if (mode == "dispose")
                        {
                            Equal(((IList)Field(w, "callbackFailures")).Count, 0, "dispose callback clean");
                            Verify(!(bool)Field(w, "disposed"), "not released before next public call");
                            Throws<ObjectDisposedException>(() => w.Tick(40), "release before next tick");
                            Verify((bool)Field(w, "disposed"), "normal release completed");
                            Equal(((IList)Field(w, "pending")).Count, 0, "discarded pending writes");
                            if (single)
                            {
                                Throws<ObjectDisposedException>(() => _ = test.Cached.DenseRowCount, "normal diagnostics retired");
                            }
                            return;
                        }
                        bool userError = mode.StartsWith("user-", StringComparison.Ordinal);
                        Equal(w.CallbackFailures.Count, userError ? 1 : 0, "subscriber isolation");
                        if (userError)
                        {
                            Equal(w.CallbackFailures[0].Observer, test.Observers[0], "isolated observer");
                            Equal(w.CallbackFailures[0].Version, test.Stamp, "isolated stamp");
                            Verify(w.CallbackFailures[0].Message.Contains(mode, StringComparison.Ordinal), "ordinary error recorded");
                        }
                        Equal(test.Cached.CallbackBatchCount, 2L, "two dynamic net batches");
                        Equal(test.Cached.CallbackChangeCount, 2L, "two net changes");
                        Equal((long)Field(w, "staticCallbackChangeCount"), dual ? 2L : 0L, "static net");
                        test.CheckVisible();
                        if (mode == "next")
                        {
                            Equal(w.PendingStagedCount, 1, "next frame pending on return");
                            Facts.Add(new { entry = "Tick", tick = 40, pendingBefore = w.PendingStagedCount });
                            Equal(w.Tick(40), TickStatus.Published, "preselected compatibility path");
                            Equal(w.PendingStagedCount, 0, "one consume");
                            Equal(w.PublishedVersion, test.Stamp + 1, "no replay");
                            Equal(Read(w, test.Entity).PoseVersion, 3L, "next version once");
                            Equal(Read(w, test.Entity).X, 12d, "queued value");
                            Equal(string.Join(" ", test.Seen.Skip(4)), "D00 D01 D10 D11", "both visible to preload");
                            Verify(test.CallbackError == null && w.CallbackFailures.Count == 0, "successful next callbacks");
                            foreach (ObserverHandle o in test.Observers)
                            {
                                Equal(w.GetState(o, test.Entity), Zone.Preload, "moved to preload");
                            }
                        }
                        if (mode == "abort")
                        {
                            Equal(w.PendingStagedCount, 0, "no next frame pending");
                            Equal(w.Tick(40), TickStatus.Unchanged, "empty after abort");
                            Equal(w.PublishedVersion, test.Stamp, "version unchanged");
                            Equal(Read(w, test.Entity).PoseVersion, 2L, "aborted pose not counted");
                            Equal(Read(w, test.Entity).X, 4d, "aborted value not visible");
                            Equal(test.Seen.Count, 4, "no redelivery");
                        }
                        PoolsReleased(w);
                    });
            }
        }
    }
}

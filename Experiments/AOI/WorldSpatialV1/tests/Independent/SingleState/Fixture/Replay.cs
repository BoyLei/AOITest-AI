using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using WorldSpatial.V1.Benchmarks.Cloud;
using WorldSpatial.V1.Contracts;
using WorldSpatial.V1.Deadline;
using WorldSpatial.V1.Integration.Deadline;
using WorldSpatial.V1.Integration.PublicFacade;
using static WorldSpatial.V1.Tests.SingleState.Fixture.Program;

namespace WorldSpatial.V1.Tests.SingleState.Fixture
{
    /// <summary>整拍事前选路。一个世界只发原脚本，收集真实受理、完整身份、通知顺序和发布版本。</summary>
    internal sealed class Replay
    {
        /// <summary>在回调借用结束前按原序持有本批变更及实际版本。</summary>
        private readonly record struct Batch(ObserverHandle Observer, long Version, long Tick, ZoneChange[] Changes);

        private readonly PublicAoiWorld world;
        private readonly BenchmarkFixture fixture;
        private readonly List<Batch> batches = new();
        private readonly EntityHandle[] entities = new EntityHandle[FrozenInputs.Total];
        private readonly ObserverHandle[] observers;
        private readonly bool[] touched = new bool[FrozenInputs.Total];
        private readonly StreamWriter commands;
        private readonly StreamWriter identities;
        private readonly StreamWriter events;
        private int sent;
        private int queued;

        private Replay(PublicAoiWorld world, BenchmarkFixture fixture, StreamWriter commands, StreamWriter identities, StreamWriter events)
        {
            this.world = world;
            this.fixture = fixture;
            this.commands = commands;
            this.identities = identities;
            this.events = events;
            observers = new ObserverHandle[fixture.Spec.ObserverCount];
            commands.WriteLine("tick\tordinal\toperation\tindex\tslot\tgeneration\tresult");
            identities.WriteLine("tick\tkind\tindex\tbusinessId\tworld\tsession\tslot\tgeneration");
            events.WriteLine("tick\tversion\tordinal\tobserver\tlogicalIndex\tslot\tgeneration\told\tnew");
        }

        internal static void Run(string arm, BenchmarkFixture fixture, string folder)
        {
            int armId = arm switch
            {
                "A" => 1,
                "C-default" => 2,
                "C-legacy" => 3,
                "C-direct" => 4,
                _ => throw new ArgumentException(nameof(arm))
            };
            var owner = new WorldSession(202612240000L + armId * 1000 + fixture.Spec.MovementPercent * 10
                + fixture.Spec.ObserverCount, RandomNumberGenerator.GetInt32(1, int.MaxValue));
            DeadlineHostOptions options = BenchmarkHostProfile.CreateOptions(fixture.Spec);
#if CANDIDATE
            using PublicAoiWorld world = arm is "C-direct" or "C-legacy"
                ? PublicAoiWorld.CreateDirectPositionsWorld(owner, DeadlineProviderKind.FishMMO, options)
                : new PublicAoiWorld(owner, DeadlineProviderKind.FishMMO, options);
#else
            using var world = new PublicAoiWorld(owner, DeadlineProviderKind.FishMMO, options);
#endif
            Require(world.Owner == owner && world.ProviderKind == DeadlineProviderKind.FishMMO
                && world.TicksPerSecond == 1000 && world.PublishedVersion == 0, $"Unexpected world {world.Owner}");
            using StreamWriter commands = Open(folder, "commands.tsv.gz");
            using StreamWriter identities = Open(folder, "identities.tsv");
            using StreamWriter events = Open(folder, "actual-events.tsv");
            using StreamWriter frames = Open(folder, "actual-frames.tsv");
            using StreamWriter tickets = Open(folder, "tickets.tsv.gz");
            using StreamWriter snapshots = Open(folder, "entities.tsv.gz");
            using StreamWriter reads = Open(folder, "reads.tsv.gz");
            var replay = new Replay(world, fixture, commands, identities, events);
            var probe = new TicketProbe(world, tickets);
            var reader = new BusinessReads(world, replay.entities, replay.observers, snapshots, reads);
            var truth = new ExpectedWorld(fixture);
            frames.WriteLine("tick\tversion\tentry\tstatus\tpendingBefore\tsent\tqueued\tpositionChanges\tposeOnly\tdueDelta\tverifiedDue\tlive\tstates\tvisibleCalls\tvisibleCount\tpreloadCalls\tpreloadCount\tcells\tmembers\tbatches\tevents\tremovedProbes");
            world.Changed += replay.Record;
            try
            {
                foreach (BenchmarkFramePlan frame in fixture.Frames)
                {
                    try
                    {
                        truth.Step(frame);
                        replay.Execute(frame, arm, truth, reader, probe, frames);
                    }
                    catch (Exception error)
                    {
                        throw new InvalidDataException($"{arm} {fixture.Spec.ScenarioId} T{frame.Tick} world={owner}", error);
                    }
                }
            }
            finally
            {
                world.Changed -= replay.Record;
            }
            Console.WriteLine($"{arm} {fixture.Spec.ScenarioId} 11 frames PASS, due={world.ProcessedDueCount}, events={world.Diagnostics.CallbackChangeCount}");
        }

        private void Execute(BenchmarkFramePlan frame, string arm, ExpectedWorld truth, BusinessReads reader,
            TicketProbe probe, StreamWriter frames)
        {
            long tick = frame.Tick;
            int pending = world.PendingStagedCount;
            long due = world.ProcessedDueCount;
            long poses = world.PoseOnlySampleCount;
            long callbackBatches = world.Diagnostics.CallbackBatchCount;
            long callbackChanges = world.Diagnostics.CallbackChangeCount;
            Require(pending == 0 && world.PublishedVersion == frame.FrameIndex, $"Pre-state pending={pending}, version={world.PublishedVersion}");
            probe.Before(tick);
            sent = 0;
            queued = 0;
            Array.Clear(touched);
            batches.Clear();
            bool pure = frame.Operations.Length > 0 && frame.Operations.All(op => op.Kind == ScriptOpKind.SetPosition);
            bool direct = arm == "C-direct" && pure;
            string entry = direct ? "AdvancePositions" : "Tick";
            string status;
            if (direct)
            {
#if CANDIDATE
                status = Advance(frame);
#else
                throw new InvalidOperationException("Direct entry requires the candidate build.");
#endif
            }
            else
            {
                foreach (BenchmarkScriptOp op in frame.Operations)
                {
                    Queue(frame, op, truth);
                }
                Require(world.PendingStagedCount == queued && queued == sent, $"Queued {world.PendingStagedCount}/{queued}/{sent}");
                status = world.Tick(tick).ToString();
            }
            long version = world.PublishedVersion;
            long actualDue = world.ProcessedDueCount - due;
            long actualPoseOnly = world.PoseOnlySampleCount - poses;
            commands.WriteLine($"{tick}\t-\t{entry}\t-\t-\t-\t{status}");
            Require(status == "Published" && world.NowTick == tick && version == frame.FrameIndex + 1
                && world.PendingStagedCount == 0 && sent == frame.Operations.Length && actualPoseOnly == truth.PoseOnly,
                $"{entry}={status} tick={world.NowTick}, version={version}, sent={sent}/{frame.Operations.Length}, poseOnly={actualPoseOnly}/{truth.PoseOnly}");
            Require(world.ObserverCount == observers.Length && world.Diagnostics.DenseRowCount == FrozenInputs.EntityCount
                && world.Diagnostics.DenseRemapFailureCount == 0 && world.RejectedDue == 0 && world.AppointmentFailures == 0
                && world.PublishFailures == 0 && world.ObserverSyncFailures == 0 && world.CallbackFailures.Count == 0
                && world.Diagnostics.ActiveCallbackLeaseCount == 0, $"Unexpected diagnostic failure T{tick}");
            int changes = CheckEvents(truth, tick, version);
            Require(world.Diagnostics.CallbackBatchCount - callbackBatches == batches.Count
                && world.Diagnostics.CallbackChangeCount - callbackChanges == changes, "Callback counters disagree");
            reader.Check(tick, truth, probe, touched);
            int verified = probe.Finish(tick, truth, actualDue);
            frames.WriteLine($"{tick}\t{version}\t{entry}\t{status}\t{pending}\t{sent}\t{queued}\t{reader.PositionChanges}\t{actualPoseOnly}\t{actualDue}\t{verified}\t{reader.Counts}\t{batches.Count}\t{changes}\t{reader.RemovedProbes}");
            frames.Flush();
        }

#if CANDIDATE
        /// <summary>记录实际传入的每项和唯一同步返回，不将批结果伪造为逐项 Queued。</summary>
        private string Advance(BenchmarkFramePlan frame)
        {
            var handles = new EntityHandle[frame.Operations.Length];
            var positions = new Position[handles.Length];
            foreach (BenchmarkScriptOp op in frame.Operations)
            {
                EntityHandle handle = entities[op.Index];
                handles[sent] = handle;
                positions[sent] = op.Position;
                touched[op.Index] = true;
                commands.WriteLine($"{frame.Tick}\t{sent}\t{op.Kind}\t{op.Index}\t{handle.Slot}\t{handle.Generation}\tSpan");
                sent++;
            }
            var result = world.AdvancePositions(frame.Tick, handles, positions);
            Require(result.Index == -1 && result.Reason == null, $"Direct {result.Status} index={result.Index}, reason={result.Reason}");
            return result.Status.ToString();
        }
#endif

        private void Queue(BenchmarkFramePlan frame, BenchmarkScriptOp op, ExpectedWorld truth)
        {
            int i = op.Index;
            long tick = frame.Tick;
            bool observer = op.Kind is ScriptOpKind.RegisterObserver or ScriptOpKind.UpdateObserver;
            WriteStatus? status = null;
            int slot;
            long generation;
            if (observer)
            {
                if (op.Kind == ScriptOpKind.RegisterObserver)
                {
                    observers[i] = world.RegisterObserver(fixture.InitialViews[i]);
                    ObserverHandle h = observers[i];
                    identities.WriteLine($"{tick}\tobserver\t{i}\t-\t{h.Owner.WorldId}\t{h.Owner.SessionId}\t{h.Slot}\t{h.Generation}");
                    Require(h.Owner == world.Owner && h.Slot == i && h.Generation == 1, $"Observer {i} invalid {h}");
                }
                else
                {
                    status = world.UpdateObserver(observers[i], fixture.UpdatedViews[i]);
                }
                slot = observers[i].Slot;
                generation = observers[i].Generation;
            }
            else
            {
                touched[i] = true;
                if (op.Kind == ScriptOpKind.CreateEntity)
                {
                    EntityHandle h = world.Create(op.EntityId, op.Position, op.Shape);
                    entities[i] = h;
                    identities.WriteLine($"{tick}\tentity\t{i}\t{op.EntityId}\t{h.Owner.WorldId}\t{h.Owner.SessionId}\t{h.Slot}\t{h.Generation}");
                    ExpectedEntity entity = truth.Entities[i];
                    Require(h.Owner == world.Owner && h.Slot == entity.Slot && h.Generation == entity.Generation
                        && !world.TryFindById(op.EntityId, out _),
                        $"Create {i} expected {entity.Slot}/{entity.Generation} before publish, actual {h}");
                }
                else
                {
                    status = op.Kind switch
                    {
                        ScriptOpKind.RemoveEntity => world.Remove(entities[i]),
                        ScriptOpKind.SetPosition => world.SetPosition(entities[i], op.Position),
                        ScriptOpKind.SetMotion => world.SetMotion(entities[i], op.Plan),
                        _ => throw new InvalidDataException($"Unexpected operation {op.Kind}")
                    };
                }
                slot = entities[i].Slot;
                generation = entities[i].Generation;
            }
            commands.WriteLine($"{tick}\t{sent}\t{op.Kind}\t{i}\t{slot}\t{generation}\t{status?.ToString() ?? "Handle"}");
            sent++;
            if (status.HasValue && status.Value != WriteStatus.Queued)
            {
                throw new InvalidDataException($"Rejected #{sent - 1} {op.Kind} {i}: {status}");
            }
            queued++;
        }

        private void Record(ObserverHandle observer, long version, ReadOnlySpan<ZoneChange> changes)
        {
            batches.Add(new Batch(observer, version, world.NowTick, changes.ToArray()));
        }

        private int CheckEvents(ExpectedWorld truth, long tick, long version)
        {
            int ordinal = 0;
            int last = -1;
            foreach (Batch batch in batches)
            {
                int o = Array.IndexOf(observers, batch.Observer);
                Require(o > last && batch.Version == version && batch.Tick == tick && batch.Changes.Length > 0,
                    $"Batch #{ordinal} observer={batch.Observer} version={batch.Version} tick={batch.Tick}");
                last = o;
                foreach (ZoneChange change in batch.Changes)
                {
                    if (ordinal >= truth.Events.Count)
                    {
                        throw new InvalidDataException($"Unexpected extra event #{ordinal} o={o} v={version} {change}");
                    }
                    ExpectedWorld.Change expected = truth.Events[ordinal];
                    EntityHandle handle = change.Entity;
                    if (expected.Observer != o || entities[expected.Index] != handle
                        || expected.Old != change.Old || expected.New != change.New)
                    {
                        throw new InvalidDataException($"Event #{ordinal} expected {expected} ({entities[expected.Index]}) actual o={o} {change}");
                    }
                    events.WriteLine($"{tick}\t{batch.Version}\t{ordinal}\t{o}\t{expected.Index}\t{handle.Slot}\t{handle.Generation}\t{change.Old}\t{change.New}");
                    ordinal++;
                }
            }
            if (ordinal != truth.Events.Count)
            {
                throw new InvalidDataException($"Missing event #{ordinal}: expected {truth.Events[ordinal]}, actual end");
            }
            return ordinal;
        }
    }
}

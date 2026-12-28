using System;
using System.Collections.Generic;
using System.Text.Json;
using WorldSpatial.V1.Contracts;
using WorldSpatial.V1.ObserverChanges;
using WorldSpatial.V1.ObserverSubscriptions;
using WorldSpatial.V1.Ports;

namespace Independent.A14;

/// <summary>测试侧断言日志；静默模式用于故障负控探针，保留红项集合。</summary>
internal sealed class CheckLog
{
    private readonly bool echo;

    public CheckLog(bool echo)
    {
        this.echo = echo;
    }

    public int Checks { get; private set; }

    public int Failures { get; private set; }

    public string FirstError { get; private set; } = string.Empty;

    public List<string> RedIds { get; } = new();

    public void Expect(bool condition, string id)
    {
        Checks++;
        bool ok = condition;
        if (!ok)
        {
            Failures++;
            RedIds.Add(id);
            if (FirstError.Length == 0)
            {
                FirstError = id;
            }
        }
        if (echo)
        {
            Console.WriteLine(JsonSerializer.Serialize(new { kind = "assert", id, ok }));
        }
    }
}

/// <summary>一次回调批次的测试侧拷贝，避免保留产品借用数组寿命。</summary>
internal sealed class FlowBatch
{
    public FlowBatch(ObserverHandle observer, long version, MemberFlowKind kind, ObserverMemberChange[] changes)
    {
        Observer = observer;
        Version = version;
        Kind = kind;
        Changes = changes;
    }

    public ObserverHandle Observer { get; }

    public long Version { get; }

    public MemberFlowKind Kind { get; }

    public ObserverMemberChange[] Changes { get; }
}

/// <summary>独立可计数格快照源；只按格返回世界真值并记录每次读取，供黑盒读取计数断言。</summary>
internal sealed class CountingSnapshotSource : ICellSnapshotSource
{
    private readonly Dictionary<CellKey, HashSet<EntityHandle>> cells = new();
    private readonly List<CellKey> readLog = new();

    public long Version { get; set; }

    public int ReadLogCount => readLog.Count;

    public void Load(WorldTruth world)
    {
        Version = world.Version;
        cells.Clear();
        foreach (KeyValuePair<CellKey, IReadOnlyCollection<EntityHandle>> pair in world.ExportCells())
        {
            cells.Add(pair.Key, new HashSet<EntityHandle>(pair.Value));
        }
    }

    public void ReadCell(CellKey cell, List<EntityHandle> destination)
    {
        readLog.Add(cell);
        destination.Clear();
        if (cells.TryGetValue(cell, out HashSet<EntityHandle>? members))
        {
            foreach (EntityHandle entity in members)
            {
                destination.Add(entity);
            }
        }
    }

    public IReadOnlyList<CellKey> ReadsSince(int startIndex)
    {
        List<CellKey> result = new();
        for (int i = startIndex; i < readLog.Count; i++)
        {
            result.Add(readLog[i]);
        }
        return result;
    }
}

/// <summary>可撤故障注入类别；仅在测试包装层启用，产品代码不被修改。</summary>
internal enum FaultMode
{
    None,
    DropNetChange,
    DuplicateChange,
    ExtraOldCellRead,
    CorruptBandSwitch,
    FirstSnapshotDouble,
    StalePartialCleanup,
    GhostUnrelatedPush,
    CombinedDropNetChange,
    CombinedExtraOldCellRead,
    CombinedCorruptBandSwitch,
    CombinedStaleCleanup
}

/// <summary>可撤故障测试包装：正常模式原样转发产品调用与回调，故障模式在指定观察者/格注入一个可归因错误。</summary>
internal sealed class Subject
{
    private readonly ObserverChangeDispatcher dispatcher;
    private readonly CountingSnapshotSource source;
    private readonly List<FlowBatch> batches = new();
    private readonly List<EntityHandle> scratch = new();

    public Subject(WorldSession owner, CountingSnapshotSource source, long initialPublishedVersion = 0)
    {
        this.source = source;
        dispatcher = new ObserverChangeDispatcher(owner, source, initialPublishedVersion);
        dispatcher.MemberFlow += OnMemberFlow;
    }

    public CountingSnapshotSource Source => source;

    public long LastPublishedVersion => dispatcher.LastPublishedVersion;

    public int ObserverCount => dispatcher.ObserverCount;

    public long SnapshotCellReads => dispatcher.SnapshotCellReads;

    public long LocalRebuilds => dispatcher.LocalRebuilds;

    public long BatchCount => dispatcher.BatchCount;

    public FaultMode Fault { get; set; }

    public ObserverHandle FaultObserver { get; set; }

    public CellKey FaultCell { get; set; }

    public ObserverHandle GhostObserver { get; set; }

    public CellKey GhostCell { get; set; }

    public EntityHandle GhostEntity { get; set; }

    public long GhostVersion { get; set; }

    public Action<ObserverHandle, long, MemberFlowKind, ObserverMemberChange[]>? Hook { get; set; }

    public IReadOnlyList<FlowBatch> Batches => batches;

    public void ClearBatches()
    {
        batches.Clear();
    }

    public MemberDispatchStatus RegisterObserver(ObserverHandle observer, long version, SubscriptionCellSet cells)
    {
        return dispatcher.RegisterObserver(observer, version, cells);
    }

    public MemberDispatchStatus UpdateSubscription(ObserverHandle observer, long version, SubscriptionCellSet nextCells, SubscriptionDiff? diff = null)
    {
        if (Fault == FaultMode.ExtraOldCellRead && observer == FaultObserver)
        {
            source.ReadCell(FaultCell, scratch);
        }
        MemberDispatchStatus status = dispatcher.UpdateSubscription(observer, version, nextCells, diff);
        if (Fault == FaultMode.StalePartialCleanup && observer == FaultObserver && status == MemberDispatchStatus.SnapshotStale)
        {
            dispatcher.RemoveObserver(observer);
        }
        return status;
    }

    public MemberDispatchStatus PublishVersion(long version, ReadOnlySpan<CellMemberDelta> deltas)
    {
        MemberDispatchStatus status = dispatcher.PublishVersion(version, deltas);
        if (Fault == FaultMode.GhostUnrelatedPush && status == MemberDispatchStatus.Applied)
        {
            ObserverMemberChange[] synthetic = new[]
            {
                new ObserverMemberChange(GhostCell, GhostEntity, MemberBand.Visible, true)
            };
            batches.Add(new FlowBatch(GhostObserver, version, MemberFlowKind.Delta, synthetic));
        }
        return status;
    }

    public MemberDispatchStatus ApplyVersion(long version, ReadOnlySpan<CellMemberDelta> deltas, ReadOnlySpan<ObserverSubscriptionUpdate> updates)
    {
        if (Fault == FaultMode.CombinedExtraOldCellRead)
        {
            source.ReadCell(FaultCell, scratch);
        }
        MemberDispatchStatus status = dispatcher.ApplyVersion(version, deltas, updates);
        if (Fault == FaultMode.CombinedStaleCleanup && status == MemberDispatchStatus.SnapshotStale)
        {
            dispatcher.RemoveObserver(FaultObserver);
        }
        return status;
    }

    public MemberDispatchStatus RemoveObserver(ObserverHandle observer)
    {
        return dispatcher.RemoveObserver(observer);
    }

    public bool TryGetLocalState(ObserverHandle observer, out ObserverLocalSnapshot? snapshot)
    {
        return dispatcher.TryGetLocalState(observer, out snapshot);
    }

    private void OnMemberFlow(ObserverHandle observer, long version, MemberFlowKind kind, ReadOnlySpan<ObserverMemberChange> changes)
    {
        List<ObserverMemberChange> transformed = new(changes.Length);
        for (int i = 0; i < changes.Length; i++)
        {
            transformed.Add(changes[i]);
        }
        if (observer == FaultObserver)
        {
            if ((Fault == FaultMode.DropNetChange || Fault == FaultMode.CombinedDropNetChange) && transformed.Count > 0)
            {
                transformed.RemoveAt(transformed.Count - 1);
            }
            else if (Fault == FaultMode.DuplicateChange && transformed.Count > 0)
            {
                transformed.Add(transformed[0]);
            }
            else if (Fault == FaultMode.FirstSnapshotDouble && kind == MemberFlowKind.Snapshot && transformed.Count > 0)
            {
                transformed.Add(transformed[0]);
            }
            else if (Fault == FaultMode.CorruptBandSwitch || Fault == FaultMode.CombinedCorruptBandSwitch)
            {
                for (int i = 0; i < transformed.Count; i++)
                {
                    ObserverMemberChange change = transformed[i];
                    if (change.Cell == FaultCell)
                    {
                        MemberBand flipped = change.Band == MemberBand.Visible ? MemberBand.PreloadOnly : MemberBand.Visible;
                        transformed[i] = new ObserverMemberChange(change.Cell, change.Entity, flipped, change.Added);
                    }
                }
            }
        }
        ObserverMemberChange[] copy = transformed.ToArray();
        batches.Add(new FlowBatch(observer, version, kind, copy));
        Hook?.Invoke(observer, version, kind, copy);
    }
}

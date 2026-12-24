using System;
using System.Collections.Generic;
using System.Linq;
using WorldSpatial.V1.Contracts;
using WorldSpatial.V1.Deadline;
using WorldSpatial.V1.Integration.Deadline;
using WorldSpatial.V1.Integration.PublicFacade;
using WorldSpatial.V1.Ports;

namespace Independent.A21.Observer;

/// <summary>公开入口补充场景的测试侧事件收集器；只复制公开 Changed 回调的净批次。</summary>
internal sealed class CustomRecorder
{
    private readonly Dictionary<ObserverHandle, string> observers;
    private readonly Dictionary<EntityHandle, string> entities;

    public CustomRecorder(Dictionary<ObserverHandle, string> observers, Dictionary<EntityHandle, string> entities)
    {
        this.observers = observers;
        this.entities = entities;
    }

    public List<BatchData> Batches { get; } = new();

    public void OnBatch(ObserverHandle observer, long version, ReadOnlySpan<ZoneChange> changes)
    {
        string observerName = observers.TryGetValue(observer, out string? o) ? o : "unknown";
        List<ChangeData> list = new();
        foreach (ZoneChange change in changes)
        {
            string entityName = entities.TryGetValue(change.Entity, out string? e) ? e : "unknown";
            list.Add(new ChangeData(entityName, change.Old.ToString(), change.New.ToString()));
        }
        Batches.Add(new BatchData(observerName, version, list));
    }

    public void Clear()
    {
        Batches.Clear();
    }
}

/// <summary>公开 IAoiWorld/WorldFrameDriver 补充场景：O01 多格净通知、O02 订阅变化、O03 精判、O04 借用/容量。</summary>
internal static partial class CustomTests
{
    public static void RunAll()
    {
        MultiCellBossOrder(false);
        MultiCellBossOrder(true);
        SubscriptionChanges();
        PrecisionSeparation();
        CallbackIsolationAndReentry();
        AbortInsideCallback();
        BulkCapacityAndInvalidObserver();
        LargeBatchNoTruncation();
    }

    private static PublicAoiWorld CreateWorld(int ownerId)
    {
        DeadlineHostOptions options = new DeadlineHostOptions
        {
            Capacity = 64,
            CellWidth = 8.0,
            SafetyMargin = 0.25,
            TicksPerSecond = 1000,
            PredictionLimitTicks = 200,
            FishSpokes = 256,
            FineCellLimit = 64,
            CoarseCellLimit = 16,
            CoarseRatio = 2,
            StartTick = 0,
            VisibleTicks = 200,
            PreloadTicks = 300,
            ExternalTicks = 500,
            Layer = IndexLayer.Coarse
        };
        return new PublicAoiWorld(new WorldSession(ownerId, 1), DeadlineProviderKind.Reference, options, 32);
    }

    private static ShapeConfig Box(double sizeX, double sizeY, double sizeZ)
    {
        return new ShapeConfig(ShapeKind.Box, default, new Position(sizeX, sizeY, sizeZ), 0, 0);
    }

    private static ViewRect SpanRect(int minX, int maxX, int z = 0)
    {
        return new ViewRect(minX * 8.0, z * 8.0, (maxX + 1) * 8.0 - 0.001, (z + 1) * 8.0 - 0.001);
    }

    private static void ExpectCells(PublicAoiWorld world, EntityHandle handle, string label, params (int X, int Z)[] expected)
    {
        Check.True(world.TryGetPublishedEntity(handle, out HostEntitySnapshot snapshot), label + ".snapshot");
        HashSet<CellKey> actual = new(snapshot.RegisteredCells);
        HashSet<CellKey> wanted = new();
        foreach ((int X, int Z) item in expected)
        {
            wanted.Add(new CellKey(IndexLayer.Coarse, item.X, item.Z));
        }
        Check.True(actual.SetEquals(wanted), label + ".cells");
    }

    private static HashSet<EntityHandle> ReadCell(PublicAoiWorld world, CellKey cell, string label)
    {
        EntityHandle[] buffer = new EntityHandle[16];
        ReadCount count = world.ReadPublishedCell(cell, buffer);
        Check.Equal(count.Status, ReadStatus.Complete, label + ".status");
        HashSet<EntityHandle> result = new();
        for (int i = 0; i < count.Written; i++)
        {
            result.Add(buffer[i]);
        }
        return result;
    }

    private static void ExpectChanges(BatchData batch, string label, params (string Entity, string OldZone, string NewZone)[] expected)
    {
        List<string> actual = batch.Changes.Select(x => x.Entity + ":" + x.OldZone + ">" + x.NewZone)
            .OrderBy(x => x, StringComparer.Ordinal).ToList();
        List<string> wanted = expected.Select(x => x.Entity + ":" + x.OldZone + ">" + x.NewZone)
            .OrderBy(x => x, StringComparer.Ordinal).ToList();
        Check.True(actual.SequenceEqual(wanted), label + ".changes");
    }

    private static void MultiCellBossOrder(bool reverse)
    {
        using PublicAoiWorld world = CreateWorld(reverse ? 71 : 70);
        Dictionary<ObserverHandle, string> obsNames = new();
        Dictionary<EntityHandle, string> entNames = new();
        CustomRecorder recorder = new(obsNames, entNames);
        world.Changed += recorder.OnBatch;
        ViewSpec jiaView = new ViewSpec(SpanRect(1, 2), Oracle.ViewRectCell(3, 0));
        ViewSpec yiView = new ViewSpec(Oracle.ViewRectCell(4, 0), Oracle.ViewRectCell(2, 0));
        ObserverHandle jia;
        ObserverHandle yi;
        if (reverse)
        {
            yi = world.RegisterObserver(yiView);
            obsNames[yi] = "yi";
            jia = world.RegisterObserver(jiaView);
            obsNames[jia] = "jia";
        }
        else
        {
            jia = world.RegisterObserver(jiaView);
            obsNames[jia] = "jia";
            yi = world.RegisterObserver(yiView);
            obsNames[yi] = "yi";
        }
        Check.True(jia != default && yi != default, "O01.register");
        (HashSet<CellKey> jiaV, HashSet<CellKey> jiaU) = Oracle.ResolveView(jiaView);
        (HashSet<CellKey> yiV, HashSet<CellKey> yiU) = Oracle.ResolveView(yiView);
        Check.Equal(world.Tick(0), TickStatus.Published, "baseline.register");
        EntityHandle boss = world.Create(501, new Position(16, 0, 4), Box(15, 1, 1));
        entNames[boss] = "boss";
        Check.True(boss != default, "O01.create");
        Check.Equal(world.GetState(jia, boss), Zone.NotFound, "O01.beforeTick.invisible");
        Check.Equal(world.Tick(1), TickStatus.Published, "publish.1");
        ExpectCells(world, boss, "O01.g12", (1, 0), (2, 0));
        Check.Equal(Oracle.ZoneOf(new HashSet<CellKey> { new(IndexLayer.Coarse, 1, 0), new(IndexLayer.Coarse, 2, 0) }, jiaV, jiaU), world.GetState(jia, boss).ToString(), "O01.init.jia.zone");
        Check.Equal(Oracle.ZoneOf(new HashSet<CellKey> { new(IndexLayer.Coarse, 1, 0), new(IndexLayer.Coarse, 2, 0) }, yiV, yiU), world.GetState(yi, boss).ToString(), "O01.init.yi.zone");
        Check.Equal(world.GetState(jia, boss), Zone.Visible, "O01.init.jia.visible");
        Check.Equal(world.GetState(yi, boss), Zone.Preload, "O01.init.yi.preload");
        Check.Equal(recorder.Batches.Count, 2, "O01.init.batchCount");
        BatchData initJia = recorder.Batches.Single(x => x.Observer == "jia");
        BatchData initYi = recorder.Batches.Single(x => x.Observer == "yi");
        Check.True(initJia.Changes.Count == 1 && initJia.Changes[0].OldZone == "Hidden" && initJia.Changes[0].NewZone == "Visible", "O01.init.jia.change");
        Check.True(initYi.Changes.Count == 1 && initYi.Changes[0].OldZone == "Hidden" && initYi.Changes[0].NewZone == "Preload", "O01.init.yi.change");
        recorder.Clear();
        Check.Equal(world.SetPosition(boss, new Position(24, 0, 4)), WriteStatus.Queued, "O01.move1.status");
        Check.Equal(world.Tick(2), TickStatus.Published, "publish.2");
        ExpectCells(world, boss, "O01.g23", (2, 0), (3, 0));
        Check.Equal(recorder.Batches.Count, 0, "O01.move1.noEvent");
        Check.Equal(world.GetState(jia, boss), Zone.Visible, "O01.move1.jia");
        Check.Equal(world.GetState(yi, boss), Zone.Preload, "O01.move1.yi");
        long versionBefore = world.PublishedVersion;
        Check.Equal(world.SetPosition(boss, new Position(32, 0, 4)), WriteStatus.Queued, "O01.move2.status");
        Check.Equal(world.Tick(3), TickStatus.Published, "publish.3");
        ExpectCells(world, boss, "O01.g34", (3, 0), (4, 0));
        Check.Equal(world.GetState(jia, boss), Zone.Preload, "O01.move2.jia");
        Check.Equal(world.GetState(yi, boss), Zone.Visible, "O01.move2.yi");
        Check.Equal(recorder.Batches.Count, 2, "O01.move2.batchCount");
        BatchData moveJia = recorder.Batches.Single(x => x.Observer == "jia");
        BatchData moveYi = recorder.Batches.Single(x => x.Observer == "yi");
        ExpectChanges(moveJia, "O01.move2.jia", ("boss", "Visible", "Preload"));
        ExpectChanges(moveYi, "O01.move2.yi", ("boss", "Preload", "Visible"));
        Check.Equal(moveJia.Version, world.PublishedVersion, "O01.move2.jia.version");
        Check.Equal(moveYi.Version, world.PublishedVersion, "O01.move2.yi.version");
        Check.True(world.PublishedVersion > versionBefore, "O01.move2.versionAdvance");
    }
}

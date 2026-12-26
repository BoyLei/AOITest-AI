using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using WorldSpatial.V1.Contracts;
using WorldSpatial.V1.Deadline;
using WorldSpatial.V1.Integration.Deadline;
using WorldSpatial.V1.Integration.PublicFacade;
using WorldSpatial.V1.Integration.StaticPresentation;
using WorldSpatial.V1.Presentation;
using WorldSpatial.V1.StaticIndex;

namespace WorldSpatial.Independent.StaticCombinedCampaign;
/// <summary>以独立数学格集合核对真实公共世界及 A17 双流的连续场景回放。</summary>
internal static partial class Program
{
    private static readonly WorldSession owner = new(49002, 7);
    private const int CellWidth = 8;
    private const long SceneA = 101;
    private const long SceneB = 202;
    private const long SharedLocalId = 11;
    private const long LargeLocalId = 12;
    private const double DynamicHalfExtent = 0.25;
    private const double SafetyMargin = 0.25;
    private const int BufferCapacity = 32;
    private static int assertions;
    private static int frames;
    private static int staticTransitions;
    private static int dynamicTransitions;
    private static int dualVersions;
    private static int currentFrame;
    private static string negative = "";
    private static bool negativeApplied;
    /// <summary>独立预言机的二维格坐标。</summary>
    private readonly record struct Cell(int X, int Z);
    /// <summary>业务侧场景与局部编号，独立于产品代次身份。</summary>
    private readonly record struct SceneLocal(long Scene, long Local);
    /// <summary>观察者轨迹的可见格及缓冲半径。</summary>
    private readonly record struct ViewCell(int X, int Z, int Radius);
    /// <summary>真实包输入的一条烘焙实体及原形。</summary>
    private sealed record StaticRow(StaticEntity Entity, BakedCell[] Cells, Position[] Vertices, int[] Triangles);
    /// <summary>由独立几何或明确格集合推演的静态期望。</summary>
    private sealed record OracleStatic(SceneLocal Id, HashSet<Cell> Cells, ShapeConfig Shape, Position Position, Position[] Vertices, int[] Triangles);
    /// <summary>冻结的真实公开场景数据输入。</summary>
    private sealed class Package : IStaticSceneData
    {
        private readonly StaticRow[] rows;
        public Package(long sceneId, params StaticRow[] rows)
        {
            SceneId = sceneId;
            this.rows = rows;
        }

        public long SceneId { get; }
        public int Count => rows.Length;

        public StaticEntity At(int index) => rows[index].Entity;
        public ReadOnlySpan<BakedCell> OccupiedCells(int index) => rows[index].Cells;
        public ReadOnlySpan<Position> OriginalVertices(int index) => rows[index].Vertices;
        public ReadOnlySpan<int> OriginalTriangles(int index) => rows[index].Triangles;
    }

    /// <summary>根据独立整数格模型构建观察范围与对应公开输入。</summary>
    private sealed class OracleView
    {
        public OracleView(ViewCell location)
        {
            Location = location;
            Visible = new HashSet<Cell>
            {
                new(location.X, location.Z)
            };
            Preload = new HashSet<Cell>();
            for (int z = location.Z - location.Radius; z <= location.Z + location.Radius; z++)
            {
                for (int x = location.X - location.Radius; x <= location.X + location.Radius; x++)
                {
                    var cell = new Cell(x, z);
                    if (!Visible.Contains(cell))
                    {
                        Preload.Add(cell);
                    }
                }
            }
        }

        public ViewCell Location { get; }
        public HashSet<Cell> Visible { get; }
        public HashSet<Cell> Preload { get; }
        public ViewSpec Input => new(ViewRectangle(Location.X, Location.Z, Location.X, Location.Z), ViewRectangle(Location.X - Location.Radius, Location.Z - Location.Radius, Location.X + Location.Radius, Location.Z + Location.Radius));
    }

    /// <summary>每观察者当前动态和静态的独立粗态期望。</summary>
    private sealed record Expected(Dictionary<EntityHandle, Zone> Dynamic, Dictionary<StaticKey, Zone> Static);
    /// <summary>真实 A17 边界向两个真实记录器交付 typed 值，外部独立消费者维护资源态镜像。</summary>
    private sealed class Sink : IDualStreamObserverConsumer
    {
        internal readonly ZoneTransitionRecorder DynamicRecorder = new();
        internal readonly StaticZoneTransitionRecorder StaticRecorder = new();
        internal readonly Dictionary<ObserverHandle, Dictionary<EntityHandle, Zone>> DynamicMirror = new();
        internal readonly Dictionary<ObserverHandle, Dictionary<StaticKey, Zone>> StaticMirror = new();
        internal readonly Dictionary<ObserverHandle, long> Baselines = new();
        internal int SnapshotCount;
        public void InstallSnapshot(ObserverHandle observer, long version, ReadOnlySpan<EntityHandle> visible, ReadOnlySpan<EntityHandle> preload, ReadOnlySpan<StaticKey> staticVisible, ReadOnlySpan<StaticKey> staticPreload)
        {
            Dictionary<EntityHandle, Zone> dynamic = new();
            Dictionary<StaticKey, Zone> statics = new();
            foreach (EntityHandle handle in visible)
            {
                Need(dynamic.TryAdd(handle, Zone.Visible), "snapshot.dynamic.visible.unique");
            }

            foreach (EntityHandle handle in preload)
            {
                Need(dynamic.TryAdd(handle, Zone.Preload), "snapshot.dynamic.preload.unique");
            }

            foreach (StaticKey key in staticVisible)
            {
                Need(statics.TryAdd(key, Zone.Visible), "snapshot.static.visible.unique");
            }

            foreach (StaticKey key in staticPreload)
            {
                Need(statics.TryAdd(key, Zone.Preload), "snapshot.static.preload.unique");
            }

            DynamicMirror[observer] = dynamic;
            StaticMirror[observer] = statics;
            Baselines[observer] = version;
            SnapshotCount++;
        }

        public void OnZoneChanged(ZoneTransition transition)
        {
            Apply(DynamicMirror[transition.Observer], transition.Entity, transition.OldZone, transition.NewZone, "sink.dynamic");
            DynamicRecorder.OnZoneChanged(transition);
        }

        public void OnZoneChanged(StaticZoneTransition transition)
        {
            Apply(StaticMirror[transition.Observer], transition.Key, transition.OldZone, transition.NewZone, "sink.static");
            StaticRecorder.OnZoneChanged(transition);
        }

        public void ReleaseObserver(ObserverHandle observer)
        {
            DynamicMirror.Remove(observer);
            StaticMirror.Remove(observer);
            Baselines.Remove(observer);
        }

        private static void Apply<TKey>(Dictionary<TKey, Zone> mirror, TKey key, Zone oldZone, Zone newZone, string label)
            where TKey : notnull
        {
            // The resource mirror does not retain Hidden or NotFound: both mean no resource.
            bool existing = mirror.TryGetValue(key, out Zone actual);
            Need(existing == Relevant(oldZone) && (!existing || actual == oldZone), label + ".old");
            if (Relevant(newZone))
            {
                mirror[key] = newZone;
            }
            else
            {
                mirror.Remove(key);
            }
        }
    }

    /// <summary>真实公开事件的原始批、版本和回调内四份查询见证。</summary>
    private sealed class RawBatches
    {
        private readonly IAoiWorld world;
        private readonly IAoiStaticQueries statics;
        internal readonly List<ZoneTransition> Dynamic = new();
        internal readonly List<StaticZoneTransition> Static = new();
        internal readonly HashSet<(ObserverHandle, long)> DynamicBatches = new();
        internal readonly HashSet<(ObserverHandle, long)> StaticBatches = new();
        public RawBatches(IAoiWorld world, IAoiStaticQueries statics)
        {
            this.world = world;
            this.statics = statics;
            world.Changed += OnDynamic;
            statics.StaticChanged += OnStatic;
        }

        private void OnDynamic(ObserverHandle observer, long version, ReadOnlySpan<ZoneChange> changes)
        {
            CheckCallbackVersion(observer, version);
            Need(changes.Length > 0 && DynamicBatches.Add((observer, version)), "raw.dynamic.single.nonempty");
            foreach (ZoneChange change in changes)
            {
                Dynamic.Add(new ZoneTransition(observer, change.Entity, change.Old, change.New, version));
            }
        }

        private void OnStatic(ObserverHandle observer, long version, ReadOnlySpan<StaticZoneChange> changes)
        {
            CheckCallbackVersion(observer, version);
            Need(changes.Length > 0 && StaticBatches.Add((observer, version)), "raw.static.single.nonempty");
            foreach (StaticZoneChange change in changes)
            {
                Static.Add(new StaticZoneTransition(observer, change.Key, change.Old, change.New, version));
            }
        }

        private void CheckCallbackVersion(ObserverHandle observer, long version)
        {
            EntityHandle[] dynamic = new EntityHandle[BufferCapacity];
            StaticKey[] keys = new StaticKey[BufferCapacity];
            // Both real streams must see the four already-committed lists at the same shared version.
            Need(world.PublishedVersion == version, "raw.callback.world.version");
            ReadCount visible = world.GetVisible(observer, dynamic);
            ReadCount preload = world.GetPreload(observer, dynamic);
            ReadCount staticVisible = statics.GetStaticVisible(observer, keys);
            ReadCount staticPreload = statics.GetStaticPreload(observer, keys);
            Need(Complete(visible, version) && Complete(preload, version) && Complete(staticVisible, version) && Complete(staticPreload, version), "raw.callback.four.version");
        }

        private static bool Complete(ReadCount read, long version) => read.Status == ReadStatus.Complete && read.Version == version && read.Required == read.Written;
    }

    private static bool Relevant(Zone zone) => zone == Zone.Visible || zone == Zone.Preload;
    private static void Need(bool condition, string name)
    {
        assertions++;
        if (!condition)
        {
            Console.WriteLine(JsonSerializer.Serialize(new { label = name, frame = currentFrame, passed = false }));
            throw new InvalidOperationException(name);
        }
    }

    private static ViewRect ViewRectangle(int minX, int minZ, int maxX, int maxZ) => new(CellWidth * minX + 0.125, CellWidth * minZ + 0.125, CellWidth * (maxX + 1) - 0.125, CellWidth * (maxZ + 1) - 0.125);
    private static Position[] LVertices(int offsetX)
    {
        int a = 8 * offsetX;
        // Two rectangular mesh arms, actual world coordinates. The north-east quadrant is absent.
        return new Position[]
        {
            new(a + 1, 0, 1),
            new(a + 15, 0, 1),
            new(a + 15, 0, 7),
            new(a + 1, 0, 7),
            new(a + 1, 0, 7),
            new(a + 7, 0, 7),
            new(a + 7, 0, 15),
            new(a + 1, 0, 15)
        };
    }

    private static int[] LTriangles() => new int[]
    {
        0,
        1,
        2,
        0,
        2,
        3,
        4,
        5,
        6,
        4,
        6,
        7
    };
    private static ShapeConfig Box(double x, double y, double z) => new(ShapeKind.Box, default, new Position(x, y, z), 0, 0);
    private static ShapeConfig Sphere(double radius) => new(ShapeKind.Sphere, default, default, radius, 0);
    private static Package LPackage(int offsetX)
    {
        var shape = Box(14, 0, 14);
        // 烘焙两个独立矩形臂的实际交格，而不是整外包矩形。
        var row = new StaticRow(new StaticEntity(SharedLocalId, new Position(8 * offsetX + 8, 0, 8), shape), BakeLArms(offsetX), LVertices(offsetX), LTriangles());
        return new Package(SceneA, row);
    }

    private static BakedCell[] BakeLArms(int offsetX)
    {
        List<BakedCell> cells = new();
        for (int x = offsetX; x <= offsetX + 1; x++)
        {
            for (int z = 0; z <= 1; z++)
            {
                double minX = x * CellWidth;
                double minZ = z * CellWidth;
                double maxX = minX + CellWidth;
                double maxZ = minZ + CellWidth;
                bool horizontal = minX <= 15 + offsetX * 8 && maxX >= 1 + offsetX * 8 && minZ <= 7 && maxZ >= 1;
                bool vertical = minX <= 7 + offsetX * 8 && maxX >= 1 + offsetX * 8 && minZ <= 15 && maxZ >= 7;
                if (horizontal || vertical)
                {
                    cells.Add(new BakedCell(x, z));
                }
            }
        }

        return cells.ToArray();
    }

    private static OracleStatic LOracle(int offsetX) => new(new SceneLocal(SceneA, SharedLocalId), new HashSet<Cell> { new(offsetX, 0), new(offsetX + 1, 0), new(offsetX, 1) }, Box(14, 0, 14), new Position(8 * offsetX + 8, 0, 8), LVertices(offsetX), LTriangles());
    private static Package SphereLargePackage()
    {
        StaticRow sphere = new(new StaticEntity(SharedLocalId, new Position(28, 0, 12), Sphere(5)), new BakedCell[] { new(3, 0), new(2, 1), new(3, 1), new(4, 1), new(3, 2) }, Array.Empty<Position>(), Array.Empty<int>());
        List<BakedCell> large = new();
        for (int x = 5; x < 11; x++)
        {
            for (int z = 5; z < 11; z++)
            {
                large.Add(new BakedCell(x, z));
            }
        }

        return new Package(SceneB, sphere, new StaticRow(new StaticEntity(LargeLocalId, new Position(64, 0, 64), Box(46, 8, 46)), large.ToArray(), Array.Empty<Position>(), Array.Empty<int>()));
    }

    private static OracleStatic SphereOracle()
    {
        // Independent analytic circle/closed grid rectangle intersection in XZ; corner cells must be absent.
        HashSet<Cell> cells = new();
        for (int x = -1; x <= 12; x++)
        {
            for (int z = -1; z <= 12; z++)
            {
                double nearestX = Math.Clamp(28, CellWidth * x, CellWidth * (x + 1));
                double nearestZ = Math.Clamp(12, CellWidth * z, CellWidth * (z + 1));
                double dx = 28 - nearestX;
                double dz = 12 - nearestZ;
                if (dx * dx + dz * dz <= 25)
                {
                    cells.Add(new Cell(x, z));
                }
            }
        }

        Need(cells.Count == 5 && !cells.Contains(new Cell(2, 2)), "oracle.sphere.five.no.corner");
        return new OracleStatic(new SceneLocal(SceneB, SharedLocalId), cells, Sphere(5), new Position(28, 0, 12), Array.Empty<Position>(), Array.Empty<int>());
    }

    private static OracleStatic LargeOracle()
    {
        // Independent closed AABB overlap, not the package's hard-coded cell range.
        HashSet<Cell> cells = new();
        for (int x = -1; x <= 13; x++)
        {
            for (int z = -1; z <= 13; z++)
            {
                if (8 * (x + 1) >= 41 && 8 * x <= 87 && 8 * (z + 1) >= 41 && 8 * z <= 87)
                {
                    cells.Add(new Cell(x, z));
                }
            }
        }

        Need(cells.Count == 36, "oracle.large.36");
        return new OracleStatic(new SceneLocal(SceneB, LargeLocalId), cells, Box(46, 8, 46), new Position(64, 0, 64), Array.Empty<Position>(), Array.Empty<int>());
    }

    private static Zone State(OracleView view, HashSet<Cell> occupied)
    {
        if (occupied.Overlaps(view.Visible))
        {
            return Zone.Visible;
        }

        return occupied.Overlaps(view.Preload) ? Zone.Preload : Zone.Hidden;
    }

    private static HashSet<Cell> DynamicCells(Position position)
    {
        // Test trajectories leave clear margin at every sample. Do not infer a grid from product output.
        double d = DynamicHalfExtent + SafetyMargin;
        int x = (int)Math.Floor(position.X / CellWidth);
        int z = (int)Math.Floor(position.Z / CellWidth);
        Need((int)Math.Floor((position.X - d) / CellWidth) == x && (int)Math.Floor((position.X + d) / CellWidth) == x && (int)Math.Floor((position.Z - d) / CellWidth) == z && (int)Math.Floor((position.Z + d) / CellWidth) == z, "oracle.dynamic.single.safe.cell");
        return new HashSet<Cell>
        {
            new(x, z)
        };
    }

    private static Dictionary<ObserverHandle, Expected> Model(Dictionary<ObserverHandle, OracleView> views, Dictionary<EntityHandle, Position> dynamic, Dictionary<SceneLocal, OracleStatic> statics, Dictionary<SceneLocal, StaticKey> keys)
    {
        Dictionary<ObserverHandle, Expected> model = new();
        foreach ((ObserverHandle observer, OracleView view)in views)
        {
            Dictionary<EntityHandle, Zone> dynamicStates = new();
            Dictionary<StaticKey, Zone> staticStates = new();
            foreach ((EntityHandle entity, Position position)in dynamic)
            {
                dynamicStates.Add(entity, State(view, DynamicCells(position)));
            }

            foreach ((SceneLocal id, OracleStatic item)in statics)
            {
                staticStates.Add(keys[id], State(view, item.Cells));
            }

            model.Add(observer, new Expected(dynamicStates, staticStates));
        }

        return model;
    }

    private static Dictionary<SceneLocal, StaticKey> ObserveIdentity(PublicAoiWorld host, IAoiStaticQueries statics, Dictionary<SceneLocal, OracleStatic> active, Dictionary<SceneLocal, StaticKey> previous, HashSet<StaticKey> retired, HashSet<long> replacedScenes)
    {
        Dictionary<SceneLocal, StaticKey> result = new();
        foreach ((SceneLocal id, OracleStatic item)in active)
        {
            Need(statics.TryFindStatic(id.Scene, id.Local, out StaticKey key), "identity.actual.find");
            Need(key.Owner == owner && key.SceneId == id.Scene && key.LocalId == id.Local && key.SceneEpoch > 0, "identity.complete.key");
            if (previous.TryGetValue(id, out StaticKey old) && !replacedScenes.Contains(id.Scene))
            {
                Need(old == key, "identity.unrelated.unchanged");
            }

            if (previous.TryGetValue(id, out old) && replacedScenes.Contains(id.Scene))
            {
                retired.Add(old);
                Need(key != old && key.SceneEpoch > old.SceneEpoch, "identity.reload.advanced");
            }

            Need(!retired.Contains(key) && retired.All(previousKey => previousKey.SceneId != key.SceneId || previousKey.LocalId != key.LocalId || previousKey.SceneEpoch < key.SceneEpoch), "identity.retired.never.reused");
            result.Add(id, key);
            // Real previously published A04 snapshot, never used to decide expected occupancy.
            Need(host.TryGetStatic(key, out StaticObjectView view), "geometry.real.original");
            Need(view.Entity.BroadGeometry == item.Shape && view.Entity.WorldPosition == item.Position && view.OriginalVertices.SequenceEqual(item.Vertices) && view.OriginalTriangles.SequenceEqual(item.Triangles), "geometry.real.original.exact");
            Need(view.IsLarge == (item.Cells.Count > 32) && view.CellCount == item.Cells.Count && item.Cells.SetEquals(view.Cells.ToArray().Select(cell => new Cell(cell.X, cell.Z))), "geometry.real.actual.occupation");
        }

        foreach ((SceneLocal id, StaticKey old)in previous)
        {
            if (!active.ContainsKey(id))
            {
                retired.Add(old);
                Need(!statics.TryFindStatic(id.Scene, id.Local, out StaticKey absent) && absent == default, "identity.actual.unloaded.lookup");
            }
        }

        foreach (StaticKey old in retired)
        {
            Need(!host.TryGetStatic(old, out _), "identity.actual.old.key.rejected");
        }

        return result;
    }

    private static void ValidateReads(IAoiWorld world, IAoiStaticQueries statics, long version, Dictionary<ObserverHandle, Expected> expected, HashSet<StaticKey> retired, string stage)
    {
        Need(world.PublishedVersion == version, stage + ".world.version");
        foreach ((ObserverHandle observer, Expected model)in expected)
        {
            foreach ((EntityHandle entity, Zone zone)in model.Dynamic)
            {
                Need(world.GetState(observer, entity) == zone, stage + ".dynamic.single");
            }

            foreach ((StaticKey key, Zone zone)in model.Static)
            {
                Need(statics.GetStaticState(observer, key) == zone, stage + ".static.single");
            }

            foreach (StaticKey key in retired)
            {
                Need(statics.GetStaticState(observer, key) == Zone.NotFound, stage + ".static.retired");
            }

            EntityHandle[] dv = new EntityHandle[BufferCapacity];
            EntityHandle[] dp = new EntityHandle[BufferCapacity];
            StaticKey[] sv = new StaticKey[BufferCapacity];
            StaticKey[] sp = new StaticKey[BufferCapacity];
            ReadCount dcV = world.GetVisible(observer, dv);
            ReadCount dcP = world.GetPreload(observer, dp);
            ReadCount scV = statics.GetStaticVisible(observer, sv);
            ReadCount scP = statics.GetStaticPreload(observer, sp);
            CheckList(dcV, dv, model.Dynamic, Zone.Visible, version, stage + ".dynamic.visible");
            CheckList(dcP, dp, model.Dynamic, Zone.Preload, version, stage + ".dynamic.preload");
            CheckList(scV, sv, model.Static, Zone.Visible, version, stage + ".static.visible");
            CheckList(scP, sp, model.Static, Zone.Preload, version, stage + ".static.preload");
        }
    }

    private static void CheckList<TKey>(ReadCount read, TKey[] destination, Dictionary<TKey, Zone> model, Zone zone, long version, string label)
        where TKey : notnull
    {
        HashSet<TKey> expected = model.Where(pair => pair.Value == zone).Select(pair => pair.Key).ToHashSet();
        Need(read.Status == ReadStatus.Complete && read.Version == version && read.Required == expected.Count && read.Written == expected.Count, label + ".count.version");
        HashSet<TKey> actual = new(destination.AsSpan(0, read.Written).ToArray());
        Need(actual.Count == read.Written && actual.SetEquals(expected), label + ".keys");
    }

    private static void ValidateMirror(Sink sink, Dictionary<ObserverHandle, Expected> model)
    {
        foreach ((ObserverHandle observer, Expected state)in model)
        {
            Need(MapEqual(sink.DynamicMirror[observer], state.Dynamic), "mirror.dynamic");
            Need(MapEqual(sink.StaticMirror[observer], state.Static), "mirror.static");
        }
    }

    private static bool MapEqual<TKey>(Dictionary<TKey, Zone> actual, Dictionary<TKey, Zone> expected)
        where TKey : notnull => actual.Count == expected.Count(pair => Relevant(pair.Value)) && expected.All(pair => !Relevant(pair.Value) ? !actual.ContainsKey(pair.Key) : actual.TryGetValue(pair.Key, out Zone value) && value == pair.Value);
    private static List<ZoneTransition> ExpectedDynamicDelta(Dictionary<ObserverHandle, Expected> old, Dictionary<ObserverHandle, Expected> current, long version)
    {
        List<ZoneTransition> result = new();
        foreach ((ObserverHandle observer, Expected next)in current)
        {
            foreach ((EntityHandle entity, Zone target)in next.Dynamic)
            {
                Zone source = old[observer].Dynamic[entity];
                if (source != target)
                {
                    result.Add(new ZoneTransition(observer, entity, source, target, version));
                }
            }
        }

        return result;
    }

    private static List<StaticZoneTransition> ExpectedStaticDelta(Dictionary<ObserverHandle, Expected> old, Dictionary<ObserverHandle, Expected> current, long version)
    {
        List<StaticZoneTransition> result = new();
        foreach ((ObserverHandle observer, Expected next)in current)
        {
            Dictionary<StaticKey, Zone> before = old[observer].Static;
            foreach (StaticKey key in before.Keys.Union(next.Static.Keys))
            {
                Zone source = before.TryGetValue(key, out Zone a) ? a : Zone.NotFound;
                Zone target = next.Static.TryGetValue(key, out Zone b) ? b : Zone.NotFound;
                if (source != target && (Relevant(source) || Relevant(target)))
                {
                    result.Add(new StaticZoneTransition(observer, key, source, target, version));
                }
            }
        }

        return result;
    }

    private static void CompareDelta<T>(IEnumerable<T> actual, List<T> expected, string label)
        where T : notnull
    {
        T[] values = actual.ToArray();
        Need(values.Length == expected.Count && values.Distinct().Count() == values.Length && values.ToHashSet().SetEquals(expected), label);
    }

    private static void CheckBatches(RawBatches raw, Sink sink, int oldRawDynamic, int oldRawStatic, int oldSinkDynamic, int oldSinkStatic, List<ZoneTransition> expectDynamic, List<StaticZoneTransition> expectStatic, long version)
    {
        CompareDelta(raw.Dynamic.Skip(oldRawDynamic), expectDynamic, "delta.raw.dynamic");
        CompareDelta(raw.Static.Skip(oldRawStatic), expectStatic, "delta.raw.static");
        CompareDelta(sink.DynamicRecorder.Transitions.Skip(oldSinkDynamic), expectDynamic, "delta.A17.dynamic");
        IEnumerable<StaticZoneTransition> staticReceived = sink.StaticRecorder.Transitions.Skip(oldSinkStatic);
        if (negative == "--negative=drop-static" && !negativeApplied && expectStatic.Count > 0)
        {
            negativeApplied = true;
            staticReceived = staticReceived.Skip(1);
        }

        CompareDelta(staticReceived, expectStatic, "delta.A17.static");
        foreach (ObserverHandle observer in expectDynamic.Select(e => e.Observer).Intersect(expectStatic.Select(e => e.Observer)))
        {
            Need(raw.DynamicBatches.Contains((observer, version)) && raw.StaticBatches.Contains((observer, version)), "delta.both.flows.same.version");
            dualVersions++;
        }

        staticTransitions += expectStatic.Count;
        dynamicTransitions += expectDynamic.Count;
    }

    /// <summary>记录实际通知、A17记录值与数学期望，及已经通过四列表和每键核对的状态。</summary>
    private static void TraceFrame(int frame, long tick, long version, Dictionary<ObserverHandle, Expected> model, List<ZoneTransition> expectedDynamic, List<StaticZoneTransition> expectedStatic, RawBatches raw, Sink sink, int oldRawDynamic, int oldRawStatic, int oldSinkDynamic, int oldSinkStatic)
    {
        Console.WriteLine(JsonSerializer.Serialize(new { frame, tick, version, staticDelta = expectedStatic.Count, dynamicDelta = expectedDynamic.Count, model = model.Select(pair => new { observer = pair.Key, dynamic = pair.Value.Dynamic.Select(item => new { key = item.Key, zone = item.Value }), statics = pair.Value.Static.Select(item => new { key = item.Key, zone = item.Value }) }), expectedDynamic, expectedStatic, rawDynamic = raw.Dynamic.Skip(oldRawDynamic), rawStatic = raw.Static.Skip(oldRawStatic), recorderDynamic = sink.DynamicRecorder.Transitions.Skip(oldSinkDynamic), recorderStatic = sink.StaticRecorder.Transitions.Skip(oldSinkStatic), passed = true }));
    }

    private static void Initialize(DualStreamObserverBinding binding, Sink sink, ObserverHandle observer, long version, bool expectShort)
    {
        EntityHandle[] dv = new EntityHandle[BufferCapacity];
        EntityHandle[] dp = new EntityHandle[BufferCapacity];
        StaticKey[] sv = new StaticKey[BufferCapacity];
        StaticKey[] sp = new StaticKey[BufferCapacity];
        if (expectShort)
        {
            int oldSnapshots = sink.SnapshotCount;
            Need(!binding.TryCompleteInitialization(observer, dv, dp, Span<StaticKey>.Empty, sp, out DualStreamReadCounts miss) && miss.StaticVisible.Status == ReadStatus.InsufficientCapacity && miss.StaticVisible.Required > 0 && miss.StaticVisible.Written == 0 && sink.SnapshotCount == oldSnapshots, "initial.short.four.no.install");
        }

        Need(binding.TryCompleteInitialization(observer, dv, dp, sv, sp, out DualStreamReadCounts reads) && reads.Visible.Version == version && reads.Preload.Version == version && reads.StaticVisible.Version == version && reads.StaticPreload.Version == version && sink.Baselines[observer] == version, "initial.actual.four.same.version");
    }

    private static readonly ViewCell[] pathA =
    {
        new(0, 0, 1),
        new(1, 0, 1),
        new(1, 1, 0),
        new(0, 1, 1),
        new(1, 1, 1),
        new(2, 1, 1),
        new(3, 1, 1),
        new(4, 1, 0),
        new(4, 2, 1),
        new(4, 2, 1),
        new(5, 3, 1),
        new(5, 4, 1),
        new(5, 5, 1),
        new(6, 5, 1),
        new(6, 6, 1),
        new(7, 6, 1),
        new(8, 6, 1)
    };
    private static readonly ViewCell[] pathB =
    {
        new(6, 6, 1),
        new(5, 6, 1),
        new(5, 5, 1),
        new(4, 5, 1),
        new(4, 4, 1),
        new(4, 3, 1),
        new(4, 2, 0),
        new(4, 1, 1),
        new(3, 2, 0),
        new(3, 1, 1),
        new(2, 2, 0),
        new(2, 1, 1),
        new(1, 1, 0),
        new(1, 0, 1),
        new(0, 0, 1),
        new(0, 1, 1),
        new(1, 1, 1)
    };
    private static Position PositionA(int frame) => new(3 + 4 * frame, 0, 11);
    private static Position PositionB(int frame)
    {
        int p = frame <= 12 ? 51 - 4 * frame : 3 + 4 * (frame - 12);
        return new Position(p, 0, p);
    }

    private static void Run()
    {
        using PublicAoiWorld host = new(owner, DeadlineProviderKind.FishMMO, new DeadlineHostOptions { CellWidth = CellWidth, SafetyMargin = SafetyMargin, Capacity = 4, PredictionLimitTicks = 200 });
        IAoiWorld world = host;
        IAoiStaticQueries statics = host;
        Need(host.ProviderKind == DeadlineProviderKind.FishMMO && host.ProviderId == "fishmmo-timerwheel-1155a0dee2f9", "world.actual.fish");
        Sink sink = new();
        using DualStreamObserverBinding binding = new(world, sink);
        RawBatches raw = new(world, statics);
        OracleStatic l = LOracle(0);
        OracleStatic sphere = SphereOracle();
        OracleStatic large = LargeOracle();
        Dictionary<SceneLocal, OracleStatic> active = new()
        {
            [l.Id] = l,
            [sphere.Id] = sphere,
            [large.Id] = large
        };
        HashSet<StaticKey> retired = new();
        Need(world.ImportStatic(LPackage(0)) == WriteStatus.Queued && world.ImportStatic(SphereLargePackage()) == WriteStatus.Queued, "initial.stage.real.packages");
        Need(!statics.TryFindStatic(SceneA, SharedLocalId, out StaticKey queued) && queued == default, "initial.stage.not.published");
        EntityHandle first = world.Create(SharedLocalId, PositionA(0), Box(0.5, 0.5, 0.5));
        EntityHandle second = world.Create(77, PositionB(0), Box(0.5, 0.5, 0.5));
        Need(first != default && second != default && first != second, "initial.dynamic.identity");
        OracleView initialA = new(pathA[0]);
        OracleView initialB = new(pathB[0]);
        ObserverHandle observerA = world.RegisterObserver(initialA.Input);
        ObserverHandle observerB = world.RegisterObserver(initialB.Input);
        Need(observerA != default && observerB != default && observerA != observerB && binding.BeginInitialization(observerA) && binding.BeginInitialization(observerB), "initial.observers.and.real.dual.binding");
        Need(world.Tick(0) == TickStatus.Published && world.PublishedVersion == 1 && host.StaticSceneCount == 2 && host.StaticEntityCount == 3 && host.StaticLargeCount == 1, "initial.single.real.commit");
        Need(raw.Dynamic.Count == 0 && raw.Static.Count == 0 && sink.DynamicRecorder.Count == 0 && sink.StaticRecorder.Count == 0, "initial.silent.both");
        Dictionary<SceneLocal, StaticKey> keys = ObserveIdentity(host, statics, active, new(), retired, new());
        Need(keys[l.Id] != keys[sphere.Id] && keys[l.Id].LocalId == keys[sphere.Id].LocalId && world.TryFindById(SharedLocalId, out EntityHandle actualDynamic) && actualDynamic == first, "identity.same.local.across.scenes.and.dynamic.separate");
        Dictionary<ObserverHandle, OracleView> views = new()
        {
            [observerA] = initialA,
            [observerB] = initialB
        };
        Dictionary<EntityHandle, Position> positions = new()
        {
            [first] = PositionA(0),
            [second] = PositionB(0)
        };
        Dictionary<ObserverHandle, Expected> previous = Model(views, positions, active, keys);
        ValidateReads(world, statics, 1, previous, retired, "frame.final");
        Initialize(binding, sink, observerA, 1, true);
        Initialize(binding, sink, observerB, 1, false);
        Need(sink.SnapshotCount == 2, "initial.two.snapshots");
        ValidateMirror(sink, previous);
        frames++;
        TraceFrame(0, 0, 1, previous, new(), new(), raw, sink, 0, 0, 0, 0);
        for (int frame = 1; frame < pathA.Length; frame++)
        {
            currentFrame = frame;
            long before = world.PublishedVersion;
            int oldRawDynamic = raw.Dynamic.Count;
            int oldRawStatic = raw.Static.Count;
            int oldSinkDynamic = sink.DynamicRecorder.Count;
            int oldSinkStatic = sink.StaticRecorder.Count;
            OracleView nextA = new(pathA[frame]);
            OracleView nextB = new(pathB[frame]);
            Need(world.UpdateObserver(observerA, nextA.Input) == WriteStatus.Queued && world.UpdateObserver(observerB, nextB.Input) == WriteStatus.Queued, "frame.stage.observers");
            Position newA = PositionA(frame);
            Position newB = PositionB(frame);
            Need(world.SetPosition(first, newA) == WriteStatus.Queued && world.SetPosition(second, newB) == WriteStatus.Queued, "frame.stage.continuous.poses");
            HashSet<long> replaced = new();
            if (frame == 4)
            {
                Need(world.UnloadStatic(SceneA) == WriteStatus.Queued && world.ImportStatic(LPackage(1)) == WriteStatus.Queued, "frame.real.reload.L.same.commit");
                Need(statics.TryFindStatic(SceneA, SharedLocalId, out StaticKey stagedOld) && stagedOld == keys[l.Id], "frame.reload.old.key.until.commit");
                l = LOracle(1);
                active[l.Id] = l;
                replaced.Add(SceneA);
            }
            else if (frame == 9)
            {
                Need(world.UnloadStatic(SceneB) == WriteStatus.Queued, "frame.real.unload.B");
                active.Remove(sphere.Id);
                active.Remove(large.Id);
            }
            else if (frame == 10)
            {
                Need(world.ImportStatic(SphereLargePackage()) == WriteStatus.Queued, "frame.real.reimport.B");
                active[sphere.Id] = sphere;
                active[large.Id] = large;
            }

            ValidateReads(world, statics, before, previous, retired, "frame.before");
            Need(raw.Dynamic.Count == oldRawDynamic && raw.Static.Count == oldRawStatic && sink.DynamicRecorder.Count == oldSinkDynamic && sink.StaticRecorder.Count == oldSinkStatic, "frame.no.precommit.notification");
            long tick = frame * 200L;
            Need(world.Tick(tick) == TickStatus.Published && world.PublishedVersion == before + 1 && host.NowTick == tick, "frame.single.shared.version");
            Need(host.StaticSceneCount == (frame == 9 ? 1 : 2) && host.StaticEntityCount == active.Count && host.StaticLargeCount == (frame == 9 ? 0 : 1), "frame.real.scene.counts");
            keys = ObserveIdentity(host, statics, active, keys, retired, replaced);
            views[observerA] = nextA;
            views[observerB] = nextB;
            positions[first] = newA;
            positions[second] = newB;
            Dictionary<ObserverHandle, Expected> expected = Model(views, positions, active, keys);
            if (negative == "--negative=fill-hole" && frame == 2)
            {
                // Deliberate test-oracle corruption only. The actual package and product are unchanged.
                expected[observerA].Static[keys[l.Id]] = Zone.Visible;
                negativeApplied = true;
            }

            ValidateReads(world, statics, before + 1, expected, retired, "frame.final");
            if (frame == 2)
            {
                Need(statics.GetStaticState(observerA, keys[l.Id]) == Zone.Hidden, "L.hole.true.hidden");
            }

            if (frame == 4)
            {
                Need(statics.GetStaticState(observerA, keys[l.Id]) == Zone.Visible, "L.reload.real.new.arm");
            }

            if (frame == 10)
            {
                Need(statics.GetStaticState(observerB, keys[sphere.Id]) == Zone.Hidden, "sphere.corner.true.hidden");
            }

            List<ZoneTransition> expectDynamic = ExpectedDynamicDelta(previous, expected, before + 1);
            List<StaticZoneTransition> expectStatic = ExpectedStaticDelta(previous, expected, before + 1);
            CheckBatches(raw, sink, oldRawDynamic, oldRawStatic, oldSinkDynamic, oldSinkStatic, expectDynamic, expectStatic, before + 1);
            ValidateMirror(sink, expected);
            Need(!binding.NeedsReconcile(observerA) && !binding.NeedsReconcile(observerB), "frame.real.sink.complete");
            Need(host.CallbackFailures.Count == 0 && host.ObserverSyncFailures == 0 && host.PublishFailures == 0, "frame.no.real.callback.or.publish.failure");
            previous = expected;
            frames++;
            TraceFrame(frame, tick, before + 1, expected, expectDynamic, expectStatic, raw, sink, oldRawDynamic, oldRawStatic, oldSinkDynamic, oldSinkStatic);
        }

        currentFrame = pathA.Length;
        long finalVersion = world.PublishedVersion;
        int finalStatic = raw.Static.Count;
        int finalDynamic = raw.Dynamic.Count;
        Need(world.Tick((pathA.Length - 1) * 200L) == TickStatus.Unchanged && world.PublishedVersion == finalVersion, "repeat.same.tick.unchanged");
        Need(world.Tick(pathA.Length * 200L) == TickStatus.Unchanged && world.PublishedVersion == finalVersion && host.NowTick == pathA.Length * 200L, "empty.advance.no.version");
        ValidateReads(world, statics, finalVersion, previous, retired, "final.empty");
        Need(raw.Static.Count == finalStatic && raw.Dynamic.Count == finalDynamic, "final.empty.no.callback");
        Need(staticTransitions > 0 && dynamicTransitions > 0 && dualVersions > 0 && retired.Count == 3, "campaign.real.negative.and.dual.coverage");
        ObserverHandle invalid = new(owner, observerA.Slot, observerA.Generation + 100);
        StaticKey sentinel = new(owner, SceneA, 99999, 9001);
        StaticKey[] buffer =
        {
            sentinel
        };
        ReadCount invalidRead = statics.GetStaticVisible(invalid, buffer);
        Need(invalidRead.Status == ReadStatus.InvalidObserver && invalidRead.Required == 0 && invalidRead.Written == 0 && invalidRead.Version == finalVersion && buffer[0] == sentinel, "negative.invalid.observer.no.write");
        Need(statics.GetStaticState(invalid, keys[l.Id]) == Zone.NotFound, "negative.invalid.observer.notfound");
        StaticKey foreign = new(new WorldSession(owner.WorldId, owner.SessionId + 1), SceneA, SharedLocalId, keys[l.Id].SceneEpoch);
        Need(statics.GetStaticState(observerA, foreign) == Zone.NotFound, "negative.foreign.key.notfound");
        Need(sink.SnapshotCount == 2 && binding.Unbind(observerA) && binding.Unbind(observerB) && sink.StaticMirror.Count == 0 && sink.DynamicMirror.Count == 0, "final.real.unbind");
        Need(negative.Length == 0, "negative.control.must.fail");
    }

    private static int Main(string[] args)
    {
        if (args.Length == 1 && args[0] is "--precision" or "--precision-negative-hole")
        {
            return RunPrecisionMode(args[0] == "--precision-negative-hole");
        }

        negative = args.Length == 0 ? "" : args[0];
        if (args.Length > 1 || negative is not ("" or "--negative=fill-hole" or "--negative=drop-static"))
        {
            Console.Error.WriteLine("Unsupported campaign mode.");
            return 2;
        }

        try
        {
            Run();
            Console.WriteLine(JsonSerializer.Serialize(new { summary = true, assertions, frames, staticTransitions, dynamicTransitions, dualVersions, negativeApplied, failures = 0 }));
            return 0;
        }
        catch (Exception error)
        {
            Console.WriteLine(JsonSerializer.Serialize(new { summary = true, assertions, frames, staticTransitions, dynamicTransitions, dualVersions, negativeApplied, failures = 1, error = error.Message }));
            return 1;
        }
    }
}

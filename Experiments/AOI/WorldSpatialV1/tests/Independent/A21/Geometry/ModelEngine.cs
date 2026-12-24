using System;
using System.Collections.Generic;
using WorldSpatial.V1.Contracts;

namespace A21GeometryIndependent;

/// <summary>独立黑盒整帧 oracle 状态机：从固定输入与合同推导逐帧版本、几何、观察者、静态与精判期望。</summary>
internal sealed partial class CampaignEngine
{
    private readonly Dictionary<string, ModelEntity> entities = new Dictionary<string, ModelEntity>();
    private readonly Dictionary<string, ModelObserver> observers = new Dictionary<string, ModelObserver>();
    private readonly List<ModelObserver> observerOrder = new List<ModelObserver>();
    private readonly ModelStatic staticModel;
    // 独立测试侧的命令日志，不借用产品世界或 Tick 计算期望。
    private readonly List<Action> pending = new List<Action>();
    private readonly Dictionary<string, bool> reserved = new(StringComparer.Ordinal);
    private bool inputChangesOtherState;
    private bool duePublishes;
    private readonly List<ExpectedFrame> frames = new List<ExpectedFrame>();
    private readonly HashSet<string> builtBodies = new HashSet<string>(StringComparer.Ordinal);
    private List<ProbeDef> probes = new List<ProbeDef>();
    private List<ExpectedOp> ops = new List<ExpectedOp>();
    private List<ExpectedCallback> callbacks = new List<ExpectedCallback>();
    private long version;
    private long versionBefore;
    private long currentTick;
    private string currentKind = "";

    public CampaignEngine(List<GridCell> queryProbes, List<(long Scene, long Local)> identityProbes)
    {
        staticModel = new ModelStatic(queryProbes, identityProbes);
    }

    public IReadOnlyList<ExpectedFrame> Frames => frames;

    public void BeginFrame(long tick, string kind)
    {
        ops = new List<ExpectedOp>();
        callbacks = new List<ExpectedCallback>();
        pending.Clear();
        reserved.Clear();
        inputChangesOtherState = false;
        duePublishes = false;
        probes = new List<ProbeDef>();
        currentTick = tick;
        currentKind = kind;
        versionBefore = version;
    }

    public void SetProbes(params ProbeDef[] frameProbes)
    {
        probes = new List<ProbeDef>(frameProbes);
    }

    public void EndFrame()
    {
        PublishFrame();
        ExpectedFrame frame = new ExpectedFrame
        {
            Tick = currentTick,
            Kind = currentKind,
            TickStatus = version == versionBefore ? "Unchanged" : "Published",
            VersionBefore = versionBefore,
            VersionAfter = version,
            Ops = new List<ExpectedOp>(ops),
            Callbacks = new List<ExpectedCallback>(callbacks)
        };
        foreach (KeyValuePair<string, ModelEntity> pair in entities)
        {
            ModelEntity e = pair.Value;
            ExpectedEntity expected = new ExpectedEntity { Key = e.Key, Present = e.Present };
            if (e.Present)
            {
                expected.Position = e.Position;
                expected.Orientation = e.Orientation;
                expected.Shape = e.Shape;
                expected.PoseVersion = e.PoseVersion;
                expected.ShapeVersion = e.ShapeVersion;
                expected.FatBounds = e.Fat;
                expected.TightBounds = e.Tight;
                expected.RegisteredCells = e.G;
                expected.Route = e.Route;
            }
            frame.Entities[e.Key] = expected;
        }
        for (int i = 0; i < observerOrder.Count; i++)
        {
            ModelObserver observer = observerOrder[i];
            ExpectedObserver expected = new ExpectedObserver
            {
                Key = observer.Key,
                Valid = true,
                VisibleCell = observer.Visible,
                PreloadOnlyCell = observer.PreloadOnly
            };
            List<string> visibleKeys = new List<string>();
            List<string> preloadKeys = new List<string>();
            foreach (KeyValuePair<string, ModelEntity> pair in entities)
            {
                string zone = pair.Value.Present ? FigureRules.ZoneFor(pair.Value.Published, observer.Visible, observer.PreloadOnly) : "NotFound";
                expected.Zones[pair.Key] = zone;
                if (zone == "Visible")
                {
                    visibleKeys.Add(pair.Key);
                }
                else if (zone == "Preload")
                {
                    preloadKeys.Add(pair.Key);
                }
            }
            visibleKeys.Sort(StringComparer.Ordinal);
            preloadKeys.Sort(StringComparer.Ordinal);
            expected.Visible = visibleKeys;
            expected.Preload = preloadKeys;
            frame.Observers[observer.Key] = expected;
        }
        foreach (KeyValuePair<string, ModelEntity> pair in entities)
        {
            ModelEntity entity = pair.Value;
            if (!entity.Present)
            {
                continue;
            }
            for (int i = 0; i < entity.Published.Length; i++)
            {
                string cellText = FigureRules.CellKeyText(entity.Published[i]);
                if (!frame.Buckets.TryGetValue(cellText, out SortedSet<string> members))
                {
                    members = new SortedSet<string>(StringComparer.Ordinal);
                    frame.Buckets.Add(cellText, members);
                }
                members.Add(entity.Key);
            }
        }
        frame.Static = staticModel.Snapshot();
        frame.Precision = BuildPrecision();
        frames.Add(frame);
    }


    private static string ClassifyCell(GridCell cell, ProbeDef probe)
    {
        double minX = cell.X * FigureRules.CellWidth;
        double maxX = (cell.X + 1) * FigureRules.CellWidth;
        double minZ = cell.Z * FigureRules.CellWidth;
        double maxZ = (cell.Z + 1) * FigureRules.CellWidth;
        if (maxX < probe.MinX || minX > probe.MaxX || maxZ < probe.MinZ || minZ > probe.MaxZ)
        {
            return "Outside";
        }
        if (probe.Unbounded && probe.MinX <= minX && maxX <= probe.MaxX && probe.MinZ <= minZ && maxZ <= probe.MaxZ)
        {
            return "Inside";
        }
        return "Boundary";
    }

    private List<ExpectedPrecision> BuildPrecision()
    {
        List<ExpectedPrecision> result = new List<ExpectedPrecision>();
        for (int i = 0; i < probes.Count; i++)
        {
            ProbeDef probe = probes[i];
            if (!entities.TryGetValue(probe.Entity, out ModelEntity entity) || !entity.Present)
            {
                result.Add(new ExpectedPrecision { Observer = probe.Observer, Entity = probe.Entity });
                continue;
            }
            GridCell[] coverage = FigureRules.DistinctSorted(entity.Published);
            List<string> coverageText = new List<string>();
            bool allInside = true;
            bool allOutside = true;
            for (int c = 0; c < coverage.Length; c++)
            {
                coverageText.Add(FigureRules.CellKeyText(coverage[c]));
                string relation = ClassifyCell(coverage[c], probe);
                if (relation == "Inside")
                {
                    allOutside = false;
                }
                else if (relation == "Outside")
                {
                    allInside = false;
                }
                else
                {
                    allInside = false;
                    allOutside = false;
                }
            }
            coverageText.Sort(StringComparer.Ordinal);
            string decision;
            string verdict;
            bool bodyBuilt = false;
            if (probe.Proved && coverage.Length > 0 && allInside)
            {
                decision = "FullInsideProof";
                verdict = "Visible";
            }
            else if (probe.Proved && coverage.Length > 0 && allOutside)
            {
                decision = "FullOutsideProof";
                verdict = "Outside";
            }
            else
            {
                decision = "ExactGeometry";
                verdict = entity.Tight.Intersects(probe) ? "Visible" : "Outside";
                string bodyKey = entity.Key + "|" + entity.PoseVersion + "|" + entity.ShapeVersion;
                if (builtBodies.Add(bodyKey))
                {
                    bodyBuilt = true;
                }
            }
            result.Add(new ExpectedPrecision
            {
                Observer = probe.Observer,
                Entity = probe.Entity,
                Built = true,
                Layer = "Coarse",
                RegistrationVersion = version,
                IsComplete = probe.Proved,
                CoverageCells = coverageText,
                Evaluated = true,
                Verdict = verdict,
                Decision = decision,
                FromCache = false,
                BodyBuilt = bodyBuilt
            });
        }
        return result;
    }
}

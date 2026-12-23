using System;
using System.Collections.Generic;
using WorldSpatial.V1.Contracts;

namespace A21GeometryIndependent;

/// <summary>独立 oracle 的单实体几何状态：G、发布格、路由、紧致与安全余量边界及版本。</summary>
internal sealed class ModelEntity
{
    public string Key { get; set; } = "";
    public bool Present { get; set; }
    public Position Position { get; set; }
    public Rotation Orientation { get; set; } = Rotation.Identity;
    public ShapeConfig Shape { get; set; }
    public long PoseVersion { get; set; } = 1;
    public long ShapeVersion { get; set; } = 1;
    public ExpectedBox Tight { get; set; }
    public ExpectedBox Fat { get; set; }
    public GridCell[] G { get; set; } = Array.Empty<GridCell>();
    public GridCell[] Published { get; set; } = Array.Empty<GridCell>();
    public string Route { get; set; } = "Fine";
    public SortedSet<string> A07Keys { get; set; } = new SortedSet<string>(StringComparer.Ordinal);
    public bool Explicit { get; set; }
}

/// <summary>独立 oracle 的观察者视域：可见单格与仅预载单格。</summary>
internal sealed class ModelObserver
{
    public string Key { get; set; } = "";
    public GridCell Visible { get; set; }
    public GridCell PreloadOnly { get; set; }
}

/// <summary>下一提交批中的单条暂存操作意图。</summary>
internal sealed class ModelPending
{
    public string Kind { get; set; } = "";
    public string Key { get; set; } = "";
    public Position Position { get; set; }
    public GridCell[] Cells { get; set; } = Array.Empty<GridCell>();
    public GridCell Visible { get; set; }
    public GridCell PreloadOnly { get; set; }
}

/// <summary>静态场景包的一次导入纪元。</summary>
internal sealed class ModelLoadedPackage
{
    public ModelLoadedPackage(FixturePackage package, long epoch)
    {
        Package = package;
        Epoch = epoch;
    }

    public FixturePackage Package { get; }
    public long Epoch { get; }
}

/// <summary>静态场景独立 oracle：按固定夹具与导入/卸载输入推导场景数、实体数、版本、查询与身份视图。</summary>
internal sealed class ModelStatic
{
    private readonly Dictionary<long, ModelLoadedPackage> loaded = new Dictionary<long, ModelLoadedPackage>();
    private readonly List<GridCell> queryProbes;
    private readonly List<(long Scene, long Local)> identityProbes;
    private long nextEpoch;
    private long version;
    private int entityCount;

    public ModelStatic(List<GridCell> queryProbes, List<(long Scene, long Local)> identityProbes)
    {
        this.queryProbes = queryProbes;
        this.identityProbes = identityProbes;
    }

    public void Import(string packageId)
    {
        FixturePackage package = FigureRules.ResolvePackage(packageId);
        long epoch = ++nextEpoch;
        loaded.Add(package.SceneId, new ModelLoadedPackage(package, epoch));
        version++;
        entityCount += package.Rows.Length;
    }

    public void Unload(long sceneId)
    {
        if (loaded.Remove(sceneId, out ModelLoadedPackage removed))
        {
            entityCount -= removed.Package.Rows.Length;
            version++;
        }
    }

    public ExpectedStatic Snapshot()
    {
        ExpectedStatic result = new ExpectedStatic { Scenes = loaded.Count, Entities = entityCount, Version = version };
        for (int i = 0; i < queryProbes.Count; i++)
        {
            GridCell probe = queryProbes[i];
            SortedSet<string> keys = new SortedSet<string>(StringComparer.Ordinal);
            foreach (ModelLoadedPackage item in loaded.Values)
            {
                FixtureRow[] rows = item.Package.Rows;
                for (int r = 0; r < rows.Length; r++)
                {
                    for (int c = 0; c < rows[r].Cells.Length; c++)
                    {
                        if (rows[r].Cells[c].Equals(probe))
                        {
                            keys.Add("s" + item.Package.SceneId + ":l" + rows[r].LocalId + ":e" + item.Epoch);
                            break;
                        }
                    }
                }
            }
            result.Queries.Add(probe.X + "," + probe.Z + "=>" + string.Join(",", keys));
        }
        for (int i = 0; i < identityProbes.Count; i++)
        {
            (long scene, long local) = identityProbes[i];
            string prefix = scene + ":" + local;
            if (!loaded.TryGetValue(scene, out ModelLoadedPackage item))
            {
                result.Identities.Add(prefix + "=>absent");
                continue;
            }
            FixtureRow found = null;
            for (int r = 0; r < item.Package.Rows.Length; r++)
            {
                if (item.Package.Rows[r].LocalId == local)
                {
                    found = item.Package.Rows[r];
                    break;
                }
            }
            if (found == null)
            {
                result.Identities.Add(prefix + "=>absent");
                continue;
            }
            SortedSet<string> cells = new SortedSet<string>(StringComparer.Ordinal);
            for (int c = 0; c < found.Cells.Length; c++)
            {
                cells.Add(found.Cells[c].X + "," + found.Cells[c].Z);
            }
            int large = found.Cells.Length > 32 ? 1 : 0;
            result.Identities.Add(prefix + "=>s" + scene + ":l" + local + ":e" + item.Epoch + "|cells=" + string.Join(";", cells) + "|large=" + large + "|verts=" + found.Verts + "|tris=" + found.Tris);
        }
        return result;
    }
}

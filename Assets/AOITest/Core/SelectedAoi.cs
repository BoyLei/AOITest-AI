using System.Collections.Generic;
using UnityEngine;
using Stopwatch = System.Diagnostics.Stopwatch;

namespace AOITest
{
    /// <summary>
    /// 封装当前选中的算法及 AOI 候选查询与分类。
    /// </summary>
    internal sealed class SelectedAoi
    {
        // 每个世界持有一份算法适配器实例；切换只更换查询入口，不改变逻辑实体身份。
        private readonly List<IAoiCandidate> options;
        // 最近一次传统 Query 返回的逻辑目录槽号，不是跨重生稳定的 EntityId。
        private readonly List<int> ids;
        // 记录各索引是否已按当前快照构建；事件模式单独维护当前候选，退出时使旧索引失效。
        private readonly bool[] built;
        // 槽号→最近命中的查询代号，Zone 可 O(1) 判断本轮候选，不必每次清空整张表。
        private readonly int[] marks;
        private AoiConfig Config => entities.Config;

        // 适配器查询/对照所用 Bounds 快照，EntityCatalog 才是实体位置及生存状态的权威。
        private Bounds[] bodies;
        // 快照模式的存活掩码，null 表示全部槽存活；事件模式直接读取目录状态。
        private bool[] active;
        // 与 ids/marks 对应的最近一次传统查询区间，独立对照测试使用。
        private Bounds queryVolume;
        private readonly EntityCatalog entities;
        // epoch 为查询批次标记（不是实体代次），index 为当前适配器在 options 中的位置。
        private int epoch, index;
        // 实时模式允许事件增量；历史 benchmark 可选快照模式，避免混用两种更新口径。
        private readonly bool preferEvents;
        // 非空代表已订阅目录事件；切换/销毁必须解绑，不能再接收旧世界变更。
        private IncrementalLooseGridCandidate eventCandidate;
        private bool trackViewDeaths;
        private readonly List<int> viewDeaths = new List<int>();
        public IReadOnlyList<int> ViewDeaths => viewDeaths;
        // 已登记 Bounds 的保守高度带，仅向外扩张，切入事件模式时重置。用于相机候选包络。
        public float MinEventY { get; private set; }
        public float MaxEventY { get; private set; }

        public SelectedAoi(EntityCatalog entities, Bounds[] bodies, int initialIndex = 0) : this(entities, bodies, initialIndex, false, 8, false)
        {
        }

        public SelectedAoi(EntityCatalog entities, Bounds[] bodies, int initialIndex, bool preferEvents, float incrementalFineCell) : this(entities, bodies, initialIndex, preferEvents, incrementalFineCell, true)
        {
        }

        private SelectedAoi(EntityCatalog entities, Bounds[] bodies, int initialIndex, bool preferEvents, float incrementalFineCell, bool includeIncremental)
        {
            this.entities = entities;
            this.preferEvents = preferEvents;
            options = includeIncremental ? AoiRegistry.Create(incrementalFineCell) : AoiRegistry.Create();
            this.bodies = bodies;
            ids = new List<int>(entities.Count);
            marks = new int[entities.Count];
            built = new bool[options.Count];
            Select(Mathf.Clamp(initialIndex, 0, options.Count - 1));
        }

        public int Count => options.Count;
        public bool UsesIncrementalEvents => eventCandidate != null;

        public AoiGridObserver CreateObserverHistory() => new AoiGridObserver(eventCandidate);
        public void BeginObserverHistory(bool captureBodyDirty) => eventCandidate.BeginObserverFrame(true, captureBodyDirty);
        public AoiMembershipFrame SealObserverHistory() => eventCandidate.SealObserverFrame();
        public void AbortObserverHistory() => eventCandidate?.AbortObserverTracking();
        public bool IsIncrementalAt(int candidateIndex) => options[candidateIndex] is IncrementalLooseGridCandidate;
        public void QueryBucketMembers(Bounds volume, List<int> results) => eventCandidate.QueryBucketMembers(volume, results);
        public bool HasPendingEvents => eventCandidate != null && eventCandidate.PendingCount > 0;
        public int Index => index;
        public string Name => At(index);

        public string At(int i) => options[i].Name;
        public bool ForceCircle { get; set; }
        public bool UsesGrid => !ForceCircle && (Name.Contains("fixed-grid") || Name.Contains("Grid2D") || Name.Contains("WorldGrid"));
        public int BroadCount => ids.Count;
        public double QueryMs { get; private set; }
        public double IndexUpdateMs { get; private set; }
        public double MarkMs { get; private set; }
        public double BuildMs { get; private set; }
        public int Queries { get; private set; }

        public void ClearIndexUpdateTiming() => IndexUpdateMs = 0;
        /// <summary>选择有效适配器；退出事件模式时先发布待处理事件，再废弃其他旧索引。</summary>
        public bool Select(int i)
        {
            if (i < 0 || i >= Count)
            {
                return false;
            }

            var nextEvents = preferEvents ? options[i] as IncrementalLooseGridCandidate : null;
            if (eventCandidate != null && nextEvents != eventCandidate)
            {
                eventCandidate.AbortObserverTracking();
                FlushEvents();
                DetachEvents();
                active = entities.BuildActiveMask();
                for (int other = 0; other < built.Length; other++)
                {
                    built[other] = false;
                }
            }

            if (nextEvents != null && eventCandidate != nextEvents)
            {
                long start = Stopwatch.GetTimestamp();
                // 初次切入事件模式要重读权威目录；之后仅处理目录 Changed 事件。
                nextEvents.ResetEvents();
                MinEventY = float.PositiveInfinity;
                MaxEventY = float.NegativeInfinity;
                for (int slot = 0; slot < entities.Count; slot++)
                {
                    bodies[slot] = entities[slot].Bounds;
                    if (entities.IsAlive(slot))
                    {
                        nextEvents.QueueUpsert(slot, entities[slot].EntityId, bodies[slot]);
                        ExtendHeightBand(bodies[slot]);
                    }
                }

                nextEvents.FlushDirty();
                eventCandidate = nextEvents;
                entities.Changed += OnEntityChanged;
                for (int other = 0; other < built.Length; other++)
                {
                    built[other] = other == i;
                }

                BuildMs = AoiDemo.Elapsed(start);
                index = i;
                return true;
            }

            if (!built[i])
            {
                long start = Stopwatch.GetTimestamp();
                if (active != null && options[i] is IActiveAoiCandidate lifecycleCandidate)
                {
                    lifecycleCandidate.Build(bodies, active);
                }
                else
                {
                    options[i].Build(bodies);
                }

                BuildMs = AoiDemo.Elapsed(start);
                built[i] = true;
            }
            else
            {
                BuildMs = 0;
            }

            index = i;
            return true;
        }

        /// <summary>销毁世界或退出事件模式前解除目录订阅。</summary>
        public void DetachEvents()
        {
            if (eventCandidate != null)
            {
                entities.Changed -= OnEntityChanged;
                eventCandidate.AbortObserverTracking();
                eventCandidate = null;
                EnableViewDeathTracking(false);
            }
        }

        private void ExtendHeightBand(Bounds body)
        {
            MinEventY = Mathf.Min(MinEventY, body.min.y);
            MaxEventY = Mathf.Max(MaxEventY, body.max.y);
        }

        /// <summary>相机粗格模式仅记录确有发生的死亡事件，供历史区域图清理。</summary>
        public void EnableViewDeathTracking(bool enabled)
        {
            trackViewDeaths = enabled;
            if (!enabled)
            {
                viewDeaths.Clear();
            }
        }

        public void ClearViewDeaths() => viewDeaths.Clear();
        // 同一目录槽可能重生；generation 来自新实体 ID，用来拒绝旧身份事件。
        private void OnEntityChanged(int slot, long generation, Bounds body, bool alive)
        {
            bodies[slot] = body;
            if (alive)
            {
                ExtendHeightBand(body);
                eventCandidate.QueueUpsert(slot, generation, body);
            }
            else
            {
                eventCandidate.QueueRemove(slot, generation);
                if (trackViewDeaths)
                {
                    viewDeaths.Add(slot);
                }
            }
        }

        /// <summary>发布本帧已收集的权威变更，不扫描未变化实体。</summary>
        public bool FlushEvents()
        {
            if (eventCandidate == null)
            {
                return false;
            }

            long start = Stopwatch.GetTimestamp();
            bool changed = eventCandidate.PendingCount > 0;
            eventCandidate.FlushDirty();
            IndexUpdateMs += AoiDemo.Elapsed(start);
            return changed;
        }

        public void Update(Bounds[] updated) => Update(updated, null);
        /// <summary>应用完整快照；仅当前索引被更新，事件模式禁止混入快照。</summary>
        public void Update(Bounds[] updated, bool[] active)
        {
            if (eventCandidate != null)
            {
                throw new System.InvalidOperationException("Direct event mode cannot apply a full snapshot.");
            }

            long start = Stopwatch.GetTimestamp();
            if (active != null && options[index] is IActiveAoiCandidate lifecycleCandidate)
            {
                lifecycleCandidate.Update(updated, active);
            }
            else if (options[index] is IAoiMovingCandidate moving)
            {
                moving.Update(updated);
            }
            else
            {
                options[index].Build(updated);
            }

            this.active = active;
            bodies = updated;
            for (int i = 0; i < built.Length; i++)
            {
                built[i] = i == index;
            }

            IndexUpdateMs = AoiDemo.Elapsed(start);
        }

        /// <summary>旧圆形/九宫格模式的包围盒候选查询，并发布本轮命中标记。</summary>
        public void Query(Vector2 center)
        {
            Vector2 anchor = UsesGrid ? GridCenter(center, Config) : center;
            float d = (Config.Inner + Config.Buffer);
            queryVolume = new Bounds(new Vector3(anchor.x, Config.Height * .5f, anchor.y), new Vector3(2 * d, Config.Height + .01f, 2 * d));
            long start = Stopwatch.GetTimestamp();
            options[index].Query(queryVolume, ids);
            QueryMs = AoiDemo.Elapsed(start);
            Queries++;
            start = Stopwatch.GetTimestamp();
            // 极少发生的计数回绕：清除旧批次，避免历史标记误当本轮命中。
            if (epoch == int.MaxValue)
            {
                System.Array.Clear(marks, 0, marks.Length);
                epoch = 0;
            }

            epoch++;
            foreach (int id in ids)
            {
                if ((uint)id < (uint)marks.Length)
                {
                    marks[id] = epoch;
                }
            }

            MarkMs = AoiDemo.Elapsed(start);
        }

        /// <summary>
        /// 通过独立线性包围盒对照验证本帧候选集，不计入查询耗时。
        /// </summary>
        public bool ValidateQuery()
        {
            int expected = 0;
            for (int id = 0; id < bodies.Length; id++)
            {
                bool intersects = (eventCandidate != null ? entities.IsAlive(id) : active == null || active[id]) && bodies[id].Intersects(queryVolume);
                if (intersects)
                {
                    expected++;
                }

                if (intersects != (marks[id] == epoch))
                {
                    return false;
                }
            }

            return expected == ids.Count;
        }

        public int Zone(int id, Vector2 center)
        {
            if (!entities.IsAlive(id) || marks[id] != epoch)
            {
                return 0;
            }

            var p = entities[id].Position;
            return ZoneAt(new Vector2(p.x, p.z), center, UsesGrid, Config);
        }

        public static Vector2 GridCenter(Vector2 center, AoiConfig config)
        {
            // 使用双精度计算未舍入的三等分格宽，避免 20m 等整边界受浮点舍入影响。
            double cell = config.Inner * 2.0 / 3.0;
            return new Vector2((float)((System.Math.Floor(center.x / cell) + .5) * cell), (float)((System.Math.Floor(center.y / cell) + .5) * cell));
        }

        public static int ZoneAt(Vector2 p, Vector2 center, bool square, AoiConfig config)
        {
            if (square)
            {
                var q = p - GridCenter(center, config);
                float d = Mathf.Max(Mathf.Abs(q.x), Mathf.Abs(q.y));
                return d <= config.Inner ? 2 : d <= (config.Inner + config.Buffer) ? 1 : 0;
            }

            float ds = (p - center).sqrMagnitude;
            return ds <= config.Inner * config.Inner ? 2 : ds <= (config.Inner + config.Buffer) * (config.Inner + config.Buffer) ? 1 : 0;
        }
    }
}

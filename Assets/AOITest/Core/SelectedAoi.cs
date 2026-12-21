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
        private readonly List<IAoiCandidate> options;
        private readonly List<int> ids;
        private readonly bool[] built;
        private readonly int[] marks;
        private AoiConfig Config => entities.Config;

        private Bounds[] bodies;
        private bool[] active;
        private Bounds queryVolume;
        private readonly EntityCatalog entities;
        private int epoch, index;
        private readonly bool preferEvents;
        private IncrementalLooseGridCandidate eventCandidate;
        private bool trackViewDeaths;
        private readonly List<int> viewDeaths = new List<int>();
        public IReadOnlyList<int> ViewDeaths => viewDeaths;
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
        public bool Select(int i)
        {
            if (i < 0 || i >= Count)
            {
                return false;
            }

            var nextEvents = preferEvents ? options[i] as IncrementalLooseGridCandidate : null;
            if (eventCandidate != null && nextEvents != eventCandidate)
            {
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
            // Canonical cell index in unrounded thirds of 20m; preserves exact 20m boundaries.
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

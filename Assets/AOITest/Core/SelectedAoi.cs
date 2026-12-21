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
        private readonly List<IAoiCandidate> options = AoiRegistry.Create();
        private readonly List<int> ids;
        private readonly bool[] built;
        private readonly int[] marks;
        private AoiConfig Config => entities.Config;

        private Bounds[] bodies;
        private Bounds queryVolume;
        private readonly EntityCatalog entities;
        private int epoch, index;
        public SelectedAoi(EntityCatalog entities, Bounds[] bodies, int initialIndex = 0)
        {
            this.entities = entities;
            this.bodies = bodies;
            ids = new List<int>(entities.Count);
            marks = new int[entities.Count];
            built = new bool[options.Count];
            Select(Mathf.Clamp(initialIndex, 0, options.Count - 1));
        }

        public int Count => options.Count;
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

        public bool Select(int i)
        {
            if (i < 0 || i >= Count)
            {
                return false;
            }

            if (!built[i])
            {
                long start = Stopwatch.GetTimestamp();
                options[i].Build(bodies);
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

        public void Update(Bounds[] updated)
        {
            long start = Stopwatch.GetTimestamp();
            if (options[index] is IAoiMovingCandidate moving)
            {
                moving.Update(updated);
            }
            else
            {
                options[index].Build(updated);
            }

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
                bool intersects = bodies[id].Intersects(queryVolume);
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
            if (marks[id] != epoch)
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

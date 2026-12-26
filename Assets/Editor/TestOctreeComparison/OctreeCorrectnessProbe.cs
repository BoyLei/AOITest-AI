using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEngine;
using Random = System.Random;

namespace AOITest
{
    /// <summary>Independent set oracle for both point-tree-to-bounds adapters. Does not touch the scene.</summary>
    public static class OctreeCorrectnessProbe
    {
        private const int Side = 200;
        private const int MapCount = Side * Side;

        [MenuItem("Tools/AOITest/Run independent octree bounds probe")]
        public static void Run()
        {
            Bounds[] map = MakeMap();
            var queries = MakeQueries();
            RunCandidate(new NetOctreeCandidate(), map, queries);
            RunCandidate(new UnityOctreeCandidate(), map, queries);
        }

        private static Bounds[] MakeMap()
        {
            var map = new Bounds[MapCount];
            var seed = new Random(20261219);
            for (int z = 0; z < Side; z++)
            for (int x = 0; x < Side; x++)
            {
                float r = 0.2f + 0.3f * (float)seed.NextDouble();
                map[z * Side + x] = new Bounds(new Vector3(x + 0.5f, 0.6f, z + 0.5f),
                    new Vector3(2f * r, 1.2f, 2f * r));
            }
            return map;
        }

        private static List<Bounds> MakeQueries()
        {
            var q = new List<Bounds>();
            q.Add(Box(100f, 0.6f, 100f, 201f, 1.2f, 201f));
            q.Add(Box(-2f, 0.6f, -2f, 0.001f, 0.001f, 0.001f));
            q.Add(Box(0.5f, 0.6f, 0.5f, 0.001f, 0.001f, 0.001f));
            q.Add(Box(199.5f, 0.6f, 199.5f, 0.001f, 0.001f, 0.001f));
            q.Add(Box(99.5f, 50f, 99.5f, 6f, 1f, 6f));
            q.Add(Box(100f, 0.6f, 100f, 3f, 1.2f, 201f));
            q.Add(Box(100f, 0.6f, 100f, 201f, 1.2f, 0.02f));
            q.Add(Box(0.5f, 0.6f, 199.5f, 1f, 1.2f, 1f));
            q.Add(Box(199.5f, 0.6f, 0.5f, 1f, 1.2f, 1f));
            float[] edgeOffsets = { -0.0001f, 0f, 0.0001f, -0.499f, 0.499f };
            for (int i = 0; i < Side; i += 5)
                foreach (float edge in edgeOffsets)
                    q.Add(Box(i + edge, 0.6f, (17 * i) % Side + 0.5f, 1f, 1.2f, 1f));

            var seed = new Random(93281);
            for (int i = 0; i < 64; i++)
            {
                float x = seed.Next(-10, 210) + 0.5f;
                float z = seed.Next(-10, 210) + 0.5f;
                q.Add(Box(x, 0.6f, z, 0.001f + seed.Next(0, 60),
                    i % 3 == 0 ? 0.001f : 1.2f, 0.001f + seed.Next(0, 60)));
            }
            return q;
        }

        private static void RunCandidate(IAoiCandidate candidate, Bounds[] map, List<Bounds> queries)
        {
            var results = new List<int>(map.Length) { -1 };
            var marks = new int[map.Length];
            int stamp = 0;
            candidate.Build(map);
            for (int i = 0; i < queries.Count; i++)
                Check(candidate, queries[i], map, results, marks, ++stamp, "map #" + i);

            var sentinels = new[]
            {
                // Large center is well outside the tiny query sphere but exactly touches the query x edge.
                Box(45f, 0.6f, 10f, 64f, 1f, 2f),
                Box(12.5f, 0.6f, 10f, 1f, 1f, 1f),
                Box(14f, 0.6f, 10f, 1f, 1f, 1f),
                Box(-100f, 0.6f, -100f, 0.5f, 1f, 0.5f)
            };
            candidate.Build(sentinels);
            var touching = Box(12.5f, 0.6f, 10f, 1f, 1f, 1f);
            Check(candidate, touching, sentinels, results, marks, ++stamp, "oversized edge touch");
            if (!results.Contains(0)) Fail(candidate, "wide bound touching x=13 must be present");

            Check(candidate, Box(12.49f, 0.6f, 10f, 1f, 1f, 1f), sentinels, results, marks,
                ++stamp, "small separating gap");
            if (results.Contains(0)) Fail(candidate, "wide bound starts at x=13, after separating gap");
            Check(candidate, Box(-100f, 0.6f, -100f, 1f, 1f, 1f), sentinels, results, marks,
                ++stamp, "rebuild and negative camera jump");

            var fallback = new[] { Box(1_100_000f, 0.6f, 0f, 1f, 1f, 1f) };
            candidate.Build(fallback);
            Check(candidate, fallback[0], fallback, results, marks, ++stamp, "large-coordinate exact fallback");
            candidate.Build(Array.Empty<Bounds>());
            Check(candidate, touching, Array.Empty<Bounds>(), results, marks, ++stamp, "empty rebuild");
            Debug.Log($"AOITest independent: {candidate.Name} PASS, {stamp} ordered queries vs dense ID oracle, " +
                      "40000 capsule bounds + oversize/touch/gap/rebuild/fallback; no rendering or timings.");
        }

        private static void Check(IAoiCandidate candidate, Bounds volume, Bounds[] map, List<int> results,
            int[] marks, int stamp, string scenario)
        {
            candidate.Query(volume, results);
            for (int i = 0; i < results.Count; i++)
            {
                int id = results[i];
                if (id < 0 || id >= map.Length)
                    Fail(candidate, scenario + ": invalid ID or results not cleared: " + id);
                if (marks[id] == stamp) Fail(candidate, scenario + ": duplicate ID " + id);
                marks[id] = stamp;
            }
            Vector3 qmin = volume.min;
            Vector3 qmax = volume.max;
            for (int id = 0; id < map.Length; id++)
            {
                Vector3 a = map[id].min;
                Vector3 b = map[id].max;
                // Independent inclusive axis contract, not the adapters' Bounds.Intersects call.
                bool expected = a.x <= qmax.x && b.x >= qmin.x &&
                                a.y <= qmax.y && b.y >= qmin.y &&
                                a.z <= qmax.z && b.z >= qmin.z;
                if ((marks[id] == stamp) != expected)
                    Fail(candidate, scenario + ": " + (expected ? "missing " : "extra ") + id);
            }
        }

        private static Bounds Box(float x, float y, float z, float sx, float sy, float sz) =>
            new Bounds(new Vector3(x, y, z), new Vector3(sx, sy, sz));

        private static void Fail(IAoiCandidate candidate, string reason) =>
            throw new InvalidOperationException(candidate.Name + ": " + reason);
    }
}

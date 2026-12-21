using System;
using System.Collections.Generic;
using UnityEngine;

namespace AOITest
{
    /// <summary>
    /// 以独立登记格闭区间模型验证粗候选，与真实三维Bounds精判分开。
    /// </summary>
    public sealed class AoiBucketMembershipRegression
    {
        private const int Seed = 72943;
        private readonly IncrementalLooseGridCandidate candidate = new IncrementalLooseGridCandidate(8, 32, 1, 16, 8, 64, 32);
        private readonly Dictionary<int, Bounds> actualBodies = new Dictionary<int, Bounds>();
        private readonly Dictionary<int, Bounds> registeredFat = new Dictionary<int, Bounds>();
        private readonly Dictionary<int, float> widths = new Dictionary<int, float>();
        private readonly List<int> output = new List<int>();
        private int assertions;
        private int queries;
        public static string Run()
        {
            var test = new AoiBucketMembershipRegression();
            test.Execute();
            return "PASS coarse membership and exact Query independent oracles; assertions=" + test.assertions + ", queries=" + test.queries + ", seed=" + Seed;
        }

        private static Bounds Box(float x, float y, float z, float width, float height, float depth)
        {
            return new Bounds(new Vector3(x, y, z), new Vector3(width, height, depth));
        }

        private void Require(bool value, string context)
        {
            assertions++;
            if (!value)
            {
                throw new InvalidOperationException(context);
            }
        }

        private static Bounds FreshFat(Bounds bounds)
        {
            return new Bounds(bounds.center, bounds.size + new Vector3(2, 2, 2));
        }

        private static bool CellOverlap(Bounds a, Bounds b, float cell)
        {
            return Math.Floor((double)a.min.x / cell) <= Math.Floor((double)b.max.x / cell) && Math.Floor((double)a.max.x / cell) >= Math.Floor((double)b.min.x / cell) && Math.Floor((double)a.min.z / cell) <= Math.Floor((double)b.max.z / cell) && Math.Floor((double)a.max.z / cell) >= Math.Floor((double)b.min.z / cell);
        }

        private static bool ExactOverlap(Bounds a, Bounds b)
        {
            return a.min.x <= b.max.x && a.max.x >= b.min.x && a.min.y <= b.max.y && a.max.y >= b.min.y && a.min.z <= b.max.z && a.max.z >= b.min.z;
        }

        private static float FreshCellWidth(Bounds fat)
        {
            double cellsX = Math.Floor((double)fat.max.x / 8) - Math.Floor((double)fat.min.x / 8) + 1;
            double cellsZ = Math.Floor((double)fat.max.z / 8) - Math.Floor((double)fat.min.z / 8) + 1;
            return cellsX * cellsZ <= 16 ? 8 : 32;
        }

        private void RegisterFresh(int slot, long generation, Bounds body)
        {
            Require(candidate.QueueUpsert(slot, generation, body), "Fresh registration rejected");
            Bounds fat = FreshFat(body);
            actualBodies[slot] = body;
            registeredFat[slot] = fat;
            widths[slot] = FreshCellWidth(fat);
            candidate.FlushDirty();
        }

        private void AssertQuery(Bounds volume, string context, bool coarse)
        {
            output.Clear();
            output.Add(-7);
            if (coarse)
            {
                candidate.QueryBucketMembers(volume, output);
            }
            else
            {
                candidate.Query(volume, output);
            }

            queries++;
            var set = new HashSet<int>();
            foreach (int id in output)
            {
                Require(set.Add(id), context + ": duplicate " + id);
                Require(actualBodies.ContainsKey(id), context + ": stale " + id);
            }

            foreach (var pair in actualBodies)
            {
                bool expected = coarse ? CellOverlap(registeredFat[pair.Key], volume, widths[pair.Key]) : ExactOverlap(pair.Value, volume);
                Require(set.Contains(pair.Key) == expected, context + ": membership mismatch " + pair.Key);
            }
        }

        private void Both(Bounds volume, string context)
        {
            AssertQuery(volume, context + " coarse", true);
            AssertQuery(volume, context + " exact", false);
        }

        private void Execute()
        {
            RegisterFresh(1, 1, Box(-7, 0, -7, 1, 1, 1));
            RegisterFresh(2, 1, Box(8, 90, -8, 1, 1, 1));
            RegisterFresh(3, 1, Box(8, 0, -8, 2, 1, 2));
            RegisterFresh(4, 1, Box(50, 0, -50, 60, 6, 60));
            RegisterFresh(5, 1, Box(-400, 0, 400, 1800, 6, 1800));
            Both(Box(-.1f, 0, -.1f, .1f, .1f, .1f), "same cell not real body");
            AssertQuery(Box(-.1f, 0, -.1f, .1f, .1f, .1f), "ensure coarse-only", true);
            Require(output.Contains(1), "fixture lacks coarse-only hit");
            AssertQuery(Box(-.1f, 0, -.1f, .1f, .1f, .1f), "ensure exact excludes", false);
            Require(!output.Contains(1), "exact query expanded to fat/cell");
            Both(Box(8, 0, -8, .1f, 1, .1f), "same XZ high Y");
            AssertQuery(Box(8, 0, -8, .1f, 1, .1f), "high Y coarse membership", true);
            Require(output.Contains(2), "fixture high Y not coarse candidate");
            AssertQuery(Box(8, 0, -8, .1f, 1, .1f), "high Y exact exclusion", false);
            Require(!output.Contains(2), "high Y passed exact query");
            Both(Box(8, 0, -8, 6, 2, 6), "multi-cell dedup");
            Both(Box(20, 0, -50, 2, 2, 2), "boss center outside body intersects");
            Both(Box(-1200, 0, 1200, 2, 2, 2), "large fallback");
            Both(Box(0, 0, 0, 10000, 100, 10000), "wide query fallback");
            Both(Box(1e12f, 0, -1e12f, 1000, 2, 1000), "finite very remote query fallback");
            // Real body moves inside previous fat. Its membership must remain the old one,
            // even if a fresh fat would move the coverage boundary.
            Bounds moved = Box(-6.5f, 0, -7, 1, 1, 1);
            Require(candidate.QueueUpsert(1, 1, moved), "Fat-contained move rejected");
            actualBodies[1] = moved;
            candidate.FlushDirty();
            Require(candidate.LastReindexedCount == 0 && candidate.LastBucketAdds == 0 && candidate.LastBucketRemoves == 0, "Fat move churned membership");
            Both(Box(-7.45f, 0, -7, .1f, .1f, .1f), "real previous body after within-fat move");
            RegisterFresh(1, 2, Box(-65, 0, 80, 1, 1, 1));
            Both(Box(-7, 0, -7, 4, 4, 4), "generation replacement removed old membership");
            Both(Box(-65, 0, 80, 4, 4, 4), "generation replacement current membership");
            Require(!candidate.QueueRemove(1, 1), "stale death accepted");
            Require(candidate.QueueRemove(4, 1), "remove boss rejected");
            actualBodies.Remove(4);
            registeredFat.Remove(4);
            widths.Remove(4);
            candidate.FlushDirty();
            Both(Box(20, 0, -50, 2, 2, 2), "boss removal");
            var random = new System.Random(Seed);
            for (int i = 0; i < 240; i++)
            {
                int slot = 100 + i % 32;
                long generation = i / 32 + 1;
                int type = random.Next(12);
                float size = type == 0 ? 1400 : type < 3 ? 70 : 1;
                Bounds body = Box(random.Next(-300, 301), random.Next(-20, 100), random.Next(-300, 301), size, 4, size);
                RegisterFresh(slot, generation, body);
                Both(body, "random current " + i);
                Both(Box(random.Next(-300, 301), random.Next(-20, 100), random.Next(-300, 301), 8, 4, 8), "random query " + i);
                if (i % 24 == 0)
                {
                    Both(Box(0, 0, 0, 8000, 300, 8000), "random large query " + i);
                }
            }
        }
    }
}

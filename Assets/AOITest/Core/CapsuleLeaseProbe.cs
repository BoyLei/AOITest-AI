using System;
using System.Collections.Generic;
using UnityEngine;

namespace AOITest
{
    /// <summary>
    /// 使用独立基准验证胶囊租约随观察者移动的行为。
    /// </summary>
    internal static class CapsuleLeaseProbe
    {
        public static string Run(AoiConfig config)
        {
            var pool = new CapsuleLeases(config);
            var old = new int[config.Count];
            Array.Fill(old, -1);
            var seen = new HashSet<int>();
            var poses = new List<Vector2>
            {
                new Vector2(100, 100),
                new Vector2(101, 100),
                new Vector2(101, 100)
            };
            for (int i = 1; i <= 120; i++)
            {
                poses.Add(new Vector2(101 + i * .161f, 100 + i * .219f));
            }

            poses.AddRange(new[] { new Vector2(8, 191), new Vector2(0, 0), new Vector2(200, 200), new Vector2(49.5f, .5f), new Vector2(100, 100) });
            int totalIn = 0, totalOut = 0, max = 0;
            for (int step = 0; step < poses.Count; step++)
            {
                var p = poses[step];
                pool.Move(p);
                seen.Clear();
                int expected = 0, enters = 0, leaves = 0;
                for (int id = 0; id < config.Count; id++)
                {
                    var dx = (id % config.Side + .5f) * config.Spacing - p.x;
                    var dz = (id / config.Side + .5f) * config.Spacing - p.y;
                    bool inside = dx * dx + dz * dz <= config.Activation * config.Activation;
                    int slot = pool.Slot(id);
                    if (inside)
                    {
                        expected++;
                        if (slot < 0 || slot >= config.Capacity || !seen.Add(slot))
                        {
                            throw new InvalidOperationException("Missing or duplicate slot at " + step + " ID " + id);
                        }

                        if (old[id] < 0)
                        {
                            enters++;
                        }
                        else if (old[id] != slot)
                        {
                            throw new InvalidOperationException("Retained capsule changed slot");
                        }
                    }
                    else
                    {
                        if (slot >= 0)
                        {
                            throw new InvalidOperationException("Outside capsule retained at " + step + " ID " + id);
                        }

                        if (old[id] >= 0)
                        {
                            leaves++;
                        }
                    }

                    old[id] = slot;
                }

                if (pool.Active.Count != expected || pool.AcquiredIds.Count != enters || pool.ReleasedSlots.Count != leaves || pool.ReusedLastMove != Math.Min(enters, leaves))
                {
                    throw new InvalidOperationException("Lease delta mismatch");
                }

                var priorSlots = new HashSet<int>(pool.ReleasedSlots);
                int reused = 0;
                foreach (int id in pool.AcquiredIds)
                {
                    if (priorSlots.Contains(pool.Slot(id)))
                    {
                        reused++;
                    }
                }

                if (reused != pool.ReusedLastMove)
                {
                    throw new InvalidOperationException("Same-frame slot reuse mismatch");
                }

                totalIn += enters;
                totalOut += leaves;
                max = Math.Max(max, expected);
            }

            int previous = pool.Active.Count;
            int resetReturned = pool.Reset();
            if (resetReturned != previous || pool.Active.Count != 0)
            {
                throw new InvalidOperationException("Reset failed to remove old leases");
            }

            for (int id = 0; id < config.Count; id++)
            {
                if (pool.Slot(id) >= 0)
                {
                    throw new InvalidOperationException("Reset retained old slot");
                }
            }

            pool.Move(new Vector2(100, 100));
            if (pool.Active.Count != previous || pool.AcquiredIds.Count != previous || pool.ReleasedIds.Count != 0)
            {
                throw new InvalidOperationException("Reset did not recreate all active leases");
            }

            pool.Move(new Vector2(101, 100));
            if (pool.ReusedLastMove != Math.Min(pool.AcquiredIds.Count, pool.ReleasedIds.Count))
            {
                throw new InvalidOperationException("Ordinary move stopped being incremental after reset");
            }

            return $"Switch reset={previous} returns/rents; subsequent 1m={pool.AcquiredIds.Count}/{pool.ReleasedIds.Count}. Lease oracle {poses.Count} × {config.Count} IDs; max active={max}, total rents={totalIn}, returns={totalOut}";
        }
    }
}

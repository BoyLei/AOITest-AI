using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
namespace AOITest
{
    public interface IAoiMovingCandidate : IAoiCandidate
    {
        void Update(Bounds[] updated);
    }
    internal static class Program
    {
        public static void Main()
        {
            IAoiMovingCandidate[] adapters = { new LinearCandidate(), new GridCandidate(), new MirrorGridCandidate(), new HorizonGridCandidate() };
            var random = new System.Random(891);
            const int Count = 512;
            var current = new Bounds[Count];
            var next = new Bounds[Count];
            for (int i = 0; i < Count; i++)
            {
                current[i] = new Bounds(new Vector3((i % 32 - 16) * 4f, 1f, (i / 32 - 8) * 4f), Vector3.one);
            }
            current[0] = new Bounds(new Vector3(32, 1, 32), new Vector3(2, 2, 2));
            current[1] = new Bounds(new Vector3(-32, 1, -32), new Vector3(2, 2, 2));
            foreach (var adapter in adapters)
            {
                adapter.Build(current);
            }
            var results = new List<int>(Count);
            int checks = 0;
            for (int frame = 1; frame <= 100; frame++)
            {
                for (int i = 0; i < Count; i++)
                {
                    var b = current[i];
                    b.center += new Vector3((float)(random.NextDouble() - .5) * 7f, 0f, (float)(random.NextDouble() - .5) * 7f);
                    next[i] = b;
                }
                // At each frame intentionally straddle the grid edges, and exercise a wide body transition.
                float d = frame % 2 == 0 ? .1f : -.1f;
                next[0] = new Bounds(new Vector3(32f + d, 1f, 32f - d), new Vector3(2, 2, 2));
                next[1] = new Bounds(new Vector3(-32f - d, 1f, -32f + d), new Vector3(2, 2, 2));
                next[2] = new Bounds(new Vector3(0, 1, 0), frame % 3 == 0 ? new Vector3(270f, 2, 270f) : Vector3.one);
                foreach (var adapter in adapters)
                {
                    adapter.Update(next);
                }
                for (int q = 0; q < 15; q++)
                {
                    var volume = q == 0 ? new Bounds(new Vector3(32,1,32), new Vector3(1,2,1)) :
                                 q == 1 ? new Bounds(new Vector3(-32,1,-32), new Vector3(1,2,1)) :
                                 new Bounds(new Vector3((float)(random.NextDouble() * 200 - 100), 1, (float)(random.NextDouble() * 200 - 100)), new Vector3((float)(random.NextDouble()*35), 2, (float)(random.NextDouble()*35)));
                    var expected = Enumerable.Range(0, Count).Where(i => next[i].Intersects(volume)).ToHashSet();
                    foreach (var adapter in adapters)
                    {
                        adapter.Query(volume, results);
                        if (results.Count != expected.Count || !expected.SetEquals(results))
                        {
                            throw new Exception($"{adapter.Name} oracle mismatch frame={frame} q={q} expected={expected.Count} got={results.Count}");
                        }
                        checks++;
                    }
                }
                (current, next) = (next, current);
            }
            Console.WriteLine($"PASS: {checks} exact dynamic oracle query checks, 4 variants, 100 frames, 512 entities");
        }
    }
}

using System;
using AOITest;
using UnityEngine;

internal static class SafeWindowChecks
{
    private static int checks;

    private static void Check(bool valid, string label)
    {
        checks++;
        if (!valid) throw new InvalidOperationException(label);
    }

    private static Bounds Box(Vector3 center) => new Bounds(center, new Vector3(1, 1, 1));

    private static void Exercise(Vector3 target, int expected, bool jump = false,
        PredictionInvalidation flags = PredictionInvalidation.None, bool anchor = true)
    {
        var grid = new IncrementalLooseGridCandidate(predictionStrategy: PredictionStrategy.SafeWindow);
        Vector3 origin = default;
        Check(grid.QueueUpsert(0, 1, Box(origin)), "create");
        grid.FlushDirty();
        for (int tick = 0; tick < 6; tick++)
        {
            Check(grid.TryReadPrediction(0, 1, out _, out var previous, out _, out _, out _), "old Fat");
            long before = grid.TotalSpatialReindexes;
            grid.BeginObserverFrame();
            long version = tick / 3 + 1;
            Vector3 destination = tick < 3 ? origin : target;
            if (tick % 3 == 0)
            {
                Check(grid.RegisterMotionSegment(0, 1, Box(origin), Box(destination), destination * 20f,
                    tick / 3, version, tick == 0 ? PredictionInvalidation.None : flags), "register");
            }
            float t = jump && tick >= 3 ? 1f : (tick % 3 + 1) / 3f;
            Check(grid.QueueCertifiedSample(0, 1, version, tick, tick + 1, t), "sample");
            grid.FlushDirty();
            if (tick == 0 && anchor)
                Check(grid.RegisterTrustedClockAnchor(0, 1, 0, 1, 2), "clock");
            grid.SealObserverFrame();
            Check(grid.TryReadPrediction(0, 1, out var body, out var fat, out _, out _, out _), "published");
            Check(body.center.Equals(destination * t), "real position");
            Check(body.min.x >= fat.min.x && body.max.x <= fat.max.x &&
                body.min.y >= fat.min.y && body.max.y <= fat.max.y &&
                body.min.z >= fat.min.z && body.max.z <= fat.max.z, "no missed exit");
            if (tick >= 3)
            {
                bool inside = body.min.x >= previous.min.x && body.max.x <= previous.max.x &&
                    body.min.y >= previous.min.y && body.max.y <= previous.max.y &&
                    body.min.z >= previous.min.z && body.max.z <= previous.max.z;
                Check(grid.TotalSpatialReindexes - before == (inside ? 0 : 1), "one update per actual exit");
            }
        }
        Check(grid.TotalPrefixSkips == expected, $"prefix {grid.TotalPrefixSkips}, expected {expected}");
    }

    private static void Main()
    {
        Exercise(new Vector3(1.2f, 0, 0), 2);
        Exercise(new Vector3(-2, 0, 0), 1);
        Exercise(new Vector3(0, 1.5f, 0), 2);
        Exercise(new Vector3(0, 0, -1.4f), 2);
        Exercise(new Vector3(1.2f, 2, -1.2f), 1);
        Exercise(new Vector3(1, 0, 0), 0);
        Exercise(new Vector3(20, 0, 0), 0);
        Exercise(new Vector3(1.2f, 0, 0), 0, jump: true);
        Exercise(new Vector3(1.2f, 0, 0), 0, flags: PredictionInvalidation.Teleport);
        Exercise(new Vector3(1.2f, 0, 0), 0, anchor: false);
        Console.WriteLine($"PASS {checks} safe window assertions");
    }
}

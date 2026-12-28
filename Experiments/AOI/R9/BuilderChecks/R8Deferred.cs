using System;
using System.Collections.Generic;
using AOITest;
using UnityEngine;

internal static class R8Deferred
{
    private static PredictionStrategy selected = PredictionStrategy.Deferred;
    private static int checks;
    private static Bounds B(float x, float width = .4f) => new Bounds(new Vector3(x, 0, 0), new Vector3(width, .4f, .4f));
    private static void Check(bool condition, string name)
    {
        checks++;
        if (!condition) throw new Exception(name);
    }

    private static void Submit(IncrementalLooseGridCandidate grid, int t, float x, float speed = 3f,
        PredictionInvalidation reasons = PredictionInvalidation.None, long generation = 1)
    {
        grid.BeginObserverFrame();
        Check(grid.QueueMotionUpsert(0, generation, B(x), new Vector3(speed, 0, 0), t, t + 1, reasons, t * 3, t + 1), "accepted authority");
        grid.FlushDirty();
        grid.SealObserverFrame();
        Check(grid.TryReadPrediction(0, generation, out var body, out var fat, out _, out _, out _), "published body");
        Check(body.center.x == x && body.min.x >= fat.min.x && body.max.x <= fat.max.x, "real body inside registered coverage");
        var slots = new List<int>();
        grid.Query(B(x, .05f), slots);
        Check(slots.Count == 1 && slots[0] == 0, "published real query has no miss");
        grid.Query(B(x + 4, .05f), slots);
        Check(slots.Count == 0, "exact query does not publish prediction");
    }

    private static IncrementalLooseGridCandidate Seed(PredictionStrategy? strategy = null, float x = 7.6f, float speed = 3)
    {
        var grid = new IncrementalLooseGridCandidate(fatMargin: .5f, predictionWindowMs: 200, predictionStrategy: strategy ?? selected);
        Check(grid.QueueUpsert(0, 1, B(x)), "initial entity");
        grid.FlushDirty();
        Submit(grid, 0, x, speed);
        return grid;
    }

    private static void Main(string[] args)
    {
        if (args.Length == 1 && args[0] == "SafeWindow")
            selected = PredictionStrategy.SafeWindow;
        Console.WriteLine(selected);
        var a = Seed();
        Check(a.TotalSpatialReindexes == 1 && a.TotalFullPredictionCalculations == 1, "prediction does not mutate old registration");
        for (int t = 1; t < 4; t++) Submit(a, t, 7.6f + t * .145f);
        Check(a.TotalSpatialReindexes == 1 && a.TotalFullPredictionCalculations == 1, "no early registration or renewal");
        Submit(a, 4, 8.18f);
        Check(a.TotalSpatialReindexes == 2 && a.TotalDeferredCandidateCommits == 1 && a.TotalFullPredictionCalculations == 2, "actual matches candidate at deadline");
        Console.WriteLine("PASS deadline match: real move commits candidate once");

        a = Seed();
        for (int t = 1; t <= 4; t++) Submit(a, t, 7.6f + t * .02f, -3);
        Check(a.TotalSpatialReindexes == 1 && a.TotalDeferredCandidateCommits == 0 && a.TotalFullPredictionCalculations == 2, "deadline miss retains old registration and renews once");
        Check(a.TryReadPrediction(0, 1, out _, out _, out long due, out _, out bool predicted) && predicted && due == 8, "new deadline from latest authority");
        Console.WriteLine("PASS deadline miss: keeps old registration and renews");

        a = Seed();
        Submit(a, 1, 7.72f); Submit(a, 2, 7.86f); Submit(a, 3, 8.12f);
        Check(a.TotalSpatialReindexes == 2 && a.TotalDeferredCandidateCommits == 1, "actual out before deadline updates immediately");
        a = Seed();
        Submit(a, 1, 6.3f);
        Check(a.TotalSpatialReindexes == 2 && a.TotalDeferredCandidateCommits == 0, "unexpected cell uses real position fallback");
        a = Seed();
        Submit(a, 1, 8.11f, reasons: PredictionInvalidation.Teleport);
        Check(a.TotalSpatialReindexes == 2 && a.TotalDeferredCandidateCommits == 0, "hard relocation never consumes old candidate");
        a = Seed();
        a.StopObserverTracking();
        Submit(a, 1, 8.11f, 4f);
        Check(a.TotalSpatialReindexes == 2 && a.TotalDeferredCandidateCommits == 0, "old session candidate not reused");
        a = Seed();
        Submit(a, 1, 8.11f, generation: 2);
        Check(a.TotalSpatialReindexes == 2 && a.TotalDeferredCandidateCommits == 0, "old generation candidate not reused");
        Console.WriteLine("PASS early actual exit, off-target fallback, teleport, session and generation");

        a = Seed(PredictionStrategy.Early);
        Check(a.TotalSpatialReindexes == 2, "frozen Early is the negative control");
        Console.WriteLine($"PASS ALL {checks} local assertions");
    }
}

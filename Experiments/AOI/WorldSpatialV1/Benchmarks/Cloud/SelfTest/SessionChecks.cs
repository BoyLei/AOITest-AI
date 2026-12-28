using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using WorldSpatial.V1.Benchmarks.Cloud;

namespace A22SelfTest;

/// <summary>小规模真实 PublicAoiWorld 同 FishMMO 后端两臂会话、预热/轮换、回执与阻塞路径自测。</summary>
internal static partial class Program
{
    private static void RunSessionChecks(SelfTestContext context)
    {
        BenchmarkFixtureSpec spec = new(
            "selftest-local-smoke",
            24,
            FixtureMovement.Hundred,
            FixtureObservers.Two,
            ViewDensity.Dense,
            DuePattern.Dispersed,
            BenchmarkFixtureCatalog.DefaultSeed,
            2);
        BenchmarkFixture fixture = BenchmarkFixture.Build(spec);
        string sourceRoot = SourceTreeSnapshot.DiscoverRoot(Directory.GetCurrentDirectory());
        SourceTreeSnapshot source = SourceTreeSnapshot.Compute(sourceRoot);
        string sessionDir = Path.Combine(context.Workspace, "mini-session");
        bool switchAvailable = BenchmarkPredictionOption.IsAvailable;
        BenchmarkArmId[] arms = switchAvailable
            ? new[] { BenchmarkArmId.F0, BenchmarkArmId.F1 }
            : new[] { BenchmarkArmId.F1 };
        bool hasPair = arms.Length == 2;
        SessionDocument document = BenchmarkSessionRunner.Run(
            fixture,
            arms,
            2,
            1,
            BenchmarkFixtureCatalog.DefaultSeed,
            sessionDir,
            source,
            true,
            false);
        context.MiniSessionDir = sessionDir;
        context.MiniDocument = document;
        context.MiniFixture = fixture;
        context.Source = source;

        TestLog.Check(document.Status == "CompletedLocal", "session.completedLocal");
        TestLog.Check(document.LocalSmoke && !document.P01Eligible, "session.localNotP01");
        TestLog.Check(document.F0F1Comparable == hasPair, "session.f0f1Comparable");
        TestLog.Check(document.Pairs.Count == (hasPair ? 2 : 0), "session.pairCount");
        if (hasPair)
        {
            TestLog.Check(document.Pairs[0].Comparable && document.Pairs[1].Comparable, "session.twoPairsComparable");
        }
        int expectedRunCount = 3 * arms.Length;
        TestLog.Check(document.Runs.Count == expectedRunCount, "session.runCount");
        List<string> expectedRunIds = new();
        for (int i = 0; i < arms.Length; i++)
        {
            expectedRunIds.Add("warmup-0-" + BenchmarkArmCatalog.Get(arms[i]).Label);
        }

        for (int r = 0; r < 2; r++)
        {
            BenchmarkArmId[] order = SessionOrder.RoundOrder(arms, r);
            for (int i = 0; i < order.Length; i++)
            {
                expectedRunIds.Add("round-" + r + "-" + BenchmarkArmCatalog.Get(order[i]).Label);
            }
        }

        bool orderMatches = document.Runs.Count == expectedRunIds.Count;
        for (int i = 0; orderMatches && i < expectedRunIds.Count; i++)
        {
            orderMatches = document.Runs[i].RunId == expectedRunIds[i] &&
                document.Runs[i].Dir == expectedRunIds[i] &&
                document.Runs[i].Warmup == (i < arms.Length);
        }

        TestLog.Check(orderMatches, "session.actualManifestOrder");
        if (switchAvailable)
        {
            TestLog.Check(document.F0CoverageDisclosure.Contains("F1-F0", StringComparison.Ordinal), "session.f0Disclosure");
        }
        else
        {
            TestLog.Check(document.F0CoverageDisclosure.Contains(BenchmarkArmCatalog.F0GapCode, StringComparison.Ordinal), "session.f0Disclosure");
        }

        TestLog.Check(File.Exists(Path.Combine(sessionDir, "session.json")), "session.fileExists");
        bool receiptsValid = true;
        bool filesValid = true;
        bool noFirstDiff = true;
        bool providersReal = true;
        for (int i = 0; i < document.Runs.Count; i++)
        {
            RunManifestEntry entry = document.Runs[i];
            string runDir = Path.Combine(sessionDir, entry.Dir);
            string receiptPath = Path.Combine(runDir, "receipt.json");
            string tracePath = Path.Combine(runDir, "trace.jsonl");
            string logPath = Path.Combine(runDir, "run.log");
            if (!File.Exists(receiptPath) || !File.Exists(tracePath) || !File.Exists(logPath))
            {
                filesValid = false;
                continue;
            }

            using JsonDocument receiptDoc = JsonDocument.Parse(File.ReadAllText(receiptPath));
            JsonElement receipt = receiptDoc.RootElement;
            if (receipt.GetProperty("arm").GetString() != entry.Arm ||
                receipt.GetProperty("warmup").GetBoolean() != entry.Warmup ||
                receipt.GetProperty("round").GetInt32() != entry.Round ||
                receipt.GetProperty("fixtureHash").GetString() != fixture.FixtureHash ||
                receipt.GetProperty("scriptSha256").GetString() != fixture.ScriptSha256 ||
                receipt.GetProperty("sourceTreeSha256").GetString() != source.Sha256 ||
                receipt.GetProperty("frames").GetInt32() != fixture.Frames.Length ||
                receipt.GetProperty("exitCode").GetInt32() != 0 ||
                receipt.GetProperty("status").GetString() != "Completed")
            {
                receiptsValid = false;
            }

            if (receipt.GetProperty("firstDifference").GetString()!.Length != 0)
            {
                noFirstDiff = false;
            }

            bool expectedPrediction = entry.Arm == "F1";
            const string ExpectedProviderId = "fishmmo-timerwheel-1155a0dee2f9";
            const string ExpectedProviderKind = "FishMMO";
            if (receipt.GetProperty("predictionEnabled").GetBoolean() != expectedPrediction ||
                receipt.GetProperty("appliedPredictionEnabled").GetBoolean() != expectedPrediction ||
                (entry.Arm == "F0" && !receipt.GetProperty("predictionOptionAvailable").GetBoolean()) ||
                receipt.GetProperty("actualProviderKind").GetString() != ExpectedProviderKind ||
                receipt.GetProperty("actualProviderId").GetString() != ExpectedProviderId ||
                !receipt.GetProperty("providerExpected").GetBoolean() ||
                receipt.GetProperty("providerSwitched").GetBoolean())
            {
                providersReal = false;
            }

            if (entry.Arm == "F0" && receipt.GetProperty("appliedPredictionEnabled").GetBoolean())
            {
                providersReal = false;
            }

            string traceText = File.ReadAllText(tracePath);
            if (traceText.Split('\n', StringSplitOptions.RemoveEmptyEntries).Length != fixture.Frames.Length ||
                Sha256(traceText) != receipt.GetProperty("traceSha256").GetString())
            {
                receiptsValid = false;
            }

            if (receipt.GetProperty("expectedDueTotal").GetInt64() != receipt.GetProperty("processedDueTotal").GetInt64())
            {
                noFirstDiff = false;
            }
        }

        TestLog.Check(filesValid, "session.runFilesComplete");
        TestLog.Check(receiptsValid, "session.receiptsBoundAndTraced");
        TestLog.Check(noFirstDiff, "session.noTruthOrDueDifference");
        TestLog.Check(providersReal, "session.realProvidersNoFallback");
        CheckNoForbiddenPaths(sessionDir, "session.evidenceHygiene");

        if (!switchAvailable)
        {
            string blockedDir = Path.Combine(context.Workspace, "blocked-session");
            SessionDocument blocked = BenchmarkSessionRunner.Run(
                fixture,
                new[] { BenchmarkArmId.F0 },
                1,
                0,
                BenchmarkFixtureCatalog.DefaultSeed,
                blockedDir,
                source,
                true,
                false);
            TestLog.Check(blocked.Status == "Blocked" && blocked.BlockedCode == BenchmarkArmCatalog.F0GapCode, "session.f0BlockedNoFakeRun");
            TestLog.Check(blocked.Runs.Count == 0 && Directory.GetDirectories(blockedDir).Length == 0, "session.f0CreatesNoWorldRun");
            TestLog.Check(File.Exists(Path.Combine(blockedDir, "session.json")), "session.f0BlockedSessionFile");
            CheckNoForbiddenPaths(blockedDir, "session.f0BlockedHygiene");
        }
        else
        {
            TestLog.Check(!BenchmarkArmCatalog.Get(BenchmarkArmId.F0).IsBlocked && BenchmarkPredictionOption.DefaultEnabled, "session.f0RealSwitchReady");
        }

        bool badRoundsRejected = false;
        try
        {
            BenchmarkSessionRunner.Run(fixture, arms, 0, 0, 1, Path.Combine(context.Workspace, "bad-rounds"), source, true, false);
        }
        catch (ArgumentOutOfRangeException)
        {
            badRoundsRejected = true;
        }

        TestLog.Check(badRoundsRejected, "session.invalidRoundsRejected");
        bool badWarmupRejected = false;
        try
        {
            BenchmarkSessionRunner.Run(fixture, arms, 1, -1, 1, Path.Combine(context.Workspace, "bad-warmup"), source, true, false);
        }
        catch (ArgumentOutOfRangeException)
        {
            badWarmupRejected = true;
        }

        TestLog.Check(badWarmupRejected, "session.invalidWarmupRejected");
    }
}

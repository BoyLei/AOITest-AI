using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using WorldSpatial.V1.Benchmarks.Cloud;

namespace A22SelfTest;

/// <summary>小规模真实 PublicAoiWorld 双 provider 会话、预热/轮换、回执与阻塞路径自测。</summary>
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
        BenchmarkArmId[] arms = { BenchmarkArmId.R1, BenchmarkArmId.F1 };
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
        TestLog.Check(document.R1F1Comparable, "session.r1f1Comparable");
        TestLog.Check(document.Pairs.Count == 2 && document.Pairs[0].Comparable && document.Pairs[1].Comparable, "session.twoPairsComparable");
        TestLog.Check(document.Runs.Count == 6, "session.sixRuns");
        string[] expectedRunIds =
        {
            "warmup-0-R1", "warmup-0-F1",
            "round-0-R1", "round-0-F1",
            "round-1-F1", "round-1-R1"
        };
        bool orderMatches = document.Runs.Count == expectedRunIds.Length;
        for (int i = 0; orderMatches && i < expectedRunIds.Length; i++)
        {
            orderMatches = document.Runs[i].RunId == expectedRunIds[i] &&
                document.Runs[i].Dir == expectedRunIds[i] &&
                document.Runs[i].Warmup == (i < 2);
        }

        TestLog.Check(orderMatches, "session.actualManifestOrder");
        TestLog.Check(document.R0CoverageDisclosure.Contains(BenchmarkArmCatalog.R0GapCode, StringComparison.Ordinal), "session.r0Disclosure");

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

            string expectedProviderId = entry.Arm == "R1" ? "reference-deadline-m1" : "fishmmo-timerwheel-1155a0dee2f9";
            if (!receipt.GetProperty("predictionEnabled").GetBoolean() ||
                receipt.GetProperty("actualProviderKind").GetString() != (entry.Arm == "R1" ? "Reference" : "FishMMO") ||
                receipt.GetProperty("actualProviderId").GetString() != expectedProviderId ||
                !receipt.GetProperty("providerExpected").GetBoolean() ||
                receipt.GetProperty("providerSwitched").GetBoolean())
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

        string blockedDir = Path.Combine(context.Workspace, "blocked-session");
        SessionDocument blocked = BenchmarkSessionRunner.Run(
            fixture,
            new[] { BenchmarkArmId.R0 },
            1,
            0,
            BenchmarkFixtureCatalog.DefaultSeed,
            blockedDir,
            source,
            true,
            false);
        TestLog.Check(blocked.Status == "Blocked" && blocked.BlockedCode == BenchmarkArmCatalog.R0GapCode, "session.r0BlockedNoFakeRun");
        TestLog.Check(blocked.Runs.Count == 0 && Directory.GetDirectories(blockedDir).Length == 0, "session.r0CreatesNoWorldRun");
        TestLog.Check(File.Exists(Path.Combine(blockedDir, "session.json")), "session.r0BlockedSessionFile");
        CheckNoForbiddenPaths(blockedDir, "session.r0BlockedHygiene");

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

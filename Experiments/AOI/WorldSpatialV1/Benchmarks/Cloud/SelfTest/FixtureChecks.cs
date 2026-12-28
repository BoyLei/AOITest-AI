using System;
using System.Collections.Generic;
using WorldSpatial.V1.Benchmarks.Cloud;

namespace A22SelfTest;

/// <summary>固定夹具、两臂目录与轮次顺序的自测检查。</summary>
internal static partial class Program
{
    private static void RunFixtureChecks()
    {
        TestLog.Check(BenchmarkFixtureCatalog.All.Count == 48, "fixture.catalog48");
        HashSet<string> ids = new();
        HashSet<string> hashes = new();
        for (int i = 0; i < BenchmarkFixtureCatalog.All.Count; i++)
        {
            BenchmarkFixtureSpec item = BenchmarkFixtureCatalog.All[i];
            TestLog.Check(ids.Add(item.ScenarioId), "fixture.uniqueId." + i);
            string hash = BenchmarkFixtureCatalog.ComputeFixtureHash(item);
            TestLog.Check(hash.Length == 64 && hashes.Add(hash), "fixture.uniqueHash." + i);
            TestLog.Check(item.EntityCount == BenchmarkFixtureCatalog.P01EntityCount, "fixture.p01Entities." + i);
        }

        BenchmarkFixtureSpec spec = BenchmarkFixtureCatalog.Get("p01-move100-obs2-dense-simultaneous");
        BenchmarkFixture fixture = BenchmarkFixture.Build(spec);
        BenchmarkFixture again = BenchmarkFixture.Build(spec);
        TestLog.Check(fixture.EntityCount == 17689, "fixture.entityCount17689");
        TestLog.Check(fixture.TotalLogicalEntities == 17753, "fixture.logical17753");
        TestLog.Check(fixture.Side == 133, "fixture.side133");
        TestLog.Check(fixture.Frames.Length == 11, "fixture.frames11");
        TestLog.Check(fixture.InitialViews.Length == 2 && fixture.UpdatedViews.Length == 2, "fixture.twoObservers");
        TestLog.Check(fixture.FixtureHash == again.FixtureHash, "fixture.hashDeterministic");
        TestLog.Check(fixture.ScriptSha256 == again.ScriptSha256 && fixture.ScriptSha256.Length == 64, "fixture.scriptDeterministic");

        int initialCreate = 0;
        int initialSetMotion = 0;
        int deaths = 0;
        int births = 0;
        int deadStart = fixture.EntityCount - fixture.Spec.DeathBirthCount;
        int liveMoving = 0;
        for (int i = 0; i < fixture.Frames[0].Operations.Length; i++)
        {
            BenchmarkScriptOp op = fixture.Frames[0].Operations[i];
            if (op.Kind == ScriptOpKind.CreateEntity)
            {
                initialCreate++;
            }
        }

        for (int i = 0; i < fixture.Frames[1].Operations.Length; i++)
        {
            BenchmarkScriptOp op = fixture.Frames[1].Operations[i];
            if (op.Kind == ScriptOpKind.SetMotion)
            {
                initialSetMotion++;
                if (op.Index < deadStart)
                {
                    liveMoving++;
                }
            }
        }

        for (int i = 0; i < fixture.Frames[3].Operations.Length; i++)
        {
            BenchmarkScriptOp op = fixture.Frames[3].Operations[i];
            if (op.Kind == ScriptOpKind.RemoveEntity)
            {
                deaths++;
            }
            else if (op.Kind == ScriptOpKind.CreateEntity && op.EntityId >= 1000000)
            {
                births++;
            }
        }

        TestLog.Check(initialCreate == 17689, "fixture.frame0.create17689");
        TestLog.Check(initialSetMotion == 17689, "fixture.frame1.motion17689");
        TestLog.Check(liveMoving == 17625, "fixture.liveMoving17625");
        TestLog.Check(deaths == 64 && births == 64, "fixture.deathBirth64");
        TestLog.Check(fixture.Frames[0].Segment == "First" && fixture.Frames[4].Segment == "Peak" &&
            fixture.Frames[9].Segment == "Peak", "fixture.simultaneousSegments");
        TestLog.Check(fixture.Frames[4].ExpectedDue == liveMoving, "fixture.dueTick80AllLiveMoving");
        TestLog.Check(fixture.Frames[5].ExpectedDue == 0, "fixture.dueTick100NoneSimultaneous");
        TestLog.Check(fixture.Frames[9].ExpectedDue == liveMoving, "fixture.dueTick180RenewAllLiveMoving");

        BenchmarkFixtureSpec zeroSpec = new(
            "selftest-zero",
            120,
            FixtureMovement.Zero,
            FixtureObservers.One,
            ViewDensity.Sparse,
            DuePattern.Dispersed,
            42,
            12);
        BenchmarkFixture zeroFixture = BenchmarkFixture.Build(zeroSpec);
        long zeroDue = 0;
        int zeroMotions = 0;
        for (int f = 0; f < zeroFixture.Frames.Length; f++)
        {
            zeroDue += zeroFixture.Frames[f].ExpectedDue;
            for (int i = 0; i < zeroFixture.Frames[f].Operations.Length; i++)
            {
                if (zeroFixture.Frames[f].Operations[i].Kind == ScriptOpKind.SetMotion)
                {
                    zeroMotions++;
                }
            }
        }

        TestLog.Check(zeroMotions == 0 && zeroDue == 0, "fixture.zeroMovementNoPlanNoDue");

        BenchmarkFixtureSpec tenSpec = new(
            "selftest-ten",
            120,
            FixtureMovement.Ten,
            FixtureObservers.Three,
            ViewDensity.Dense,
            DuePattern.Dispersed,
            43,
            12);
        BenchmarkFixture tenFixture = BenchmarkFixture.Build(tenSpec);
        int tenMotions = 0;
        HashSet<long> dueTicks = new();
        for (int f = 0; f < tenFixture.Frames.Length; f++)
        {
            if (tenFixture.Frames[f].ExpectedDue > 0)
            {
                dueTicks.Add(tenFixture.Frames[f].Tick);
            }

            for (int i = 0; i < tenFixture.Frames[f].Operations.Length; i++)
            {
                if (tenFixture.Frames[f].Operations[i].Kind == ScriptOpKind.SetMotion)
                {
                    tenMotions++;
                }
            }
        }

        TestLog.Check(tenFixture.InitialViews.Length == 3, "fixture.threeObservers");
        TestLog.Check(tenMotions == 23, "fixture.tenPercentTwoRevisions");
        TestLog.Check(dueTicks.Count >= 2, "fixture.dispersedDueTicks");
        TestLog.Check(DuePattern.Dispersed != DuePattern.Simultaneous, "fixture.dueEnumsDistinct");

        bool badSpec = false;
        try
        {
            BenchmarkFixtureSpec invalid = new(
                "bad",
                0,
                FixtureMovement.Zero,
                FixtureObservers.Zero,
                ViewDensity.Sparse,
                DuePattern.Simultaneous,
                1,
                0);
            TestLog.Check(invalid != null, "fixture.unreachable");
        }
        catch (ArgumentOutOfRangeException)
        {
            badSpec = true;
        }

        TestLog.Check(badSpec, "fixture.invalidCountRejected");
        bool badScenario = false;
        try
        {
            BenchmarkFixtureCatalog.Get("missing-scenario");
        }
        catch (ArgumentException)
        {
            badScenario = true;
        }

        TestLog.Check(badScenario, "fixture.unknownScenarioRejected");
        RunF0EvidenceChecks();
    }

    private static void RunArmAndOrderChecks()
    {
        BenchmarkArmSpec f0 = BenchmarkArmCatalog.Get(BenchmarkArmId.F0);
        BenchmarkArmSpec f1 = BenchmarkArmCatalog.Get(BenchmarkArmId.F1);
        TestLog.Check(BenchmarkArmCatalog.All.Count == 2 && BenchmarkArmCatalog.All[0].Id == BenchmarkArmId.F0 &&
            BenchmarkArmCatalog.All[1].Id == BenchmarkArmId.F1, "arm.catalogOrderF0F1");
        if (BenchmarkPredictionOption.IsAvailable)
        {
            TestLog.Check(!f0.IsBlocked && f0.BlockedCode.Length == 0 && f0.BlockedReason.Length == 0, "arm.f0EnabledByPublishedSwitch");
        }
        else
        {
            TestLog.Check(f0.IsBlocked && f0.BlockedCode == BenchmarkArmCatalog.F0GapCode, "arm.f0BlockedGap");
        }

        TestLog.Check(!f0.PredictionEnabled && f0.RequestedProvider.ToString() == "FishMMO" &&
            f0.ExpectedProviderId == "fishmmo-timerwheel-1155a0dee2f9", "arm.f0Config");
        TestLog.Check(BenchmarkPredictionOption.DefaultEnabled, "arm.predictionDefaultOn");
        TestLog.Check(BenchmarkPredictionOption.ValidateOnDefault(BenchmarkPredictionOption.DefaultEnabled).Length == 0, "arm.onDefaultValidator");
        TestLog.Check(!f1.IsBlocked && f1.PredictionEnabled && f1.RequestedProvider.ToString() == "FishMMO" &&
            f1.ExpectedProviderId == "fishmmo-timerwheel-1155a0dee2f9", "arm.f1Config");
        TestLog.Check(f0.RequestedProvider == f1.RequestedProvider && f0.ExpectedProviderId == f1.ExpectedProviderId,
            "arm.sameFishBackend");
        if (BenchmarkPredictionOption.IsAvailable)
        {
            TestLog.Check(BenchmarkArmCatalog.F0CoverageDisclosure().Contains("F1-F0", StringComparison.Ordinal), "arm.f0Disclosure");
        }
        else
        {
            TestLog.Check(BenchmarkArmCatalog.F0CoverageDisclosure().Contains(BenchmarkArmCatalog.F0GapCode, StringComparison.Ordinal), "arm.f0Disclosure");
        }
        BenchmarkArmId[] parsed = BenchmarkArmCatalog.ParseList("F0,F1");
        TestLog.Check(parsed.Length == 2 && parsed[0] == BenchmarkArmId.F0 && parsed[1] == BenchmarkArmId.F1, "arm.parseList");
        BenchmarkArmId[] reversed = BenchmarkArmCatalog.ParseList("F1,F0");
        TestLog.Check(reversed.Length == 2 && reversed[0] == BenchmarkArmId.F1 && reversed[1] == BenchmarkArmId.F0, "arm.parseListReversed");

        bool duplicateRejected = false;
        try
        {
            BenchmarkArmCatalog.ParseList("F0,F0");
        }
        catch (ArgumentException)
        {
            duplicateRejected = true;
        }

        TestLog.Check(duplicateRejected, "arm.duplicateRejected");
        bool unknownRejected = false;
        try
        {
            BenchmarkArmCatalog.ParseList("F9");
        }
        catch (ArgumentException)
        {
            unknownRejected = true;
        }

        TestLog.Check(unknownRejected, "arm.unknownRejected");

        string[] retiredLabels = { "R0", "R1", "0", "1", "2", "3", "f0", "f1", "F2", "" };
        bool retiredRejected = true;
        for (int i = 0; i < retiredLabels.Length; i++)
        {
            try
            {
                BenchmarkArmCatalog.ParseList(retiredLabels[i]);
                retiredRejected = false;
            }
            catch (ArgumentException)
            {
            }
        }

        TestLog.Check(retiredRejected, "arm.retiredLabelsRejected");

        int[] retiredValues = { 0, 1, 99, -1 };
        bool retiredEnumRejected = true;
        for (int i = 0; i < retiredValues.Length; i++)
        {
            try
            {
                BenchmarkArmCatalog.Get((BenchmarkArmId)retiredValues[i]);
                retiredEnumRejected = false;
            }
            catch (ArgumentOutOfRangeException)
            {
            }
        }

        TestLog.Check(retiredEnumRejected, "arm.retiredEnumValuesRejected");

        BenchmarkArmId[] all = { BenchmarkArmId.F0, BenchmarkArmId.F1 };
        BenchmarkArmId[] o0 = SessionOrder.RoundOrder(all, 0);
        BenchmarkArmId[] o1 = SessionOrder.RoundOrder(all, 1);
        BenchmarkArmId[] o2 = SessionOrder.RoundOrder(all, 2);
        BenchmarkArmId[] o3 = SessionOrder.RoundOrder(all, 3);
        TestLog.Check(o0[0] == BenchmarkArmId.F0 && o0[1] == BenchmarkArmId.F1, "order.round0Forward");
        TestLog.Check(o1[0] == BenchmarkArmId.F1 && o1[1] == BenchmarkArmId.F0, "order.round1Reverse");
        TestLog.Check(o2[0] == BenchmarkArmId.F1 && o2[1] == BenchmarkArmId.F0, "order.round2RotatedForward");
        TestLog.Check(o3[0] == BenchmarkArmId.F0 && o3[1] == BenchmarkArmId.F1, "order.round3RotatedReverse");
        TestLog.Check(SessionOrder.RoundOrder(all, 0)[1] == BenchmarkArmId.F1, "order.deterministic");
        BenchmarkArmId[] warm = SessionOrder.WarmupOrder(all);
        TestLog.Check(warm[0] == BenchmarkArmId.F0 && warm[1] == BenchmarkArmId.F1, "order.warmupForward");

        bool duplicateOrderRejected = false;
        try
        {
            SessionOrder.RoundOrder(new[] { BenchmarkArmId.F1, BenchmarkArmId.F1 }, 0);
        }
        catch (ArgumentException)
        {
            duplicateOrderRejected = true;
        }

        TestLog.Check(duplicateOrderRejected, "order.duplicateRejected");
        bool retiredOrderRejected = false;
        try
        {
            SessionOrder.RoundOrder(new[] { (BenchmarkArmId)0, (BenchmarkArmId)1 }, 0);
        }
        catch (ArgumentOutOfRangeException)
        {
            retiredOrderRejected = true;
        }

        TestLog.Check(retiredOrderRejected, "order.retiredEnumRejected");
        bool negativeRoundRejected = false;
        try
        {
            SessionOrder.RoundOrder(all, -1);
        }
        catch (ArgumentOutOfRangeException)
        {
            negativeRoundRejected = true;
        }

        TestLog.Check(negativeRoundRejected, "order.negativeRoundRejected");
    }

    private static void RunF0EvidenceChecks()
    {
        FrameSample[] clean = CreateCleanF0Evidence();
        TestLog.Check(BenchmarkF0EvidenceValidator.ValidateRun(false, clean).Length == 0, "f0.validatorAcceptsCleanEvidence");
        TestLog.Check(ValidateMutated(1, (s) => s.InputSetMotionGuaranteedLinear = 0) == "not-guaranteed-linear", "f0.validatorLinearTrust");
        TestLog.Check(ValidateMutated(2, (s) => s.PoseOnlyDelta = 1) == "off-pose-only", "f0.validatorPoseOnly");
        TestLog.Check(ValidateMutated(2, (s) => s.BoundaryPredictionsDelta = 1) == "off-boundary-prediction", "f0.validatorBoundary");
        TestLog.Check(ValidateMutated(2, (s) => s.IssuedCertificatesDelta = 1) == "off-issued-certificate", "f0.validatorIssued");
        TestLog.Check(ValidateMutated(2, (s) => s.CertificatePresentCount = 1) == "off-certificate-present", "f0.validatorCertPresent");
        TestLog.Check(ValidateMutated(2, (s) => s.AppointmentPresentCount = 1) == "off-prediction-appointment", "f0.validatorAppointment");
        TestLog.Check(ValidateMutated(2, (s) => s.RecheckSamplesDelta = 0) == "off-sample-recheck-mismatch", "f0.validatorRecheckSamples");
        TestLog.Check(ValidateMutated(2, (s) => s.RecheckCountDelta = 0) == "off-no-actual-recheck", "f0.validatorRecheckCount");
        TestLog.Check(ValidateMutated(2, (s) => s.ProcessedDueDelta = 1) == "off-due-processed", "f0.validatorDue");
    }

    private static string ValidateMutated(int index, Action<FrameSample> mutate)
    {
        FrameSample[] samples = CreateCleanF0Evidence();
        mutate(samples[index]);
        return BenchmarkF0EvidenceValidator.ValidateRun(false, samples);
    }

    internal static FrameSample[] CreateCleanF0Evidence()
    {
        FrameSample[] samples = new FrameSample[3];
        samples[0] = new FrameSample
        {
            FrameIndex = 0,
            Tick = 0,
            Segment = "First",
            ExpectedDue = 0,
            InputOperations = 4,
            InputCreate = 4,
            InputSetMotion = 0,
            InputSetMotionGuaranteedLinear = 0,
            InputSetPosition = 0,
            PoseOnlyDelta = 0,
            RecheckSamplesDelta = 0,
            RecheckCountDelta = 0,
            ProcessedDueDelta = 0
        };
        samples[1] = new FrameSample
        {
            FrameIndex = 1,
            Tick = 20,
            Segment = "Command",
            ExpectedDue = 0,
            InputOperations = 4,
            InputSetMotion = 4,
            InputSetMotionGuaranteedLinear = 4,
            InputSetPosition = 0,
            PoseOnlyDelta = 0,
            RecheckSamplesDelta = 0,
            RecheckCountDelta = 0,
            ProcessedDueDelta = 0
        };
        samples[2] = new FrameSample
        {
            FrameIndex = 2,
            Tick = 40,
            Segment = "Normal",
            ExpectedDue = 0,
            InputOperations = 4,
            InputSetPosition = 4,
            PoseOnlyDelta = 0,
            RecheckSamplesDelta = 4,
            RecheckCountDelta = 4,
            ProcessedDueDelta = 0
        };
        return samples;
    }
}

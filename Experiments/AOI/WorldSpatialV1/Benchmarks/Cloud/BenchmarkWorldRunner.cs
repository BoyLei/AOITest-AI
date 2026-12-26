using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text;
using WorldSpatial.V1.Contracts;
using WorldSpatial.V1.Geometry;
using WorldSpatial.V1.Integration.Deadline;
using WorldSpatial.V1.Integration.PublicFacade;
using WorldSpatial.V1.Ports;

namespace WorldSpatial.V1.Benchmarks.Cloud;

/// <summary>单个臂×轮次的真实 PublicAoiWorld 整帧运行器：固定脚本、真实 FishMMO provider、逐帧原始记录与独立预期核对。</summary>
public static class BenchmarkWorldRunner
{
    public const string RunnerVersion = "A22-WorldRunner-v2";

    /// <summary>执行一次非空基准运行，写入 trace.jsonl、receipt.json、run.log 并返回回执。</summary>
    public static RunReceipt Run(
        BenchmarkFixture fixture,
        BenchmarkArmSpec arm,
        bool warmup,
        int round,
        long seed,
        string runId,
        string runDirectory,
        SourceTreeSnapshot source,
        bool localSmoke,
        bool p01Eligible,
        long worldId)
    {
        if (arm.IsBlocked)
        {
            throw new InvalidOperationException("blocked arm cannot run: " + arm.BlockedCode);
        }

        if (worldId <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(worldId));
        }

        BenchmarkArmSpec expectedArm = BenchmarkArmCatalog.Get(arm.Id);
        if (arm.Label != expectedArm.Label || arm.PredictionEnabled != expectedArm.PredictionEnabled ||
            arm.RequestedProvider != expectedArm.RequestedProvider || arm.ExpectedProviderId != expectedArm.ExpectedProviderId)
        {
            throw new ArgumentException("arm does not match the Fish F0/F1 catalog", nameof(arm));
        }

        Directory.CreateDirectory(runDirectory);
        MachineInfo machine = MachineInfo.Capture();
        RunReceipt receipt = new()
        {
            RunId = runId,
            ScenarioId = fixture.Spec.ScenarioId,
            FixtureHash = fixture.FixtureHash,
            ScriptSha256 = fixture.ScriptSha256,
            SourceTreeSha256 = source.Sha256,
            SourceFileCount = source.FileCount,
            EntityCount = fixture.EntityCount,
            LocalSmoke = localSmoke,
            P01Eligible = p01Eligible,
            Arm = arm.Label,
            PredictionEnabled = arm.PredictionEnabled,
            RequestedProvider = arm.RequestedProvider.ToString(),
            Warmup = warmup,
            Round = round,
            Seed = seed,
            StopwatchFrequency = Stopwatch.Frequency,
            Machine = machine
        };

        FrameSample[] samples = new FrameSample[fixture.Frames.Length];
        for (int i = 0; i < samples.Length; i++)
        {
            samples[i] = new FrameSample
            {
                FrameIndex = fixture.Frames[i].FrameIndex,
                Tick = fixture.Frames[i].Tick,
                Segment = fixture.Frames[i].Segment,
                ExpectedDue = arm.PredictionEnabled ? fixture.Frames[i].ExpectedDue : 0L
            };
        }

        int total = fixture.TotalLogicalEntities;
        EntityHandle[] handles = new EntityHandle[total];
        ObserverHandle[] observers = new ObserverHandle[fixture.InitialViews.Length];
        bool[] expectedAlive = new bool[total];
        double[] expectedX = new double[total];
        double[] expectedY = new double[total];
        double[] expectedZ = new double[total];
        ShapeConfig[] expectedShapes = new ShapeConfig[total];
        EntityHandle[] visibleBuffer = new EntityHandle[total + 16];
        EntityHandle[] preloadBuffer = new EntityHandle[total + 16];
        EntityHandle[] cellBuffer = new EntityHandle[total + 16];
        int probeCount = Math.Min(64, total);
        int[] probeIndices = new int[probeCount];
        for (int k = 0; k < probeCount; k++)
        {
            probeIndices[k] = (int)((long)k * total / probeCount);
        }

        int[] probeCellX = { 0, 1, 0, 1, 2, 3, 4, 5 };
        int[] probeCellZ = { 0, 0, 1, 1, 2, 3, 4, 5 };
        bool[] providerPerFrameMismatch = new bool[fixture.Frames.Length];

        long totalExpectedDue = 0;
        long totalProcessedDue = 0;
        long totalRejectedDue = 0;
        long totalCallbackBatches = 0;
        long totalCallbackChanges = 0;
        string firstDifference = "";
        string initialProviderKind = "";
        string initialProviderId = "";
        bool providerSwitched = false;
        int providerSwitchFrame = -1;
        bool providerExpected = false;

        WorldSession owner = new(worldId, 1);
        DeadlineHostOptions options = BenchmarkHostProfile.CreateOptions(fixture.Spec, arm.PredictionEnabled);
        bool predictionOptionAvailable = BenchmarkPredictionOption.IsAvailable;
        bool appliedPredictionEnabled = BenchmarkPredictionOption.Read(options);
        if (appliedPredictionEnabled != arm.PredictionEnabled)
        {
            throw new InvalidOperationException("prediction-policy-apply-mismatch");
        }

        using (PublicAoiWorld world = new(owner, arm.RequestedProvider, options))
        {
            initialProviderKind = world.ProviderKind.ToString();
            initialProviderId = world.ProviderId;
            providerExpected = world.ProviderKind == arm.RequestedProvider && world.ProviderId == arm.ExpectedProviderId;

            CallbackAccumulator accumulator = new();
            world.Changed += accumulator.OnChanged;
            try
            {
                for (int f = 0; f < fixture.Frames.Length; f++)
                {
                    BenchmarkFramePlan plan = fixture.Frames[f];
                    FrameSample sample = samples[f];
                    accumulator.Reset();

                    long versionBefore = world.PublishedVersion;
                    long processedDueBefore = world.ProcessedDueCount;
                    long rejectedDueBefore = world.RejectedDue;
                    long poseOnlyBefore = world.PoseOnlySampleCount;
                    long issuedBefore = world.IssuedCertificateCount;
                    long boundaryBefore = world.BoundaryPredictionCount;
                    long recheckCountBefore = world.RecheckCount;
                    long rebuildBefore = world.RebuildCount;
                    long expansionBefore = world.ExpansionCount;
                    long truncationBefore = world.TruncationCount;
                    long scalarBefore = world.RegistrationScalarCount;
                    long bodyBuildBefore = world.BodyBuildCount;
                    long precisionEvalBefore = world.PrecisionEvaluationCount;
                    long precisionBodyBefore = world.PrecisionBodyBuildCount;
                    long precisionDirtyBefore = world.PrecisionBodyDirtyWriteCount;
                    long layerCoverageBefore = world.LayerCoverageApplyCount;
                    long largeObserverBefore = world.LargeObserverDiffCount;
                    long subscriptionReadsBefore = world.Diagnostics.SubscriptionCellReads;
                    long denseTailBefore = world.Diagnostics.DenseTailSwapCount;
                    long publishFailuresBefore = world.PublishFailures;
                    long observerSyncFailuresBefore = world.ObserverSyncFailures;

                    int inputCreate = 0;
                    int inputSetMotion = 0;
                    int inputSetMotionGuaranteedLinear = 0;
                    int inputSetPosition = 0;
                    int inputRemove = 0;
                    int inputObserverRegister = 0;
                    int inputObserverUpdate = 0;
                    int actualWrites = 0;
                    int rejected = 0;
                    ulong operationDigest = A22Canon.FnvStart();

                    long start = Stopwatch.GetTimestamp();
                    long allocatedBefore = GC.GetAllocatedBytesForCurrentThread();
                    for (int i = 0; i < plan.Operations.Length; i++)
                    {
                        BenchmarkScriptOp op = plan.Operations[i];
                        switch (op.Kind)
                        {
                            case ScriptOpKind.RegisterObserver:
                            {
                                inputObserverRegister++;
                                ObserverHandle observer = world.RegisterObserver(fixture.InitialViews[op.Index]);
                                observers[op.Index] = observer;
                                bool ok = observer != default(ObserverHandle);
                                operationDigest = A22Canon.FnvAdd(operationDigest, ok);
                                if (ok)
                                {
                                    actualWrites++;
                                }
                                else
                                {
                                    rejected++;
                                }

                                break;
                            }
                            case ScriptOpKind.CreateEntity:
                            {
                                inputCreate++;
                                EntityHandle handle = world.Create(op.EntityId, op.Position, op.Shape);
                                handles[op.Index] = handle;
                                bool ok = handle != default(EntityHandle);
                                operationDigest = A22Canon.FnvAdd(operationDigest, ok);
                                if (ok)
                                {
                                    actualWrites++;
                                }
                                else
                                {
                                    rejected++;
                                }

                                break;
                            }
                            case ScriptOpKind.SetPosition:
                            {
                                inputSetPosition++;
                                WriteStatus status = world.SetPosition(handles[op.Index], op.Position);
                                operationDigest = A22Canon.FnvAdd(operationDigest, (long)status);
                                if (status == WriteStatus.Queued)
                                {
                                    actualWrites++;
                                }
                                else
                                {
                                    rejected++;
                                }

                                break;
                            }
                            case ScriptOpKind.SetMotion:
                            {
                                inputSetMotion++;
                                if (op.Plan.Trust == MotionTrust.GuaranteedLinear)
                                {
                                    inputSetMotionGuaranteedLinear++;
                                }

                                WriteStatus status = world.SetMotion(handles[op.Index], op.Plan);
                                operationDigest = A22Canon.FnvAdd(operationDigest, (long)status);
                                if (status == WriteStatus.Queued)
                                {
                                    actualWrites++;
                                }
                                else
                                {
                                    rejected++;
                                }

                                break;
                            }
                            case ScriptOpKind.RemoveEntity:
                            {
                                inputRemove++;
                                WriteStatus status = world.Remove(handles[op.Index]);
                                operationDigest = A22Canon.FnvAdd(operationDigest, (long)status);
                                if (status == WriteStatus.Queued)
                                {
                                    actualWrites++;
                                }
                                else
                                {
                                    rejected++;
                                }

                                break;
                            }
                            case ScriptOpKind.UpdateObserver:
                            {
                                inputObserverUpdate++;
                                WriteStatus status = world.UpdateObserver(observers[op.Index], fixture.UpdatedViews[op.Index]);
                                operationDigest = A22Canon.FnvAdd(operationDigest, (long)status);
                                if (status == WriteStatus.Queued)
                                {
                                    actualWrites++;
                                }
                                else
                                {
                                    rejected++;
                                }

                                break;
                            }
                        }
                    }

                    TickStatus tickStatus = world.Tick(plan.Tick);
                    operationDigest = A22Canon.FnvAdd(operationDigest, (long)tickStatus);
                    int queryVisibleCalls = 0;
                    int queryVisibleWritten = 0;
                    int queryPreloadCalls = 0;
                    int queryPreloadWritten = 0;
                    int queryStateCalls = 0;
                    int queryCellCalls = 0;
                    int queryCellWritten = 0;
                    for (int o = 0; o < observers.Length; o++)
                    {
                        if (observers[o] == default(ObserverHandle))
                        {
                            continue;
                        }

                        ReadCount visible = world.GetVisible(observers[o], visibleBuffer);
                        queryVisibleCalls++;
                        queryVisibleWritten += visible.Written;
                        ReadCount preload = world.GetPreload(observers[o], preloadBuffer);
                        queryPreloadCalls++;
                        queryPreloadWritten += preload.Written;
                        if (visible.Status != ReadStatus.Complete || preload.Status != ReadStatus.Complete)
                        {
                            rejected++;
                        }

                        for (int k = 0; k < probeIndices.Length; k++)
                        {
                            world.GetState(observers[o], handles[probeIndices[k]]);
                            queryStateCalls++;
                        }
                    }

                    for (int c = 0; c < probeCellX.Length; c++)
                    {
                        CellKey cell = new(BenchmarkHostProfile.Layer, probeCellX[c], probeCellZ[c]);
                        ReadCount read = world.ReadPublishedCell(cell, cellBuffer);
                        queryCellCalls++;
                        queryCellWritten += read.Written;
                    }

                    long allocatedAfter = GC.GetAllocatedBytesForCurrentThread();
                    long end = Stopwatch.GetTimestamp();
                    long durationTicks = end - start;

                    sample.DurationTicks = durationTicks;
                    sample.AllocatedBytes = allocatedAfter - allocatedBefore;
                    sample.TickStatusText = tickStatus.ToString();
                    sample.PublishedVersionBefore = versionBefore;
                    sample.PublishedVersionAfter = world.PublishedVersion;
                    sample.InputOperations = plan.Operations.Length;
                    sample.InputCreate = inputCreate;
                    sample.InputSetMotion = inputSetMotion;
                    sample.InputSetMotionGuaranteedLinear = inputSetMotionGuaranteedLinear;
                    sample.InputSetPosition = inputSetPosition;
                    sample.InputRemove = inputRemove;
                    sample.InputObserverRegister = inputObserverRegister;
                    sample.InputObserverUpdate = inputObserverUpdate;
                    sample.ActualWrites = actualWrites;
                    sample.OperationRejectCount = rejected;
                    sample.OperationStatusDigest = operationDigest;
                    sample.QueryVisibleCalls = queryVisibleCalls;
                    sample.QueryVisibleWritten = queryVisibleWritten;
                    sample.QueryPreloadCalls = queryPreloadCalls;
                    sample.QueryPreloadWritten = queryPreloadWritten;
                    sample.QueryStateCalls = queryStateCalls;
                    sample.QueryCellCalls = queryCellCalls;
                    sample.QueryCellWritten = queryCellWritten;
                    sample.CallbackBatches = accumulator.Batches;
                    sample.CallbackChanges = accumulator.Changes;
                    sample.CallbackChecksum = accumulator.Checksum;
                    totalCallbackBatches += accumulator.Batches;
                    totalCallbackChanges += accumulator.Changes;
                    sample.ProcessedDueDelta = world.ProcessedDueCount - processedDueBefore;
                    sample.RejectedDueDelta = world.RejectedDue - rejectedDueBefore;
                    totalExpectedDue += sample.ExpectedDue;
                    totalProcessedDue += sample.ProcessedDueDelta;
                    totalRejectedDue += sample.RejectedDueDelta;
                    sample.PoseOnlyDelta = world.PoseOnlySampleCount - poseOnlyBefore;
                    sample.RecheckSamplesDelta = inputSetPosition - sample.PoseOnlyDelta;
                    sample.IssuedCertificatesDelta = world.IssuedCertificateCount - issuedBefore;
                    sample.BoundaryPredictionsDelta = world.BoundaryPredictionCount - boundaryBefore;
                    sample.RecheckCountDelta = world.RecheckCount - recheckCountBefore;
                    sample.RebuildCountDelta = world.RebuildCount - rebuildBefore;
                    sample.ExpansionCountDelta = world.ExpansionCount - expansionBefore;
                    sample.TruncationCountDelta = world.TruncationCount - truncationBefore;
                    sample.RegistrationScalarDelta = world.RegistrationScalarCount - scalarBefore;
                    sample.BodyBuildDelta = world.BodyBuildCount - bodyBuildBefore;
                    sample.PrecisionEvaluationDelta = world.PrecisionEvaluationCount - precisionEvalBefore;
                    sample.PrecisionBodyBuildDelta = world.PrecisionBodyBuildCount - precisionBodyBefore;
                    sample.PrecisionDirtyWriteDelta = world.PrecisionBodyDirtyWriteCount - precisionDirtyBefore;
                    sample.LayerCoverageApplyDelta = world.LayerCoverageApplyCount - layerCoverageBefore;
                    sample.LargeObserverDiffDelta = world.LargeObserverDiffCount - largeObserverBefore;
                    sample.SubscriptionCellReadsDelta = world.Diagnostics.SubscriptionCellReads - subscriptionReadsBefore;
                    sample.DenseTailSwapDelta = world.Diagnostics.DenseTailSwapCount - denseTailBefore;
                    sample.PublishFailuresDelta = world.PublishFailures - publishFailuresBefore;
                    sample.ObserverSyncFailuresDelta = world.ObserverSyncFailures - observerSyncFailuresBefore;

                    if (world.ProviderKind != arm.RequestedProvider || world.ProviderId != arm.ExpectedProviderId)
                    {
                        providerPerFrameMismatch[f] = true;
                        if (!providerSwitched)
                        {
                            providerSwitched = true;
                            providerSwitchFrame = f;
                        }
                    }

                    ApplyExpectedOps(plan, expectedAlive, expectedX, expectedY, expectedZ, expectedShapes);
                    CaptureTruthAndDigests(
                        world,
                        fixture,
                        plan,
                        sample,
                        handles,
                        observers,
                        expectedAlive,
                        expectedX,
                        expectedY,
                        expectedZ,
                        expectedShapes,
                        visibleBuffer,
                        preloadBuffer,
                        cellBuffer,
                        probeIndices,
                        probeCellX,
                        probeCellZ);
                    if (sample.FirstDifference.Length == 0 && (world.NowTick != plan.Tick ||
                        rejected != 0 || actualWrites != plan.Operations.Length || sample.PublishFailuresDelta != 0 ||
                        sample.ObserverSyncFailuresDelta != 0 || world.AppointmentFailures != 0))
                    {
                        sample.FirstDifference = "f" + f + ".input-or-commit-failed";
                    }

                    if (sample.FirstDifference.Length == 0 && arm.PredictionEnabled && inputSetMotion > 0 &&
                        (inputSetMotionGuaranteedLinear != inputSetMotion || sample.BoundaryPredictionsDelta <= 0 ||
                            sample.IssuedCertificatesDelta <= 0 || sample.CertificatePresentCount <= 0 ||
                            sample.AppointmentPresentCount <= 0))
                    {
                        sample.FirstDifference = "f" + f + ".f1-missing-prediction";
                    }

                    if (sample.FirstDifference.Length > 0 && firstDifference.Length == 0)
                    {
                        firstDifference = sample.FirstDifference;
                    }

                    if (sample.ProcessedDueDelta != sample.ExpectedDue && sample.FirstDifference.Length == 0)
                    {
                        sample.FirstDifference = "f" + f + ".due.expected=" + sample.ExpectedDue + " actual=" + sample.ProcessedDueDelta;
                        if (firstDifference.Length == 0)
                        {
                            firstDifference = sample.FirstDifference;
                        }
                    }

                    if (providerPerFrameMismatch[f] && sample.FirstDifference.Length == 0)
                    {
                        sample.FirstDifference = "f" + f + ".provider.unexpected";
                        if (firstDifference.Length == 0)
                        {
                            firstDifference = sample.FirstDifference;
                        }
                    }
                }
            }
            finally
            {
                world.Changed -= accumulator.OnChanged;
            }
        }

        receipt.ActualProviderKind = initialProviderKind;
        receipt.ActualProviderId = initialProviderId;
        receipt.ProviderExpected = providerExpected;
        receipt.ProviderSwitched = providerSwitched;
        receipt.ProviderSwitchFrame = providerSwitchFrame;
        receipt.Frames = samples.Length;
        receipt.ExpectedDueTotal = totalExpectedDue;
        receipt.ProcessedDueTotal = totalProcessedDue;
        receipt.RejectedDueTotal = totalRejectedDue;
        receipt.CallbackBatches = totalCallbackBatches;
        receipt.CallbackChanges = totalCallbackChanges;
        if (!arm.PredictionEnabled && firstDifference.Length == 0)
        {
            string f0Error = BenchmarkF0EvidenceValidator.ValidateRun(false, samples);
            if (f0Error.Length > 0)
            {
                firstDifference = "f0." + f0Error;
            }
        }

        receipt.FirstDifference = firstDifference;
        receipt.ExitCode = firstDifference.Length == 0 && providerExpected && !providerSwitched ? 0 : 1;
        receipt.Status = receipt.ExitCode == 0 ? "Completed" : "Failed";

        StringBuilder framesHashBuilder = new();
        for (int i = 0; i < samples.Length; i++)
        {
            framesHashBuilder.Append(samples[i].FrameIndex).Append(':').Append(samples[i].Tick).Append(':')
                .Append(A22Canon.Hex(samples[i].FrameDigest)).Append('\n');
        }

        receipt.PredictionOptionAvailable = predictionOptionAvailable;
        receipt.AppliedPredictionEnabled = appliedPredictionEnabled;
        receipt.FramesHash = A22Canon.Sha256(framesHashBuilder.ToString());
        string tracePath = Path.Combine(runDirectory, receipt.TraceFile);
        WriteTrace(tracePath, samples);
        receipt.TraceSha256 = A22Canon.Sha256File(tracePath);
        string receiptPath = Path.Combine(runDirectory, "receipt.json");
        File.WriteAllText(receiptPath, receipt.ToJson() + "\n", new UTF8Encoding(false));
        WriteRunLog(Path.Combine(runDirectory, receipt.RunLogFile), receipt, samples, fixture, source, arm);
        return receipt;
    }

    private static void ApplyExpectedOps(
        BenchmarkFramePlan plan,
        bool[] alive,
        double[] x,
        double[] y,
        double[] z,
        ShapeConfig[] shapes)
    {
        for (int i = 0; i < plan.Operations.Length; i++)
        {
            BenchmarkScriptOp op = plan.Operations[i];
            if (op.Kind == ScriptOpKind.CreateEntity)
            {
                alive[op.Index] = true;
                x[op.Index] = op.Position.X;
                y[op.Index] = op.Position.Y;
                z[op.Index] = op.Position.Z;
                shapes[op.Index] = op.Shape;
            }
            else if (op.Kind == ScriptOpKind.SetPosition)
            {
                x[op.Index] = op.Position.X;
                y[op.Index] = op.Position.Y;
                z[op.Index] = op.Position.Z;
            }
            else if (op.Kind == ScriptOpKind.RemoveEntity)
            {
                alive[op.Index] = false;
            }
        }
    }

    private static void CaptureTruthAndDigests(
        PublicAoiWorld world,
        BenchmarkFixture fixture,
        BenchmarkFramePlan plan,
        FrameSample sample,
        EntityHandle[] handles,
        ObserverHandle[] observers,
        bool[] expectedAlive,
        double[] expectedX,
        double[] expectedY,
        double[] expectedZ,
        ShapeConfig[] expectedShapes,
        EntityHandle[] visibleBuffer,
        EntityHandle[] preloadBuffer,
        EntityHandle[] cellBuffer,
        int[] probeIndices,
        int[] probeCellX,
        int[] probeCellZ)
    {
        ulong entityDigest = A22Canon.FnvStart();
        ulong coverageDigest = A22Canon.FnvStart();
        long certificatePresent = 0;
        long appointmentPresent = 0;
        long positionMismatches = 0;
        long existenceMismatches = 0;
        long shapeMismatches = 0;
        string firstDiff = "";
        for (int i = 0; i < expectedAlive.Length; i++)
        {
            if (expectedAlive[i])
            {
                HostEntitySnapshot? snapshot = null;
                if (handles[i] != default(EntityHandle) && world.TryGetPublishedEntity(handles[i], out HostEntitySnapshot found))
                {
                    snapshot = found;
                }

                if (snapshot == null)
                {
                    existenceMismatches++;
                    if (firstDiff.Length == 0)
                    {
                        firstDiff = "f" + plan.FrameIndex + ".entity[" + i + "].missing";
                    }

                    entityDigest = A22Canon.FnvAdd(entityDigest, 0L);
                    continue;
                }

                bool positionOk = snapshot.X == expectedX[i] && snapshot.Y == expectedY[i] && snapshot.Z == expectedZ[i];
                bool shapeOk = ShapeEquals(snapshot.Shape, expectedShapes[i]);
                if (!positionOk)
                {
                    positionMismatches++;
                    if (firstDiff.Length == 0)
                    {
                        firstDiff = "f" + plan.FrameIndex + ".entity[" + i + "].position";
                    }
                }

                if (!shapeOk)
                {
                    shapeMismatches++;
                    if (firstDiff.Length == 0)
                    {
                        firstDiff = "f" + plan.FrameIndex + ".entity[" + i + "].shape";
                    }
                }

                entityDigest = A22Canon.FnvAdd(entityDigest, 1L);
                entityDigest = A22Canon.FnvAdd(entityDigest, snapshot.X);
                entityDigest = A22Canon.FnvAdd(entityDigest, snapshot.Y);
                entityDigest = A22Canon.FnvAdd(entityDigest, snapshot.Z);
                entityDigest = A22Canon.FnvAdd(entityDigest, (long)snapshot.Shape.Kind);
                entityDigest = A22Canon.FnvAdd(entityDigest, snapshot.Shape.Size.X);
                entityDigest = A22Canon.FnvAdd(entityDigest, snapshot.Shape.Size.Y);
                entityDigest = A22Canon.FnvAdd(entityDigest, snapshot.Shape.Size.Z);
                entityDigest = A22Canon.FnvAdd(entityDigest, snapshot.Shape.Radius);
                entityDigest = A22Canon.FnvAdd(entityDigest, snapshot.Shape.Height);
                entityDigest = A22Canon.FnvAdd(entityDigest, snapshot.PoseVersion);
                entityDigest = A22Canon.FnvAdd(entityDigest, snapshot.ShapeVersion);
                entityDigest = A22Canon.FnvAdd(entityDigest, snapshot.HasPlan);
                entityDigest = A22Canon.FnvAdd(entityDigest, snapshot.RegisteredCells.Length);
                ulong cellSum = 0;
                for (int c = 0; c < snapshot.RegisteredCells.Length; c++)
                {
                    CellKey cell = snapshot.RegisteredCells[c];
                    ulong cellHash = A22Canon.FnvStart();
                    cellHash = A22Canon.FnvAdd(cellHash, (long)cell.Layer);
                    cellHash = A22Canon.FnvAdd(cellHash, cell.X);
                    cellHash = A22Canon.FnvAdd(cellHash, cell.Z);
                    cellSum += cellHash;
                }

                coverageDigest = A22Canon.FnvAdd(coverageDigest, i);
                coverageDigest = A22Canon.FnvAdd(coverageDigest, snapshot.RegisteredCells.Length);
                coverageDigest = A22Canon.FnvAdd(coverageDigest, cellSum);
                if (world.TryGetCertificate(handles[i], out _))
                {
                    certificatePresent++;
                }

                if (world.TryGetAppointment(handles[i], out _))
                {
                    appointmentPresent++;
                }
            }
            else
            {
                bool leaked = handles[i] != default(EntityHandle) && world.TryGetPublishedEntity(handles[i], out _);
                if (leaked)
                {
                    existenceMismatches++;
                    if (firstDiff.Length == 0)
                    {
                        firstDiff = "f" + plan.FrameIndex + ".entity[" + i + "].leaked";
                    }
                }

                entityDigest = A22Canon.FnvAdd(entityDigest, 0L);
                coverageDigest = A22Canon.FnvAdd(coverageDigest, i);
                coverageDigest = A22Canon.FnvAdd(coverageDigest, 0L);
            }
        }

        ulong observerDigest = A22Canon.FnvStart();
        for (int o = 0; o < observers.Length; o++)
        {
            ObserverHandle observer = observers[o];
            if (observer == default(ObserverHandle))
            {
                observerDigest = A22Canon.FnvAdd(observerDigest, 0L);
                continue;
            }

            observerDigest = A22Canon.FnvAdd(observerDigest, 1L);
            observerDigest = A22Canon.FnvAdd(observerDigest, observer.Slot);
            observerDigest = A22Canon.FnvAdd(observerDigest, observer.Generation);
            ReadCount visible = world.GetVisible(observer, visibleBuffer);
            observerDigest = A22Canon.FnvAdd(observerDigest, (long)visible.Status);
            observerDigest = A22Canon.FnvAdd(observerDigest, visible.Written);
            if (visible.Written > 0)
            {
                Array.Sort(visibleBuffer, 0, visible.Written, HandleComparer.Instance);
                for (int h = 0; h < visible.Written; h++)
                {
                    observerDigest = A22Canon.FnvAdd(observerDigest, visibleBuffer[h].Slot);
                    observerDigest = A22Canon.FnvAdd(observerDigest, visibleBuffer[h].Generation);
                }
            }

            ReadCount preload = world.GetPreload(observer, preloadBuffer);
            observerDigest = A22Canon.FnvAdd(observerDigest, (long)preload.Status);
            observerDigest = A22Canon.FnvAdd(observerDigest, preload.Written);
            if (preload.Written > 0)
            {
                Array.Sort(preloadBuffer, 0, preload.Written, HandleComparer.Instance);
                for (int h = 0; h < preload.Written; h++)
                {
                    observerDigest = A22Canon.FnvAdd(observerDigest, preloadBuffer[h].Slot);
                    observerDigest = A22Canon.FnvAdd(observerDigest, preloadBuffer[h].Generation);
                }
            }

            for (int k = 0; k < probeIndices.Length; k++)
            {
                Zone zone = world.GetState(observer, handles[probeIndices[k]]);
                observerDigest = A22Canon.FnvAdd(observerDigest, (long)zone);
            }
        }

        for (int c = 0; c < probeCellX.Length; c++)
        {
            CellKey cell = new(BenchmarkHostProfile.Layer, probeCellX[c], probeCellZ[c]);
            ReadCount read = world.ReadPublishedCell(cell, cellBuffer);
            observerDigest = A22Canon.FnvAdd(observerDigest, (long)read.Status);
            observerDigest = A22Canon.FnvAdd(observerDigest, read.Written);
            if (read.Written > 0)
            {
                Array.Sort(cellBuffer, 0, read.Written, HandleComparer.Instance);
                for (int h = 0; h < read.Written; h++)
                {
                    observerDigest = A22Canon.FnvAdd(observerDigest, cellBuffer[h].Slot);
                    observerDigest = A22Canon.FnvAdd(observerDigest, cellBuffer[h].Generation);
                }
            }
        }

        sample.EntityDigest = entityDigest;
        sample.ObserverDigest = observerDigest;
        sample.CoverageDigest = coverageDigest;
        sample.CertificatePresentCount = certificatePresent;
        sample.AppointmentPresentCount = appointmentPresent;
        sample.ExpectedPositionMismatches = positionMismatches;
        sample.ExpectedExistenceMismatches = existenceMismatches;
        sample.ExpectedShapeMismatches = shapeMismatches;
        sample.FirstDifference = firstDiff;

        ulong frameDigest = A22Canon.FnvStart();
        frameDigest = A22Canon.FnvAdd(frameDigest, plan.Tick);
        frameDigest = A22Canon.FnvAdd(frameDigest, entityDigest);
        frameDigest = A22Canon.FnvAdd(frameDigest, observerDigest);
        frameDigest = A22Canon.FnvAdd(frameDigest, sample.OperationStatusDigest);
        frameDigest = A22Canon.FnvAdd(frameDigest, sample.CallbackChanges);
        frameDigest = A22Canon.FnvAdd(frameDigest, sample.CallbackChecksum);
        frameDigest = A22Canon.FnvAdd(frameDigest, sample.ProcessedDueDelta);
        frameDigest = A22Canon.FnvAdd(frameDigest, sample.ExpectedDue);
        frameDigest = A22Canon.FnvAdd(frameDigest, sample.CoverageDigest);
        sample.FrameDigest = frameDigest;
    }

    private static bool ShapeEquals(ShapeConfig left, ShapeConfig right)
    {
        return left.Kind == right.Kind &&
            left.LocalCenter == right.LocalCenter &&
            left.Size == right.Size &&
            left.Radius == right.Radius &&
            left.Height == right.Height;
    }

    private static void WriteTrace(string path, FrameSample[] samples)
    {
        StringBuilder builder = new();
        for (int i = 0; i < samples.Length; i++)
        {
            AppendFrame(builder, samples[i]);
            builder.Append('\n');
        }

        File.WriteAllText(path, builder.ToString(), new UTF8Encoding(false));
    }

    private static void AppendFrame(StringBuilder b, FrameSample s)
    {
        b.Append("{\"recordType\":\"frame\"");
        b.Append(",\"frameIndex\":").Append(s.FrameIndex);
        b.Append(",\"tick\":").Append(s.Tick);
        b.Append(",\"segment\":");
        A22Canon.AppendQuoted(b, s.Segment);
        b.Append(",\"durationTicks\":").Append(s.DurationTicks);
        b.Append(",\"allocatedBytes\":").Append(s.AllocatedBytes);
        b.Append(",\"tickStatus\":");
        A22Canon.AppendQuoted(b, s.TickStatusText);
        b.Append(",\"publishedVersionBefore\":").Append(s.PublishedVersionBefore);
        b.Append(",\"publishedVersionAfter\":").Append(s.PublishedVersionAfter);
        b.Append(",\"inputOperations\":").Append(s.InputOperations);
        b.Append(",\"inputCreate\":").Append(s.InputCreate);
        b.Append(",\"inputSetMotion\":").Append(s.InputSetMotion);
        b.Append(",\"inputSetMotionGuaranteedLinear\":").Append(s.InputSetMotionGuaranteedLinear);
        b.Append(",\"inputSetPosition\":").Append(s.InputSetPosition);
        b.Append(",\"inputRemove\":").Append(s.InputRemove);
        b.Append(",\"inputObserverRegister\":").Append(s.InputObserverRegister);
        b.Append(",\"inputObserverUpdate\":").Append(s.InputObserverUpdate);
        b.Append(",\"actualWrites\":").Append(s.ActualWrites);
        b.Append(",\"operationRejectCount\":").Append(s.OperationRejectCount);
        b.Append(",\"operationStatusDigest\":");
        A22Canon.AppendQuoted(b, A22Canon.Hex(s.OperationStatusDigest));
        b.Append(",\"queryVisibleCalls\":").Append(s.QueryVisibleCalls);
        b.Append(",\"queryVisibleWritten\":").Append(s.QueryVisibleWritten);
        b.Append(",\"queryPreloadCalls\":").Append(s.QueryPreloadCalls);
        b.Append(",\"queryPreloadWritten\":").Append(s.QueryPreloadWritten);
        b.Append(",\"queryStateCalls\":").Append(s.QueryStateCalls);
        b.Append(",\"queryCellCalls\":").Append(s.QueryCellCalls);
        b.Append(",\"queryCellWritten\":").Append(s.QueryCellWritten);
        b.Append(",\"callbackBatches\":").Append(s.CallbackBatches);
        b.Append(",\"callbackChanges\":").Append(s.CallbackChanges);
        b.Append(",\"callbackChecksum\":");
        A22Canon.AppendQuoted(b, A22Canon.Hex(s.CallbackChecksum));
        b.Append(",\"expectedDue\":").Append(s.ExpectedDue);
        b.Append(",\"processedDueDelta\":").Append(s.ProcessedDueDelta);
        b.Append(",\"rejectedDueDelta\":").Append(s.RejectedDueDelta);
        b.Append(",\"poseOnlyDelta\":").Append(s.PoseOnlyDelta);
        b.Append(",\"certificatePresentCount\":").Append(s.CertificatePresentCount);
        b.Append(",\"appointmentPresentCount\":").Append(s.AppointmentPresentCount);
        b.Append(",\"recheckSamplesDelta\":").Append(s.RecheckSamplesDelta);
        b.Append(",\"issuedCertificatesDelta\":").Append(s.IssuedCertificatesDelta);
        b.Append(",\"boundaryPredictionsDelta\":").Append(s.BoundaryPredictionsDelta);
        b.Append(",\"recheckCountDelta\":").Append(s.RecheckCountDelta);
        b.Append(",\"rebuildCountDelta\":").Append(s.RebuildCountDelta);
        b.Append(",\"expansionCountDelta\":").Append(s.ExpansionCountDelta);
        b.Append(",\"truncationCountDelta\":").Append(s.TruncationCountDelta);
        b.Append(",\"registrationScalarDelta\":").Append(s.RegistrationScalarDelta);
        b.Append(",\"bodyBuildDelta\":").Append(s.BodyBuildDelta);
        b.Append(",\"precisionEvaluationDelta\":").Append(s.PrecisionEvaluationDelta);
        b.Append(",\"precisionBodyBuildDelta\":").Append(s.PrecisionBodyBuildDelta);
        b.Append(",\"precisionDirtyWriteDelta\":").Append(s.PrecisionDirtyWriteDelta);
        b.Append(",\"layerCoverageApplyDelta\":").Append(s.LayerCoverageApplyDelta);
        b.Append(",\"largeObserverDiffDelta\":").Append(s.LargeObserverDiffDelta);
        b.Append(",\"subscriptionCellReadsDelta\":").Append(s.SubscriptionCellReadsDelta);
        b.Append(",\"denseTailSwapDelta\":").Append(s.DenseTailSwapDelta);
        b.Append(",\"publishFailuresDelta\":").Append(s.PublishFailuresDelta);
        b.Append(",\"observerSyncFailuresDelta\":").Append(s.ObserverSyncFailuresDelta);
        b.Append(",\"expectedPositionMismatches\":").Append(s.ExpectedPositionMismatches);
        b.Append(",\"expectedExistenceMismatches\":").Append(s.ExpectedExistenceMismatches);
        b.Append(",\"expectedShapeMismatches\":").Append(s.ExpectedShapeMismatches);
        b.Append(",\"entityDigest\":");
        A22Canon.AppendQuoted(b, A22Canon.Hex(s.EntityDigest));
        b.Append(",\"observerDigest\":");
        A22Canon.AppendQuoted(b, A22Canon.Hex(s.ObserverDigest));
        b.Append(",\"frameDigest\":");
        A22Canon.AppendQuoted(b, A22Canon.Hex(s.FrameDigest));
        b.Append(",\"coverageDigest\":");
        A22Canon.AppendQuoted(b, A22Canon.Hex(s.CoverageDigest));
        b.Append(",\"firstDifference\":");
        A22Canon.AppendQuoted(b, s.FirstDifference);
        b.Append('}');
    }

    private static void WriteRunLog(
        string path,
        RunReceipt receipt,
        FrameSample[] samples,
        BenchmarkFixture fixture,
        SourceTreeSnapshot source,
        BenchmarkArmSpec arm)
    {
        StringBuilder b = new();
        b.Append("A22 ").Append(RunnerVersion).Append('\n');
        b.Append("taskId=A22 feature=P01/29 scenario=").Append(receipt.ScenarioId).Append('\n');
        b.Append("arm=").Append(arm.Label).Append(" predictionEnabled=").Append(arm.PredictionEnabled)
            .Append(" requestedProvider=").Append(receipt.RequestedProvider)
            .Append(" actualProviderKind=").Append(receipt.ActualProviderKind)
            .Append(" actualProviderId=").Append(receipt.ActualProviderId).Append('\n');
        b.Append("fixtureHash=").Append(receipt.FixtureHash).Append(" scriptSha256=").Append(receipt.ScriptSha256).Append('\n');
        b.Append("sourceTreeSha256=").Append(source.Sha256).Append(" sourceFileCount=").Append(source.FileCount).Append('\n');
        b.Append("entityCount=").Append(fixture.EntityCount).Append(" deathBirthCount=").Append(fixture.Spec.DeathBirthCount)
            .Append(" localSmoke=").Append(receipt.LocalSmoke).Append(" p01Eligible=").Append(receipt.P01Eligible).Append('\n');
        b.Append("seed=").Append(receipt.Seed).Append(" round=").Append(receipt.Round).Append(" warmup=").Append(receipt.Warmup)
            .Append(" stopwatchFrequency=").Append(receipt.StopwatchFrequency).Append('\n');
        b.Append("os=").Append(receipt.Machine.Os).Append(" arch=").Append(receipt.Machine.Architecture)
            .Append(" runtime=").Append(receipt.Machine.Runtime).Append(" processors=").Append(receipt.Machine.Processors).Append('\n');
        for (int i = 0; i < samples.Length; i++)
        {
            FrameSample s = samples[i];
            double ms = s.DurationTicks * 1000.0 / receipt.StopwatchFrequency;
            b.Append("frame=").Append(s.FrameIndex).Append(" tick=").Append(s.Tick).Append(" segment=").Append(s.Segment)
                .Append(" durationTicks=").Append(s.DurationTicks).Append(" durationMs=").Append(A22Canon.D(ms))
                .Append(" allocatedBytes=").Append(s.AllocatedBytes).Append(" expectedDue=").Append(s.ExpectedDue)
                .Append(" processedDueDelta=").Append(s.ProcessedDueDelta).Append(" callbacks=").Append(s.CallbackBatches)
                .Append(" callbackChanges=").Append(s.CallbackChanges)
                .Append(" frameDigest=").Append(A22Canon.Hex(s.FrameDigest)).Append('\n');
            if (s.FirstDifference.Length > 0)
            {
                b.Append("frameFirstDifference=").Append(s.FirstDifference).Append('\n');
            }
        }

        b.Append("framesHash=").Append(receipt.FramesHash).Append('\n');
        b.Append("traceSha256=").Append(receipt.TraceSha256).Append('\n');
        b.Append("exitCode=").Append(receipt.ExitCode).Append(" firstDifference=").Append(receipt.FirstDifference).Append('\n');
        File.WriteAllText(path, b.ToString(), new UTF8Encoding(false));
    }

    /// <summary>稳定实体句柄排序比较器：按槽位再按世代升序，用于观察者批读集合的无序摘要规范化。</summary>
    private sealed class HandleComparer : IComparer<EntityHandle>
    {
        public static readonly HandleComparer Instance = new();

        public int Compare(EntityHandle left, EntityHandle right)
        {
            int compare = left.Slot.CompareTo(right.Slot);
            return compare != 0 ? compare : left.Generation.CompareTo(right.Generation);
        }
    }

    /// <summary>逐帧回调累加器：最小化统计批次数/变化数并使用与顺序无关的校验和，避免在回调内分配。</summary>
    private sealed class CallbackAccumulator
    {
        public long Batches;
        public long Changes;
        public ulong Checksum;

        public void Reset()
        {
            Batches = 0;
            Changes = 0;
            Checksum = 0;
        }

        public void OnChanged(ObserverHandle observer, long version, ReadOnlySpan<ZoneChange> changes)
        {
            Batches++;
            Changes += changes.Length;
            ulong sum = Checksum;
            for (int i = 0; i < changes.Length; i++)
            {
                ZoneChange change = changes[i];
                ulong part = A22Canon.FnvStart();
                part = A22Canon.FnvAdd(part, observer.Slot);
                part = A22Canon.FnvAdd(part, observer.Generation);
                part = A22Canon.FnvAdd(part, version);
                part = A22Canon.FnvAdd(part, change.Entity.Slot);
                part = A22Canon.FnvAdd(part, change.Entity.Generation);
                part = A22Canon.FnvAdd(part, (long)change.Old);
                part = A22Canon.FnvAdd(part, (long)change.New);
                sum += part;
            }

            Checksum = sum;
        }
    }
}

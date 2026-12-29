using System;
using System.Collections.Generic;
using WorldSpatial.V1.Contracts;
using WorldSpatial.V1.Deadline;
using WorldSpatial.V1.Deadline.EntityDue;
using WorldSpatial.V1.Integration.Deadline;
using WorldSpatial.V1.Integration.PublicFacade;
using WorldSpatial.V1.Membership.LayerRouter;
using WorldSpatial.V1.Ports;
using WorldSpatial.V1.Prediction.Safety;
using WorldSpatial.V1.Precision;
using WorldSpatial.V1.StaticIndex;

namespace A24SelfTest;

/// <summary>A24 作者自测：真实公共外观两 provider 正控（E01–E07/API01–07）与测试侧可撤故障负控；非独立验收。</summary>
internal static partial class Program
{
    private static int checks;
    private static int nextWorldId = 240;
    private static readonly List<string> assertionLog = new();
    private static bool printAssertions;

    private static FaultWorld NewWorld(DeadlineProviderKind provider, DeadlineHostOptions options, string fault)
    {
        WorldSession owner = new WorldSession(nextWorldId, 1);
        nextWorldId++;
        return new FaultWorld(new PublicAoiWorld(owner, DeadlineProviderKind.FishMMO, options), fault);
    }

    private static DeadlineHostOptions DefaultOptions()
    {
        return new DeadlineHostOptions
        {
            Capacity = 64,
            CellWidth = 8,
            SafetyMargin = 0.25,
            TicksPerSecond = 1000,
            PredictionLimitTicks = 200,
            VisibleTicks = 200,
            PreloadTicks = 300,
            ExternalTicks = 500
        };
    }

    private static DeadlineHostOptions LayerOptions(int fineLimit, int coarseLimit, int ratio)
    {
        return new DeadlineHostOptions
        {
            Capacity = 64,
            CellWidth = 8,
            SafetyMargin = 0.25,
            TicksPerSecond = 1000,
            PredictionLimitTicks = 200,
            VisibleTicks = 200,
            PreloadTicks = 300,
            ExternalTicks = 500,
            FineCellLimit = fineLimit,
            CoarseCellLimit = coarseLimit,
            CoarseRatio = ratio
        };
    }

    private static ShapeConfig Box(double size)
    {
        return new ShapeConfig(ShapeKind.Box, default, new Position(size, size, size), 0, 0);
    }

    private static ShapeConfig OffsetBox(double localX, double localY, double localZ, double sizeX, double sizeY, double sizeZ)
    {
        return new ShapeConfig(ShapeKind.Box, new Position(localX, localY, localZ), new Position(sizeX, sizeY, sizeZ), 0, 0);
    }

    private static ShapeConfig Sphere(double radius)
    {
        return new ShapeConfig(ShapeKind.Sphere, default, default, radius, 0);
    }

    private static MotionPlan Plan(double vx, double vz, long validUntil, long revision)
    {
        return new MotionPlan(new Position(vx, 0, vz), validUntil, revision, MotionTrust.GuaranteedLinear);
    }

    private static ViewRect Rect(int x, int z, double width = 8.0)
    {
        return new ViewRect(x * width, z * width, (x + 1) * width - 0.001, (z + 1) * width - 0.001);
    }

    private static ViewSpec View(int x, int z)
    {
        return new ViewSpec(Rect(x, z), Rect(x, z + 50));
    }

    private static ViewSpec ViewWithPreload(int x, int z, int preloadX, int preloadZ)
    {
        return new ViewSpec(Rect(x, z), Rect(preloadX, preloadZ));
    }

    private static BakedCell BC(int x, int z)
    {
        return new BakedCell(x, z);
    }

    private static CellKey Key(IndexLayer layer, int x, int z)
    {
        return new CellKey(layer, x, z);
    }

    private static HashSet<CellKey> CellSet(params CellKey[] cells)
    {
        return new HashSet<CellKey>(cells);
    }

    private static void Ok(bool condition, string label)
    {
        checks++;
        assertionLog.Add(label);
        if (!condition)
        {
            throw new InvalidOperationException("A24 self-test failed: " + label);
        }
    }

    private static void ExpectThrows<T>(Action action, string label) where T : Exception
    {
        try
        {
            action();
        }
        catch (T)
        {
            checks++;
            assertionLog.Add(label);
            return;
        }
        catch (Exception exception)
        {
            throw new InvalidOperationException("A24 self-test failed: " + label + " wrong exception " + exception.GetType().Name);
        }
        throw new InvalidOperationException("A24 self-test failed: " + label + " no exception thrown");
    }

    private static void Near(double actual, double expected, string label)
    {
        if (double.IsNaN(actual) || Math.Abs(actual - expected) > 1e-9)
        {
            throw new InvalidOperationException("A24 self-test failed: " + label + " expected " + expected + " actual " + actual);
        }
        checks++;
    }

    private static List<EntityHandle> ReadCell(FaultWorld world, CellKey cell, out ReadCount count)
    {
        EntityHandle[] buffer = new EntityHandle[16];
        count = world.ReadPublishedCell(cell, buffer);
        if (count.Status == ReadStatus.InsufficientCapacity)
        {
            buffer = new EntityHandle[count.Required];
            count = world.ReadPublishedCell(cell, buffer);
        }
        List<EntityHandle> result = new();
        for (int i = 0; i < count.Written; i++)
        {
            result.Add(buffer[i]);
        }
        return result;
    }

    private static bool ContainsHandle(List<EntityHandle> handles, EntityHandle handle)
    {
        for (int i = 0; i < handles.Count; i++)
        {
            if (handles[i] == handle)
            {
                return true;
            }
        }
        return false;
    }

    private static bool SameHandleSet(List<EntityHandle> handles, params EntityHandle[] expected)
    {
        if (handles.Count != expected.Length)
        {
            return false;
        }
        for (int i = 0; i < expected.Length; i++)
        {
            if (!ContainsHandle(handles, expected[i]))
            {
                return false;
            }
        }
        return true;
    }

    /// <summary>自测回调记录：观察者、发布版本与当次净变化的独立副本。</summary>
    private sealed class CallbackRecord
    {
        public CallbackRecord(ObserverHandle observer, long version, ZoneChange[] changes)
        {
            Observer = observer;
            Version = version;
            Changes = changes;
        }

        public ObserverHandle Observer { get; }
        public long Version { get; }
        public ZoneChange[] Changes { get; }
    }

    private static int CountRecords(List<CallbackRecord> records, ObserverHandle observer, long version)
    {
        int count = 0;
        for (int i = 0; i < records.Count; i++)
        {
            if (records[i].Observer == observer && records[i].Version == version)
            {
                count++;
            }
        }
        return count;
    }

    private static CallbackRecord FindRecord(List<CallbackRecord> records, int startIndex, ObserverHandle observer, long version)
    {
        for (int i = startIndex; i < records.Count; i++)
        {
            if (records[i].Observer == observer && records[i].Version == version)
            {
                return records[i];
            }
        }
        return null;
    }

    private static DeadlineHostOptions StrictOptions(long visibleTicks, long preloadTicks, long externalTicks)
    {
        return new DeadlineHostOptions
        {
            Capacity = 64,
            CellWidth = 8,
            SafetyMargin = 0.25,
            TicksPerSecond = 1000,
            PredictionLimitTicks = 200,
            VisibleTicks = visibleTicks,
            PreloadTicks = preloadTicks,
            ExternalTicks = externalTicks
        };
    }

    private static DeadlineHostOptions ClosedOptions()
    {
        return new DeadlineHostOptions
        {
            Capacity = 64,
            CellWidth = 8,
            SafetyMargin = 0,
            TicksPerSecond = 1000,
            PredictionLimitTicks = 200,
            VisibleTicks = 200,
            PreloadTicks = 300,
            ExternalTicks = 500
        };
    }

    private static bool ContainsKey(CellKey[] cells, CellKey key)
    {
        for (int i = 0; i < cells.Length; i++)
        {
            if (cells[i] == key)
            {
                return true;
            }
        }
        return false;
    }

    /// <summary>分别运行每个公共能力的真实双后端断言；单组失败不妨碍运行其他组。</summary>
    private static void RunGroup(string group, DeadlineProviderKind provider)
    {
        switch (group)
        {
#if AOI_INTEREST_R2
            case "point-index":
                PointIndexScenario(provider);
                PointBandScenario(provider);
                PointShapeScenario(provider);
                PointGridWidthScenario(provider);
                return;
#endif
            case "failure-boundary":
                FailureBoundaryScenario(provider, "none");
                return;
            case "due-order":
                SameTickInputBeforeDueScenario(provider);
                return;
            case "static":
                StaticScenario(provider, "none");
                return;
            case "identity":
                IdentityScenario(provider, "none");
                return;
            case "pose":
                PosePlanScenario(provider, "none");
                return;
            case "observer":
                ObserverScenario(provider, "none");
                return;
            case "query":
                QueryScenario(provider, "none");
                return;
            case "notify":
                NotifyScenario(provider, "none");
                return;
            case "callback-layer":
                CallbackLayerGuardScenario(provider, "none");
                return;
            case "callback-fallback":
                CallbackFallbackAndDisposeScenario(provider, "none");
                return;
            case "callback-create":
                StagedCreateCallbacksScenario(provider, "none");
                return;
            case "tick":
                TickProviderScenario(provider, "none");
                return;
            case "layer":
                LargeLayerScenario(provider, "none");
                return;
            case "precision":
                PrecisionScenario(provider, "none");
                return;
            default:
                throw new ArgumentException("unknown group: " + group);
        }
    }

    private static void RunProvider(DeadlineProviderKind provider)
    {
        int before = checks;
        FailureBoundaryScenario(provider, "none");
        SameTickInputBeforeDueScenario(provider);
        StaticScenario(provider, "none");
        IdentityScenario(provider, "none");
        PosePlanScenario(provider, "none");
        ObserverScenario(provider, "none");
        QueryScenario(provider, "none");
        NotifyScenario(provider, "none");
        CallbackLayerGuardScenario(provider, "none");
        CallbackFallbackAndDisposeScenario(provider, "none");
        StagedCreateCallbacksScenario(provider, "none");
        TickProviderScenario(provider, "none");
        LargeLayerScenario(provider, "none");
        PrecisionScenario(provider, "none");
        Console.WriteLine("A24 provider " + DeadlineProviders.GetProviderId(provider) + " PASS checks=" + (checks - before));
    }

    private static bool IsKnownFault(string fault)
    {
        switch (fault)
        {
            case "lookup-empty":
            case "lookup-stale":
            case "old-generation-alias":
            case "bucket-bypass":
            case "static-dynamic":
            case "bulk-truncate":
            case "early-notify":
            case "duplicate-notify":
            case "borrow-tamper":
            case "reentrant-pollute":
            case "reentrant-nested-tick":
            case "reentrant-abort-drop":
            case "callback-layer-immediate":
            case "wrong-fish":
            case "silent-fallback":
            case "precision-layer-mismatch":
                return true;
            default:
                return false;
        }
    }

    private static bool IsKnownGroup(string group)
    {
        switch (group)
        {
#if AOI_INTEREST_R2
            case "point-index":
#endif
            case "failure-boundary":
            case "due-order":
            case "static":
            case "identity":
            case "pose":
            case "observer":
            case "query":
            case "notify":
            case "callback-layer":
            case "callback-fallback":
            case "callback-create":
            case "tick":
            case "layer":
            case "precision":
                return true;
            default:
                return false;
        }
    }

    private static int RejectUsage(string message)
    {
        Console.Error.WriteLine("A24 invalid arguments: " + message);
        return 2;
    }

    private static int Main(string[] args)
    {
        string fault = "none";
        string group = null;
        bool faultSpecified = false;
        for (int i = 0; i < args.Length; i++)
        {
            string argument = args[i];
            if (argument == "--assertions")
            {
                if (printAssertions)
                {
                    return RejectUsage("duplicate --assertions");
                }
                printAssertions = true;
            }
            else if (argument == "--group")
            {
                if (group != null || i + 1 >= args.Length)
                {
                    return RejectUsage("--group requires one value");
                }
                group = args[++i];
                if (!IsKnownGroup(group))
                {
                    return RejectUsage("unknown group: " + group);
                }
            }
            else if ((argument == "none" || IsKnownFault(argument)) && !faultSpecified)
            {
                fault = argument;
                faultSpecified = true;
            }
            else
            {
                return RejectUsage("unexpected argument: " + argument);
            }
        }
        if (fault != "none" && group != null)
        {
            return RejectUsage("fault cannot be combined with --group");
        }
        if (fault == "none")
        {
            try
            {
                if (group == null)
                {
                    RunProvider(DeadlineProviderKind.FishMMO);
                }
                else
                {
                    RunGroup(group, DeadlineProviderKind.FishMMO);
                }
                if (printAssertions)
                {
                    for (int i = 0; i < assertionLog.Count; i++)
                    {
                        Console.WriteLine("ASSERT " + (i + 1) + " " + assertionLog[i]);
                    }
                }
                Console.WriteLine("A24 developer self-test PASS: " + checks + " assertions; providers=1; group=" + (group ?? "all"));
                return 0;
            }
            catch (Exception exception)
            {
                Console.Error.WriteLine(exception.Message);
                return 1;
            }
        }
        DeadlineProviderKind negativeProvider = DeadlineProviderKind.FishMMO;
        string expected = ExpectedLabel(fault);
        try
        {
            RunFaultScenario(fault, negativeProvider);
            Console.WriteLine("A24 NEGATIVE " + fault + " NOT HIT (no assertion failed)");
            return 0;
        }
        catch (Exception exception)
        {
            bool hit = exception.Message.StartsWith("A24 self-test failed: " + expected, StringComparison.Ordinal);
            Console.WriteLine("A24 NEGATIVE " + fault + " " + (hit ? "HIT " : "MISMATCH ") + exception.Message);
            Console.Error.WriteLine(exception.Message);
            return hit ? 1 : 2;
        }
    }

    private static void RunFaultScenario(string fault, DeadlineProviderKind provider)
    {
        switch (fault)
        {
            case "lookup-empty":
            case "lookup-stale":
            case "old-generation-alias":
            case "bucket-bypass":
                IdentityScenario(provider, fault);
                return;
            case "static-dynamic":
                StaticScenario(provider, fault);
                return;
            case "bulk-truncate":
                QueryScenario(provider, fault);
                return;
            case "early-notify":
            case "duplicate-notify":
            case "borrow-tamper":
            case "reentrant-pollute":
            case "reentrant-nested-tick":
            case "reentrant-abort-drop":
                NotifyScenario(provider, fault);
                return;
            case "callback-layer-immediate":
                CallbackLayerGuardScenario(provider, fault);
                return;
            case "wrong-fish":
            case "silent-fallback":
                TickProviderScenario(provider, fault);
                return;
            case "precision-layer-mismatch":
                PrecisionScenario(provider, fault);
                return;
            default:
                throw new InvalidOperationException("unknown fault: " + fault);
        }
    }

    private static string ExpectedLabel(string fault)
    {
        switch (fault)
        {
            case "lookup-empty":
                return "identity.lookupAfterCreate";
            case "lookup-stale":
                return "identity.respawnLookupNewGeneration";
            case "old-generation-alias":
                return "identity.oldGenerationNotFound";
            case "bucket-bypass":
                return "identity.tailSwapMovePublished";
            case "static-dynamic":
                return "static.importCounts";
            case "bulk-truncate":
                return "query.visibleInsufficientAtomic";
            case "early-notify":
                return "notify.callbackSameCommittedVersion";
            case "duplicate-notify":
                return "notify.singleCallback";
            case "borrow-tamper":
                return "notify.singleNetChangeDelivered";
            case "reentrant-pollute":
                return "notify.duringCallbackOldState";
            case "reentrant-nested-tick":
                return "notify.nestedTickReentrant";
            case "reentrant-abort-drop":
                return "notify.abortedQueuedNotApplied";
            case "precision-layer-mismatch":
                return "precision.layerAlignedInsideNoBody";
            case "callback-layer-immediate":
                return "notify.layerCallbackDeferredRoute";
            case "wrong-fish":
            case "silent-fallback":
                return "tick.providerKindExplicit";
            default:
                throw new InvalidOperationException("unknown fault: " + fault);
        }
    }
}

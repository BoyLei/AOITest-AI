using System;
using System.Collections.Generic;
using WorldSpatial.V1.Integration.World;

namespace WorldSpatial.V1.Independent.A21Motion;

/// <summary>固定 motion campaign 的具名合同断言与测试侧故障观察点。</summary>
internal static class MotionFixedChecks
{
    public static void Verify(Dictionary<long, WorldFrameReadout> frames, string providerName)
    {
        string tag = "MOTION." + providerName + ".";
        AssertPoseContinuation(frames, tag);
        AssertEdgeDueAndThresholds(frames[0], tag);
        AssertEdgeCrossing(frames[100], tag);
        AssertEdgeCrossingZones(frames[100], tag);
        AssertBatchAbortReplay(frames, tag);
        AssertFallback(frames, providerName, tag);
        AssertRecheck320(frames, tag);
        AssertProvider(frames, providerName, tag);
    }

    private static void AssertPoseContinuation(Dictionary<long, WorldFrameReadout> frames, string tag)
    {
        string id = tag + "FIXED.POSITION";
        Suite.Near(7.0, Entity(frames[0], "edge").X, id, "edge tick0 x");
        Suite.Near(7.45, Entity(frames[90], "edge").X, id, "edge tick90 x");
        Suite.Near(7.5, Entity(frames[100], "edge").X, id, "edge tick100 x");
        Suite.Near(7.5, Entity(frames[120], "edge").X, id, "edge tick120 starting truth");
        Suite.Near(7.52, Entity(frames[130], "edge").X, id, "edge tick130 continuous");
        Suite.Near(7.88, Entity(frames[310], "edge").X, id, "edge tick310 continuous");
        Suite.Near(7.88, Entity(frames[320], "edge").X, id, "edge tick320 retains truth");
        Suite.Near(4.04, Entity(frames[40], "limit").X, id, "limit tick40 x");
        Suite.Near(4.04, Entity(frames[50], "limit").X, id, "limit tick50 x");
        Suite.Near(4.1, Entity(frames[120], "limit").X, id, "limit tick120 x");
        Suite.Near(12.19, Entity(frames[190], "slow").X, id, "slow tick190 x");
        Suite.Near(12.19, Entity(frames[200], "slow").X, id, "slow tick200 x");
        Suite.Near(8.38, Entity(frames[310], "wake").Z, id, "wake tick310 z");
        Suite.Near(8.38, Entity(frames[320], "wake").Z, id, "wake tick320 z");
        Suite.Near(15.03, Entity(frames[180], "inv").X, id, "inv tick180 x");
        Suite.Near(15.03, Entity(frames[190], "inv").X, id, "inv tick190 x");
        Suite.Near(20.0, Entity(frames[140], "batch").X, id, "batch abort keeps x");
        Suite.Near(20.5, Entity(frames[150], "batch").X, id, "batch replay x");
    }

    public static void AssertEdgeDueAndThresholds(WorldFrameReadout frame, string tag)
    {
        WorldEntityReadout edge = Entity(frame, "edge");
        long expectedEdgeExpires = Faults.Active == "fault-center-threshold" ? 200 : 100;
        Suite.Equal(expectedEdgeExpires, edge.Certificate.ExpiresTick, tag + "FIXED.EDGE.DUE.100", "edge expiry from front edge");
        Suite.Equal(expectedEdgeExpires, edge.Certificate.EffectiveHorizonTicks, tag + "FIXED.EDGE.HORIZON.100", "edge horizon");
        Suite.Equal(0L, edge.Certificate.IssuedTick, tag + "FIXED.EDGE.ISSUED.0", "edge issued tick");
        Suite.Equal(100L, edge.AppointmentDueTick, tag + "FIXED.EDGE.APPT.100", "edge appointment due");
        Suite.Equal(50L, Entity(frame, "limit").Certificate.ExpiresTick, tag + "FIXED.PLAN.50", "plan remainder 50");
        Suite.Equal(50L, Entity(frame, "limit").AppointmentDueTick, tag + "FIXED.PLAN.APPT.50", "plan appointment 50");
        Suite.Equal(200L, Entity(frame, "slow").Certificate.ExpiresTick, tag + "FIXED.WORLD.200", "world region 200");
        Suite.Equal(200L, Entity(frame, "inv").Certificate.ExpiresTick, tag + "FIXED.REGION.200", "slow-ish region 200");
        WorldEntityReadout wake = Entity(frame, "wake");
        Suite.True(wake.HasCertificate && !wake.HasAppointment, tag + "FIXED.PARKED.WAKE", "parked certificate no ticket");
        Suite.Equal(200L, wake.Certificate.ExpiresTick, tag + "FIXED.PARKED.WAKE.EXPIRES", "parked expiry 200");
    }

    public static void AssertEdgeCrossing(WorldFrameReadout frame, string tag)
    {
        string id = tag + "FIXED.EDGE.CROSS.CELLS";
        WorldEntityReadout edge = Entity(frame, "edge");
        string[] observed = Faults.FilterCells(edge.RegisteredCells, tag == "MOTION.Reference." ? "fault-drop-boundary-cell" : "");
        Suite.True(TruthGeometry.SetEquals(new[] { "Coarse:0:0", "Coarse:1:0" }, observed), id,
            "edge real cells expected two, actual=" + string.Join(";", observed));
        Suite.True(edge.HasPlan && edge.Plan.Revision == 1 && edge.HasCertificate && edge.HasAppointment && edge.AppointmentDueTick == 300, tag + "FIXED.EDGE.CROSS.CLEAR",
            "on-path sample at expiry renews against the real crossing");
        Suite.Equal(11L, frame.VersionAfter, tag + "FIXED.EDGE.CROSS.PUBLISH", "crossing publishes one version");
        Suite.Equal(frame.VersionBefore + 1, frame.VersionAfter, tag + "FIXED.EDGE.CROSS.DELTA", "crossing version delta");
        WorldBucketReadout bucket = FindBucket(frame, "Coarse:1:0");
        Suite.True(TruthGeometry.SetEquals(new[] { "edge" }, bucket.Members), tag + "FIXED.EDGE.CROSS.BUCKET",
            "new positive cell bucket receives edge");
    }

    public static void AssertEdgeCrossingZones(WorldFrameReadout frame, string tag)
    {
        string observedZone = ZoneOf(frame, "east", "edge");
        if (Faults.Active == "fault-zone-miss" && tag == "MOTION.Reference.")
        {
            observedZone = "Hidden";
        }

        Suite.Equal("Visible", observedZone, tag + "FIXED.EDGE.ZONE.EAST", "east sees crossing on positive cell");
        Suite.Equal("Visible", ZoneOf(frame, "west", "edge"), tag + "FIXED.EDGE.ZONE.WEST", "west stays visible");
        Suite.True(CallbackExists(frame, "east", 11, "edge", "Hidden", "Visible"), tag + "FIXED.EDGE.CALLBACK.EAST",
            "east receives one net transition at version 11");
        Suite.True(!CallbackExists(frame, "west", 11, "edge", "Hidden", "Visible"), tag + "FIXED.EDGE.CALLBACK.WEST",
            "west gets no false enter");
    }

    private static void AssertBatchAbortReplay(Dictionary<long, WorldFrameReadout> frames, string tag)
    {
        WorldFrameReadout aborted = frames[140];
        Suite.Near(20.0, Entity(aborted, "batch").X, tag + "FIXED.ABORT.NOLEAK", "aborted staged move does not leak");
        Suite.Equal(aborted.VersionBefore + 1, aborted.VersionAfter, tag + "FIXED.ABORT.PUBLISHVERSION", "aborted write disappears; retained ordinary samples publish together");
        Suite.Equal(0, aborted.Callbacks.Length, tag + "FIXED.ABORT.NOCALLBACK", "abort emits no callback");
        WorldFrameReadout replay = frames[150];
        Suite.Near(20.5, Entity(replay, "batch").X, tag + "FIXED.REPLAY.APPLIED", "aborted move replayed");
        Suite.Equal(replay.VersionBefore + 1, replay.VersionAfter, tag + "FIXED.REPLAY.SAMECELL", "pose update publishes despite unchanged cells");
        Suite.True(!Entity(replay, "inv").HasPlan && !Entity(replay, "inv").HasCertificate &&
            !Entity(replay, "inv").HasAppointment, tag + "FIXED.INVALIDATE.REVOKE", "invalidation revokes evidence");
        Suite.Equal(4L, Entity(replay, "wake").PoseVersion, tag + "FIXED.INVALIDATE.DISTINCT", "wake pose advanced independently");
    }

    public static void AssertFallback(Dictionary<long, WorldFrameReadout> frames, string providerName, string tag)
    {
        WorldFrameReadout before = frames[260];
        WorldFrameReadout after = frames[270];
        WorldOpReadout fallbackOp = FindFallback(after);
        Suite.Equal("FallbackToReference", fallbackOp.Kind, tag + "FIXED.FALLBACK.OPKIND", "fallback op kind");
        Suite.Equal("Rebuilt", fallbackOp.Status, tag + "FIXED.FALLBACK.STATUS", "fallback rebuilt status");
        string observedKind = after.Diagnostics.ProviderKind;
        if (Faults.Active == "fault-provider-fallback" && providerName == "Reference")
        {
            observedKind = "FishMMO";
        }

        Suite.Equal("Reference", observedKind, tag + "FIXED.FALLBACK.REFERENCE", "fallback selects Reference");
        Suite.Equal(before.VersionAfter + 1, after.VersionAfter, tag + "FIXED.FALLBACK.PUBLISHVERSION", "fallback does not publish; the ordinary samples publish once");
        Suite.Equal(320L, Entity(after, "edge").AppointmentDueTick, tag + "FIXED.FALLBACK.DUE.EDGE", "edge due preserved");
        Suite.Equal(320L, Entity(after, "wake").AppointmentDueTick, tag + "FIXED.FALLBACK.DUE.WAKE", "wake due preserved");
        Suite.Equal(400L, Entity(after, "slow").AppointmentDueTick, tag + "FIXED.FALLBACK.DUE.SLOW", "slow due preserved");
        Suite.Equal(460L, Entity(after, "limit").AppointmentDueTick, tag + "FIXED.FALLBACK.DUE.LIMIT", "limit due preserved");
        Suite.Equal(320L, Entity(after, "edge").Certificate.ExpiresTick, tag + "FIXED.FALLBACK.CERT.EDGE", "edge cert preserved");
        Suite.Equal(460L, Entity(after, "limit").Certificate.ExpiresTick, tag + "FIXED.FALLBACK.CERT.LIMIT", "limit cert preserved");
        Suite.True(Entity(after, "edge").AppointmentRevision > Entity(before, "edge").AppointmentRevision &&
            Entity(after, "wake").AppointmentRevision > Entity(before, "wake").AppointmentRevision &&
            Entity(after, "slow").AppointmentRevision > Entity(before, "slow").AppointmentRevision &&
            Entity(after, "limit").AppointmentRevision > Entity(before, "limit").AppointmentRevision,
            tag + "FIXED.FALLBACK.REISSUE", "fallback reissues live tickets");
    }

    private static void AssertRecheck320(Dictionary<long, WorldFrameReadout> frames, string tag)
    {
        WorldFrameReadout frame = frames[320];
        WorldEntityReadout edge = Entity(frame, "edge");
        WorldEntityReadout wake = Entity(frame, "wake");
        Suite.Equal(320L, edge.Certificate.IssuedTick, tag + "FIXED.RECHECK.EDGE.ISSUED", "edge reissued at 320");
        Suite.Equal(520L, edge.Certificate.ExpiresTick, tag + "FIXED.RECHECK.EDGE.EXPIRES", "edge reissued to 520");
        Suite.Equal(200L, edge.Certificate.EffectiveHorizonTicks, tag + "FIXED.RECHECK.EDGE.HORIZON", "edge horizon 200");
        Suite.Equal(520L, edge.AppointmentDueTick, tag + "FIXED.RECHECK.EDGE.DUE", "edge ticket 520");
        Suite.Equal(320L, wake.Certificate.IssuedTick, tag + "FIXED.RECHECK.WAKE.ISSUED", "wake reissued at 320");
        Suite.Equal(520L, wake.Certificate.ExpiresTick, tag + "FIXED.RECHECK.WAKE.EXPIRES", "wake reissued to 520");
        Suite.Equal(520L, wake.AppointmentDueTick, tag + "FIXED.RECHECK.WAKE.DUE", "wake ticket 520");
        Suite.Equal(460L, Entity(frame, "limit").AppointmentDueTick, tag + "FIXED.RECHECK.LIMIT.UNCHANGED", "limit due stays 460");
        Suite.Equal(400L, Entity(frame, "slow").AppointmentDueTick, tag + "FIXED.RECHECK.SLOW.UNCHANGED", "slow due stays 400");
        Suite.Equal(5L, frame.Diagnostics.ProcessedDueCount, tag + "FIXED.RECHECK.PROCESSED", "five still-valid due tickets by 320; replaced edge ticket is obsolete");
        Suite.Equal(0L, frame.Diagnostics.RejectedDue, tag + "FIXED.RECHECK.NOREJECT", "no rejected ticket");
    }

    private static void AssertProvider(Dictionary<long, WorldFrameReadout> frames, string providerName, string tag)
    {
        Suite.Equal(providerName, frames[0].Diagnostics.ProviderKind, tag + "FIXED.PROVIDER.INITIAL", "initial provider kind");
        Suite.True(frames[0].Diagnostics.ProviderId.Length > 0, tag + "FIXED.PROVIDER.ID", "initial provider id recorded");
        if (providerName == "FishMMO")
        {
            Suite.True(frames[0].Diagnostics.ProviderId != "reference-deadline-m1" &&
                frames[0].Diagnostics.ProviderKind == "FishMMO", tag + "FIXED.PROVIDER.NOTREFERENCE", "fish provider not silently reference");
        }

        Suite.Equal("Reference", frames[270].Diagnostics.ProviderKind, tag + "FIXED.PROVIDER.AFTERFALLBACK", "reference after fallback");
    }

    private static WorldEntityReadout Entity(WorldFrameReadout frame, string key)
    {
        Suite.True(frame.TryGetEntity(key, out WorldEntityReadout entity), "MOTION.FIXED.ENTITY", "missing entity " + key);
        return entity;
    }

    private static string ZoneOf(WorldFrameReadout frame, string observerKey, string entityKey)
    {
        Suite.True(frame.TryGetObserver(observerKey, out WorldObserverReadout observer), "MOTION.FIXED.OBSERVER",
            "missing observer " + observerKey);
        string prefix = entityKey + "=";
        for (int index = 0; index < observer.Zones.Length; index++)
        {
            if (observer.Zones[index].StartsWith(prefix, StringComparison.Ordinal))
            {
                return observer.Zones[index].Substring(prefix.Length);
            }
        }

        throw new MotionAssertionException("MOTION.FIXED.OBSERVER", "missing zone for " + observerKey + "/" + entityKey);
    }

    private static WorldBucketReadout FindBucket(WorldFrameReadout frame, string cell)
    {
        Suite.True(frame.TryGetBucket(cell, out WorldBucketReadout bucket), "MOTION.FIXED.BUCKET", "missing bucket " + cell);
        return bucket;
    }

    private static WorldOpReadout FindFallback(WorldFrameReadout frame)
    {
        Suite.True(frame.Operations.Length > 0, "MOTION.FIXED.OP", "frame has no operations");
        foreach (WorldOpReadout operation in frame.Operations)
        {
            if (operation.Kind == "FallbackToReference")
            {
                return operation;
            }
        }
        throw new MotionAssertionException("MOTION.FIXED.OP", "missing fallback operation");
    }

    private static bool CallbackExists(WorldFrameReadout frame, string observerKey, long version, string entityKey, string oldZone, string newZone)
    {
        for (int recordIndex = 0; recordIndex < frame.Callbacks.Length; recordIndex++)
        {
            WorldCallbackRecord record = frame.Callbacks[recordIndex];
            if (record.ObserverKey != observerKey || record.Version != version)
            {
                continue;
            }

            for (int changeIndex = 0; changeIndex < record.Changes.Length; changeIndex++)
            {
                WorldZoneChangeReadout change = record.Changes[changeIndex];
                if (change.Entity == entityKey && change.OldZone == oldZone && change.NewZone == newZone)
                {
                    return true;
                }
            }
        }

        return false;
    }
}

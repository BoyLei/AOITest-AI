using System;
using System.Collections.Generic;
using WorldSpatial.V1.Integration.World;

namespace WorldSpatial.V1.Independent.A21Motion;

/// <summary>固定 joint campaign 中属于运动/时钟/截止/迁移部分的具名合同断言。</summary>
internal static class JointFixedChecks
{
    public static void Verify(Dictionary<long, WorldFrameReadout> frames, string providerName)
    {
        string tag = "JOINT." + providerName + ".";
        AssertActorDueAndReplan(frames, tag);
        AssertTurnAndShapeRevoke(frames, tag);
        AssertLargeMigration(frames, tag);
        AssertOldGenerationRebirth(frames, tag);
        AssertBatchCommitAndAbort(frames, tag);
        AssertContinuity(frames, tag);
        AssertProvider(frames, providerName, tag);
    }

    private static void AssertActorDueAndReplan(Dictionary<long, WorldFrameReadout> frames, string tag)
    {
        WorldFrameReadout due = frames[200];
        WorldEntityReadout actor200 = Entity(due, "actor");
        Suite.Near(4.18, actor200.X, tag + "FIXED.ACTOR.DUE.POS", "due recheck keeps actual truth");
        Suite.Equal(1L, due.Diagnostics.ProcessedDueCount, tag + "FIXED.ACTOR.DUE.PROCESSED", "one due at 200");
        Suite.Equal(200L, actor200.Certificate.IssuedTick, tag + "FIXED.ACTOR.DUE.ISSUED", "reissued at 200");
        Suite.Equal(400L, actor200.Certificate.ExpiresTick, tag + "FIXED.ACTOR.DUE.EXPIRES", "reissued to 400");
        Suite.Equal(400L, actor200.AppointmentDueTick, tag + "FIXED.ACTOR.DUE.TICKET", "ticket due 400");
        WorldFrameReadout postDue = frames[220];
        WorldEntityReadout actor220 = Entity(postDue, "actor");
        Suite.Near(4.22, actor220.X, tag + "FIXED.ACTOR.POSTDUE.SAMPLE", "post-due sample written conservatively");
        Suite.True(!actor220.HasPlan && !actor220.HasCertificate && !actor220.HasAppointment,
            tag + "FIXED.ACTOR.POSTDUE.CLEAR", "off-path post-due sample revokes plan and window");
        Suite.Equal(postDue.VersionBefore + 1, postDue.VersionAfter, tag + "FIXED.ACTOR.POSTDUE.PUBLISHVERSION", "new pose publishes with unchanged cells");
        WorldEntityReadout actor240 = Entity(frames[240], "actor");
        Suite.Near(4.22, actor240.X, tag + "FIXED.ACTOR.REPLAN.START", "replan starts from current truth");
        Suite.Equal(2L, actor240.Plan.Revision, tag + "FIXED.ACTOR.REPLAN.REV", "replan revision 2");
        Suite.Equal(240L, actor240.Certificate.IssuedTick, tag + "FIXED.ACTOR.REPLAN.ISSUED", "replan issued tick");
        Suite.Equal(440L, actor240.Certificate.ExpiresTick, tag + "FIXED.ACTOR.REPLAN.EXPIRES", "replan expires 440");
        Suite.Equal(440L, actor240.AppointmentDueTick, tag + "FIXED.ACTOR.REPLAN.DUE", "replan ticket 440");
        Suite.Near(4.26, Entity(frames[260], "actor").X, tag + "FIXED.ACTOR.TRAJ.260", "continuous trajectory 260");
        Suite.Near(4.30, Entity(frames[280], "actor").X, tag + "FIXED.ACTOR.TRAJ.280", "continuous trajectory 280");
        Suite.Near(4.34, Entity(frames[300], "actor").X, tag + "FIXED.ACTOR.TRAJ.300", "continuous trajectory 300");
        Suite.Near(4.38, Entity(frames[320], "actor").X, tag + "FIXED.ACTOR.TRAJ.320", "continuous trajectory 320");
        Suite.Near(4.38, Entity(frames[340], "actor").X, tag + "FIXED.ACTOR.TRAJ.340", "final truth retained");
        Suite.Equal(240L, Entity(frames[340], "actor").Certificate.IssuedTick, tag + "FIXED.ACTOR.CERT.KEPT", "certificate kept to 340");
        Suite.Equal(440L, Entity(frames[340], "actor").Certificate.ExpiresTick, tag + "FIXED.ACTOR.CERT.EXPIRES", "certificate expires 440");
    }

    private static void AssertTurnAndShapeRevoke(Dictionary<long, WorldFrameReadout> frames, string tag)
    {
        WorldFrameReadout turn = frames[120];
        WorldEntityReadout rotator120 = Entity(turn, "rotator");
        Suite.Near(12.0, rotator120.X, tag + "FIXED.TURN.POSX", "turn does not move x");
        Suite.Near(4.0, rotator120.Z, tag + "FIXED.TURN.POSZ", "turn does not move z");
        Suite.True(Math.Abs(rotator120.Orientation.W - 0.7071067811865476) <= 1e-9, tag + "FIXED.TURN.QUAT",
            "orientation updated to quarter turn");
        Suite.Equal(2L, rotator120.PoseVersion, tag + "FIXED.TURN.POSEV", "orientation advances pose version");
        Suite.True(!rotator120.HasPlan && !rotator120.HasCertificate && !rotator120.HasAppointment,
            tag + "FIXED.TURN.REVOKE", "turn revokes plan and evidence");
        Suite.Equal(turn.VersionBefore + 1, turn.VersionAfter, tag + "FIXED.TURN.PUBLISHVERSION", "turn publishes with unchanged cells");
        Suite.Equal(0, turn.Callbacks.Length, tag + "FIXED.TURN.NOCALLBACK", "turn emits no zone net");
        WorldFrameReadout shape = frames[160];
        WorldEntityReadout rotator160 = Entity(shape, "rotator");
        Suite.Equal(2L, rotator160.ShapeVersion, tag + "FIXED.SHAPE.VERSION", "shape change advances shape version");
        Suite.Near(3.0, rotator160.Shape.Size.X, tag + "FIXED.SHAPE.SIZE", "shape size updated");
        Suite.True(!rotator160.HasPlan && !rotator160.HasCertificate && !rotator160.HasAppointment,
            tag + "FIXED.SHAPE.REVOKE", "shape change revokes plan and evidence");
        Suite.Equal(shape.VersionBefore + 1, shape.VersionAfter, tag + "FIXED.SHAPE.PUBLISHVERSION", "shape change publishes even with same cells");
        Suite.Equal(0, shape.Callbacks.Length, tag + "FIXED.SHAPE.NOCALLBACK", "shape change emits no zone net");
    }

    private static void AssertLargeMigration(Dictionary<long, WorldFrameReadout> frames, string tag)
    {
        WorldFrameReadout initial = frames[0];
        Suite.Equal("Large", Entity(initial, "large").Route, tag + "FIXED.LARGE.ROUTE0", "large route after explicit coverage");
        Suite.True(FindBucket(initial, "Coarse:-2:0").Members.Length == 1 && FindBucket(initial, "Coarse:0:0").Members.Length == 2,
            tag + "FIXED.LARGE.BUCKETS0", "initial explicit coverage buckets");
        Suite.True(BucketHas(initial, "Coarse:-2:0", "large") && BucketHas(initial, "Coarse:0:0", "large"),
            tag + "FIXED.LARGE.MEMBER0", "initial large membership");
        WorldFrameReadout moved = frames[100];
        WorldOpReadout op = FindOperation(moved, "UpdateLayerCoverage", "large");
        Suite.Equal("Unchanged", op.Status, tag + "FIXED.LARGE.A07", "A07 returns Unchanged for same representative");
        Suite.Equal("Large", op.Route, tag + "FIXED.LARGE.A07ROUTE", "route stays Large");
        Suite.Equal(6L, moved.VersionAfter, tag + "FIXED.LARGE.VERSION", "assembly still publishes coverage migration");
        Suite.Equal(moved.VersionBefore + 1, moved.VersionAfter, tag + "FIXED.LARGE.DELTA", "one version for migration");
        Suite.True(!BucketHas(moved, "Coarse:-2:0", "large") && !BucketHas(moved, "Coarse:0:0", "large"),
            tag + "FIXED.LARGE.REMOVED", "old coverage buckets removed");
        Suite.True(BucketHas(moved, "Coarse:1:0", "large") && BucketHas(moved, "Coarse:3:0", "large"),
            tag + "FIXED.LARGE.ADDED", "new coverage buckets added");
        Suite.Equal("Hidden", ZoneOf(moved, "camA", "large"), tag + "FIXED.LARGE.ZONE.A", "camA loses large");
        Suite.Equal("Visible", ZoneOf(moved, "camB", "large"), tag + "FIXED.LARGE.ZONE.B", "camB gains large");
        Suite.True(CallbackExists(moved, "camA", 6, "large", "Visible", "Hidden") &&
            CallbackExists(moved, "camB", 6, "large", "Hidden", "Visible"),
            tag + "FIXED.LARGE.NET", "stationary cameras get one net change each");
        Suite.Equal(moved.Diagnostics.LargeObserverDiffCount, initial.Diagnostics.LargeObserverDiffCount + 1,
            tag + "FIXED.LARGE.DIFFCOUNT", "large observer diff counted");
    }

    private static void AssertOldGenerationRebirth(Dictionary<long, WorldFrameReadout> frames, string tag)
    {
        WorldFrameReadout frame = frames[280];
        Suite.True(!Entity(frame, "large").Present, tag + "FIXED.OLDGEN.REMOVED", "old large no longer present");
        Suite.Equal("None", Entity(frame, "large").Route, tag + "FIXED.OLDGEN.ROUTE", "old large route none");
        WorldOpReadout stale = FindOperation(frame, "UpdateLayerCoverage", "large");
        Suite.Equal("InvalidHandle", stale.Status, tag + "FIXED.OLDGEN.STALE.REJECT", "old generation coverage rejected");
        Suite.Equal("None", stale.Route, tag + "FIXED.OLDGEN.STALE.ROUTE", "stale coverage route none");
        WorldEntityReadout reborn = Entity(frame, "rebornLarge");
        Suite.True(reborn.Present, tag + "FIXED.OLDGEN.REBORN.PRESENT", "new generation present");
        Suite.Near(4.0, reborn.X, tag + "FIXED.OLDGEN.REBORN.X", "reborn starts at explicit truth");
        Suite.Near(4.0, reborn.Z, tag + "FIXED.OLDGEN.REBORN.Z", "reborn starts at explicit truth z");
        Suite.True(TruthGeometry.SetEquals(new[] { "Coarse:0:0" }, reborn.RegisteredCells),
            tag + "FIXED.OLDGEN.REBORN.CELLS", "reborn registered in real cell");
        Suite.Equal("Fine", reborn.Route, tag + "FIXED.OLDGEN.REBORN.ROUTE", "reborn routed fine");
        Suite.Equal(frame.VersionBefore + 1, frame.VersionAfter, tag + "FIXED.OLDGEN.VERSIONS", "same tick removal and new generation publish together");
        Suite.Equal("NotFound", ZoneOf(frame, "camA", "large"), tag + "FIXED.OLDGEN.OLDZONE", "old generation NotFound");
        Suite.Equal("Visible", ZoneOf(frame, "camA", "rebornLarge"), tag + "FIXED.OLDGEN.NEWZONE", "new generation visible");
        Suite.True(CallbackExists(frame, "camB", 15, "large", "Visible", "Hidden"), tag + "FIXED.OLDGEN.OLDNET",
            "old generation visible->hidden net for camB");
        Suite.True(CallbackExists(frame, "camA", 15, "rebornLarge", "Hidden", "Visible"), tag + "FIXED.OLDGEN.NEWNET",
            "new generation hidden->visible net for camA");
        Suite.True(!CallbackExists(frame, "camA", 15, "large", "Visible", "Hidden"), tag + "FIXED.OLDGEN.NOFALSENET",
            "camA was hidden for old large so no fake exit");
    }

    private static void AssertBatchCommitAndAbort(Dictionary<long, WorldFrameReadout> frames, string tag)
    {
        WorldFrameReadout aborted = frames[220];
        Suite.Equal("Aborted", FindOperation(aborted, "AbortPending", "").Status, tag + "FIXED.BATCH.ABORTOP", "abort op status");
        Suite.Near(28.0, Entity(aborted, "abort").X, tag + "FIXED.BATCH.ABORT.NOLEAK", "aborted staged move leaks nothing");
        Suite.Equal(aborted.VersionBefore + 1, aborted.VersionAfter, tag + "FIXED.BATCH.ABORT.PUBLISHVERSION", "earlier aborted input discarded; later pose input publishes");
        Suite.Equal(0, aborted.Callbacks.Length, tag + "FIXED.BATCH.ABORT.NOCALLBACK", "abort emits no callback");
        WorldFrameReadout commit = frames[260];
        WorldOpReadout commitOp = FindOperation(commit, "CommitPending", "");
        Suite.Equal("Unchanged", commitOp.Status, tag + "FIXED.BATCH.COMMITSTATUS", "commit pending status");
        Suite.Equal(0, commitOp.MembershipChanges, tag + "FIXED.BATCH.MEMBERSHIP", "probe never applies membership changes");
        Suite.Equal(commit.VersionBefore + 1, commit.VersionAfter, tag + "FIXED.BATCH.ONEVERSION", "batch publishes one version");
        Suite.Equal(14L, commit.VersionAfter, tag + "FIXED.BATCH.VERSION14", "batch final version 14");
        WorldEntityReadout moved = Entity(commit, "abort");
        Suite.Near(12.0, moved.X, tag + "FIXED.BATCH.MOVEX", "staged move applied x");
        Suite.Near(12.0, moved.Z, tag + "FIXED.BATCH.MOVEZ", "staged move applied z");
        Suite.True(TruthGeometry.SetEquals(new[] { "Coarse:1:1" }, moved.RegisteredCells), tag + "FIXED.BATCH.CELLS",
            "staged move registers actual new cell");
        Suite.Equal("Hidden", ZoneOf(commit, "camA", "abort"), tag + "FIXED.BATCH.ZONE.A", "camA sees batch final net");
        Suite.Equal("Hidden", ZoneOf(commit, "camB", "abort"), tag + "FIXED.BATCH.ZONE.B", "camB no change in batch");
        Suite.Equal("Visible", ZoneOf(commit, "camC", "abort"), tag + "FIXED.BATCH.ZONE.C", "camC sees final net");
        Suite.True(CallbackExists(commit, "camA", 14, "abort", "Preload", "Hidden") &&
            CallbackExists(commit, "camC", 14, "abort", "Hidden", "Visible"),
            tag + "FIXED.BATCH.NET", "batch delivers final net only");
        Suite.True(CountCallbacks(commit, "camB") == 0, tag + "FIXED.BATCH.NOB", "no callback for unchanged camB");
    }

    private static void AssertContinuity(Dictionary<long, WorldFrameReadout> frames, string tag)
    {
        WorldFrameReadout before = frames[300];
        WorldFrameReadout after = frames[320];
        Suite.Equal("same-fish-continuity", after.Kind, tag + "FIXED.CONTINUITY.KIND", "continuous input frame");
        Suite.Equal(1, after.Operations.Length, tag + "FIXED.CONTINUITY.OPS", "only actor sample");
        Suite.Equal("SetPosition", after.Operations[0].Kind, tag + "FIXED.CONTINUITY.OP", "no retired provider transition");
        Suite.Equal("FishMMO", after.Diagnostics.ProviderKind, tag + "FIXED.CONTINUITY.FISH", "same Fish provider");
        Suite.Equal("fishmmo-timerwheel-1155a0dee2f9", after.Diagnostics.ProviderId, tag + "FIXED.CONTINUITY.PROVIDERID", "exact same provider identity");
        Suite.Equal(before.VersionAfter + 1, after.VersionAfter, tag + "FIXED.CONTINUITY.PUBLISHVERSION", "ordinary pose input publishes once");
        WorldEntityReadout actor = Entity(after, "actor");
        Suite.Equal(240L, actor.Certificate.IssuedTick, tag + "FIXED.CONTINUITY.CERT.ISSUED", "certificate issued tick kept");
        Suite.Equal(440L, actor.Certificate.ExpiresTick, tag + "FIXED.CONTINUITY.CERT.EXPIRES", "certificate expiry kept");
        Suite.Equal(440L, actor.AppointmentDueTick, tag + "FIXED.CONTINUITY.DUE", "appointment due preserved");
        Suite.Equal(Entity(before, "actor").AppointmentRevision, actor.AppointmentRevision,
            tag + "FIXED.CONTINUITY.KEEP", "appointment revision remains identical");
    }

    private static void AssertProvider(Dictionary<long, WorldFrameReadout> frames, string providerName, string tag)
    {
        Suite.Equal(providerName, frames[0].Diagnostics.ProviderKind, tag + "FIXED.PROVIDER.INITIAL", "initial provider kind");
        Suite.Equal("fishmmo-timerwheel-1155a0dee2f9", frames[0].Diagnostics.ProviderId, tag + "FIXED.PROVIDER.ID", "exact Fish provider");
        Suite.Equal("FishMMO", frames[340].Diagnostics.ProviderKind, tag + "FIXED.PROVIDER.FINAL", "final same Fish provider");
        Suite.Equal(440L, Entity(frames[340], "actor").AppointmentDueTick, tag + "FIXED.PROVIDER.DUEPRESERVED", "final due preserved");
    }

    private static WorldEntityReadout Entity(WorldFrameReadout frame, string key)
    {
        Suite.True(frame.TryGetEntity(key, out WorldEntityReadout entity), "JOINT.FIXED.ENTITY", "missing entity " + key);
        return entity;
    }

    private static string ZoneOf(WorldFrameReadout frame, string observerKey, string entityKey)
    {
        Suite.True(frame.TryGetObserver(observerKey, out WorldObserverReadout observer), "JOINT.FIXED.OBSERVER",
            "missing observer " + observerKey);
        string prefix = entityKey + "=";
        for (int index = 0; index < observer.Zones.Length; index++)
        {
            if (observer.Zones[index].StartsWith(prefix, StringComparison.Ordinal))
            {
                return observer.Zones[index].Substring(prefix.Length);
            }
        }

        throw new MotionAssertionException("JOINT.FIXED.OBSERVER", "missing zone for " + observerKey + "/" + entityKey);
    }

    private static WorldBucketReadout FindBucket(WorldFrameReadout frame, string cell)
    {
        Suite.True(frame.TryGetBucket(cell, out WorldBucketReadout bucket), "JOINT.FIXED.BUCKET", "missing bucket " + cell);
        return bucket;
    }

    private static bool BucketHas(WorldFrameReadout frame, string cell, string entityKey)
    {
        if (!frame.TryGetBucket(cell, out WorldBucketReadout bucket))
        {
            return false;
        }

        for (int index = 0; index < bucket.Members.Length; index++)
        {
            if (bucket.Members[index] == entityKey)
            {
                return true;
            }
        }

        return false;
    }

    private static WorldOpReadout FindOperation(WorldFrameReadout frame, string kind, string target)
    {
        for (int index = 0; index < frame.Operations.Length; index++)
        {
            WorldOpReadout op = frame.Operations[index];
            if (op.Kind == kind && (target.Length == 0 || op.Target == target))
            {
                return op;
            }
        }

        throw new MotionAssertionException("JOINT.FIXED.OP", "missing operation " + kind + " " + target);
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

    private static int CountCallbacks(WorldFrameReadout frame, string observerKey)
    {
        int count = 0;
        for (int index = 0; index < frame.Callbacks.Length; index++)
        {
            if (frame.Callbacks[index].ObserverKey == observerKey)
            {
                count++;
            }
        }

        return count;
    }
}

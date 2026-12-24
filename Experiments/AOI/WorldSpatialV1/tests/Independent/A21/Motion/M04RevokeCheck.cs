using WorldSpatial.V1.Contracts;
using WorldSpatial.V1.Integration.Deadline;

namespace WorldSpatial.V1.Independent.A21Motion;

/// <summary>M04 结果三：提前转向、失效与尺寸变大先撤旧证据，再按新状态重算发布。</summary>
internal static class M04RevokeCheck
{
    public static void Run()
    {
        string tag = "M04.REVOKE.";
        using ProbeWorld probe = new ProbeWorld(
            new WorldSession(912, 1), "Reference", SupplementalSupport.Options(200, 200, 300, 500));
        EntityHandle turning = probe.Create(1, SupplementalSupport.Pos(4, 0, 4), SupplementalSupport.Box(1));
        probe.World.SetMotion(turning, SupplementalSupport.Plan(5, 0, 0, 1000, 1));
        probe.Step(0);
        Suite.Equal(200L, probe.Snapshot(turning).Certificate.ExpiresTick, tag + "TURN.OLD", "old forward certificate to 200");
        probe.World.SetPosition(turning, SupplementalSupport.Pos(4.2, 0, 4));
        Suite.Equal(WriteStatus.Queued, probe.World.SetMotion(turning, SupplementalSupport.Plan(-5, 0, 0, 1000, 2)),
            tag + "TURN.REPLAN", "forward guarantee replaced by reverse plan");
        probe.Step(40);
        Suite.Equal(1L, probe.World.PoseOnlySampleCount, tag + "TURN.POSE", "sample before turn pose-only");
        HostEntitySnapshot turned = probe.Snapshot(turning);
        Suite.Equal(2L, turned.Plan.Revision, tag + "TURN.REV", "new plan revision 2");
        Suite.Equal(40L, turned.Certificate.IssuedTick, tag + "TURN.NEWISSUED", "re-proved at current tick");
        Suite.Equal(240L, turned.Certificate.ExpiresTick, tag + "TURN.NEWEXPIRES", "new proof expires 240 not old 200");
        Suite.Equal(240L, probe.Appointment(turning).DueTick, tag + "TURN.NEWAPPT", "new ticket 240");
        Suite.Equal(WriteStatus.Queued, probe.World.InvalidateMotion(turning), tag + "INVALIDATE", "invalidate motion accepted");
        probe.Step(41);
        HostEntitySnapshot invalid = probe.Snapshot(turning);
        Suite.True(!invalid.HasPlan && !invalid.HasCertificate && !probe.HasAppointment(turning),
            tag + "INVALIDATE.REVOKE", "invalidation clears plan, certificate and ticket");
        probe.World.SetPosition(turning, SupplementalSupport.Pos(4.25, 0, 4));
        probe.Step(50);
        HostEntitySnapshot after = probe.Snapshot(turning);
        Suite.True(!after.HasPlan && !after.HasCertificate, tag + "AFTER.NOWINDOW", "conservative sample after invalidation grants no window");
        Suite.Near(4.25, after.X, tag + "AFTER.POS", "conservative sample writes actual truth");
        Suite.Equal(1L, probe.World.PoseOnlySampleCount, tag + "AFTER.NOTPOSEONLY", "conservative sample is not pose-only");

        EntityHandle shaping = probe.Create(2, SupplementalSupport.Pos(12, 0, 12), SupplementalSupport.Box(1));
        probe.World.SetMotion(shaping, SupplementalSupport.Plan(1, 0, 0, 1000, 1));
        probe.Step(51);
        long versionBefore = probe.World.PublishedVersion;
        Suite.Equal(WriteStatus.Queued, probe.World.SetShape(shaping, SupplementalSupport.Box(8)),
            tag + "SHAPE", "shape expansion accepted");
        probe.Step(52);
        HostEntitySnapshot enlarged = probe.Snapshot(shaping);
        Suite.Equal(2L, enlarged.ShapeVersion, tag + "SHAPE.VERSION", "shape version advanced");
        Suite.True(!enlarged.HasPlan && !enlarged.HasCertificate && !probe.HasAppointment(shaping),
            tag + "SHAPE.REVOKE", "shape change revokes old proof first");
        Suite.Equal(9, enlarged.RegisteredCells.Length, tag + "SHAPE.CELLS", "shape change recomputes real covered cells");
        Suite.Equal(versionBefore + 1, probe.World.PublishedVersion, tag + "SHAPE.PUBLISH", "new coverage published once");
        Suite.Equal(1L, probe.World.RebuildCount, tag + "SHAPE.REBUILD", "shape change rebuilds actual coverage");
    }
}

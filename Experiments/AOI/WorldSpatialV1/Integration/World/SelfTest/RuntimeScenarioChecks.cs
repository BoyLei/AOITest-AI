using System;
using System.Collections.Generic;
using WorldSpatial.V1.Contracts;
using WorldSpatial.V1.Deadline;
using WorldSpatial.V1.Integration.Deadline;
using WorldSpatial.V1.Integration.PublicFacade;
using WorldSpatial.V1.Integration.World;
using WorldSpatial.V1.Ports;
using WorldSpatial.V1.Prediction.Safety;

namespace A21SelfTest;

/// <summary>A09/A10 保守 499/79 端到端边界场景。</summary>
internal static partial class Program
{
    private static ShapeConfig UnitBox()
    {
        return new ShapeConfig(ShapeKind.Box, default, new Position(1, 1, 1), 0, 0);
    }

    private static ViewRect CellRect(int x, int z, double cellWidth)
    {
        double epsilon = cellWidth * 0.001;
        return new ViewRect(x * cellWidth, z * cellWidth, (x + 1) * cellWidth - epsilon, (z + 1) * cellWidth - epsilon);
    }
    private static void RunConservativeBoundaries()
    {
        double justFaster = 2000000000.0 / 1999999999.0;
        DeadlineHostOptions options499 = new DeadlineHostOptions
        {
            Capacity = 16,
            CellWidth = 1.0,
            SafetyMargin = 0.0,
            Layer = IndexLayer.Fine,
            TicksPerSecond = 1000,
            PredictionLimitTicks = 2000,
            FishSpokes = 256,
            FineCellLimit = 64,
            CoarseCellLimit = 16,
            CoarseRatio = 2,
            StartTick = 0,
            VisibleTicks = 2000,
            PreloadTicks = 3000,
            ExternalTicks = 4000
        };
        using (PublicAoiWorld world = new PublicAoiWorld(new WorldSession(31, 1), DeadlineProviderKind.Reference, options499))
        {
            ObserverHandle left = world.RegisterObserver(new ViewSpec(CellRect(-1, 0, 1.0), CellRect(-1, -1, 1.0)));
            ObserverHandle east = world.RegisterObserver(new ViewSpec(CellRect(1, 0, 1.0), CellRect(1, -1, 1.0)));
            List<(ObserverHandle Observer, long Version, ZoneChange[] Changes)> callbacks = new();
            world.Changed += (observer, version, changes) => callbacks.Add((observer, version, changes.ToArray()));
            EntityHandle entity = world.Create(1, new Position(0, 0, 0), UnitBox());
            Expect(entity != default, "boundary499.create");
            Expect(world.SetMotion(entity, new MotionPlan(new Position(justFaster, 0, 0), 1000, 1, MotionTrust.GuaranteedLinear)) == WriteStatus.Queued, "boundary499.setMotion");
            Expect(world.Tick(0) == TickStatus.Published, "boundary499.initialCommit");
            Expect(world.GetState(left, entity) == Zone.Visible && world.GetState(east, entity) == Zone.Hidden, "boundary499.initialZones");
            Expect(world.TryGetCertificate(entity, out SafetyCertificate cert0) && cert0.ExpiresTick == 499 && cert0.EffectiveHorizonTicks == 499, "boundary499.cert499");
            Expect(world.TryGetAppointment(entity, out var appt0) && appt0.DueTick == 499, "boundary499.appointment499");
            long poseOnlyBefore = world.PoseOnlySampleCount;
            long versionBeforeSamples = world.PublishedVersion;
            Expect(world.SetPosition(entity, new Position(justFaster * 0.498, 0, 0)) == WriteStatus.Queued, "boundary499.sample498");
            Expect(world.Tick(498) == TickStatus.Published, "boundary499.tick498");
            Expect(world.PoseOnlySampleCount == poseOnlyBefore + 1 && world.PublishedVersion == versionBeforeSamples + 1, "boundary499.poseOnly498");
            Expect(world.ProcessedDueCount == 0, "boundary499.noDueAt498");
            Expect(world.TryGetCertificate(entity, out SafetyCertificate certStill) && certStill.ExpiresTick == 499, "boundary499.stillCertAt498");
            Expect(world.Tick(499) == TickStatus.Published, "boundary499.tick499");
            Expect(world.ProcessedDueCount == 1, "boundary499.dueProcessedAt499");
            Expect(world.TryGetCertificate(entity, out SafetyCertificate reissued) && reissued.IssuedTick == 499 && reissued.ExpiresTick == 500, "boundary499.recheckReissue500");
            Expect(world.TryGetAppointment(entity, out var appt499) && appt499.DueTick == 500, "boundary499.appointment500");
            Expect(world.SetPosition(entity, new Position(justFaster * 0.499, 0, 0)) == WriteStatus.Queued, "boundary499.sample499");
            Expect(world.Tick(500) == TickStatus.Published, "boundary499.tick500");
            Expect(!world.TryGetCertificate(entity, out _), "boundary499.noStaleCertAfterBoundarySample");
            Expect(world.TryGetPublishedEntity(entity, out HostEntitySnapshot snap499) && snap499.HasPlan && Math.Abs(snap499.X - justFaster * 0.499) < 1e-12, "boundary499.publishedWithoutWindow");
            long versionBeforeCross = world.PublishedVersion;
            int callbackBeforeCross = callbacks.Count;
            Expect(world.SetPosition(entity, new Position(justFaster * 0.5, 0, 0)) == WriteStatus.Queued, "boundary499.crossSample500");
            Expect(world.Tick(501) == TickStatus.Published, "boundary499.tick501");
            Expect(world.PublishedVersion == versionBeforeCross + 1, "boundary499.crossPublishes");
            Expect(world.GetState(left, entity) == Zone.Hidden && world.GetState(east, entity) == Zone.Visible, "boundary499.crossZones");
            bool eastNet = false;
            bool leftNet = false;
            for (int i = callbackBeforeCross; i < callbacks.Count; i++)
            {
                if (callbacks[i].Observer == east && callbacks[i].Version == world.PublishedVersion && callbacks[i].Changes.Length == 1 &&
                    callbacks[i].Changes[0].Entity == entity && callbacks[i].Changes[0].Old == Zone.Hidden && callbacks[i].Changes[0].New == Zone.Visible)
                {
                    eastNet = true;
                }

                if (callbacks[i].Observer == left && callbacks[i].Version == world.PublishedVersion && callbacks[i].Changes.Length == 1 &&
                    callbacks[i].Changes[0].Entity == entity && callbacks[i].Changes[0].Old == Zone.Visible && callbacks[i].Changes[0].New == Zone.Hidden)
                {
                    leftNet = true;
                }
            }

            Expect(eastNet && leftNet, "boundary499.crossNetOnce");
            Expect(world.Diagnostics.ActiveCallbackLeaseCount == 0, "boundary499.callbackLeaseReleased");
            Expect(world.PublishFailures == 0 && world.ObserverSyncFailures == 0, "boundary499.noFailures");
        }
    }

    private static void RunConservativeBoundary79()
    {
        DeadlineHostOptions options79 = new DeadlineHostOptions
        {
            Capacity = 16,
            CellWidth = 8.0,
            SafetyMargin = 0.0,
            Layer = IndexLayer.Coarse,
            TicksPerSecond = 1000,
            PredictionLimitTicks = 200,
            FishSpokes = 256,
            FineCellLimit = 64,
            CoarseCellLimit = 16,
            CoarseRatio = 2,
            StartTick = 0,
            VisibleTicks = 200,
            PreloadTicks = 300,
            ExternalTicks = 500
        };
        using (PublicAoiWorld world = new PublicAoiWorld(new WorldSession(32, 1), DeadlineProviderKind.Reference, options79))
        {
            ObserverHandle west = world.RegisterObserver(new ViewSpec(CellRect(0, -1, 8.0), CellRect(0, 0, 8.0)));
            ObserverHandle east = world.RegisterObserver(new ViewSpec(CellRect(1, 0, 8.0), CellRect(1, 1, 8.0)));
            List<(ObserverHandle Observer, long Version, ZoneChange[] Changes)> callbacks = new();
            world.Changed += (observer, version, changes) => callbacks.Add((observer, version, changes.ToArray()));
            ShapeConfig narrow = new ShapeConfig(ShapeKind.Box, default, new Position(0.8, 1, 1), 0, 0);
            EntityHandle entity = world.Create(1, new Position(7.2, 0, 0), narrow);
            Expect(entity != default, "boundary79.create");
            Expect(world.SetMotion(entity, new MotionPlan(new Position(5, 0, 0), 1000, 1, MotionTrust.GuaranteedLinear)) == WriteStatus.Queued, "boundary79.setMotion");
            Expect(world.Tick(0) == TickStatus.Published, "boundary79.initialCommit");
            Expect(world.GetState(west, entity) == Zone.Visible && world.GetState(east, entity) == Zone.Hidden, "boundary79.initialZones");
            Expect(world.TryGetCertificate(entity, out SafetyCertificate cert0) && cert0.ExpiresTick == 79 && cert0.EffectiveHorizonTicks == 79, "boundary79.cert79");
            Expect(world.TryGetAppointment(entity, out var appt0) && appt0.DueTick == 79, "boundary79.appointment79");
            long poseOnlyBefore = world.PoseOnlySampleCount;
            long versionBeforeSamples = world.PublishedVersion;
            Expect(world.SetPosition(entity, new Position(7.2 + 5.0 * 0.078, 0, 0)) == WriteStatus.Queued, "boundary79.sample78");
            Expect(world.Tick(78) == TickStatus.Published, "boundary79.tick78");
            Expect(world.PoseOnlySampleCount == poseOnlyBefore + 1 && world.PublishedVersion == versionBeforeSamples + 1, "boundary79.poseOnly78");
            Expect(world.TryGetCertificate(entity, out SafetyCertificate certStill) && certStill.ExpiresTick == 79, "boundary79.stillCertAt78");
            Expect(world.Tick(79) == TickStatus.Published, "boundary79.tick79");
            Expect(world.ProcessedDueCount == 1, "boundary79.dueProcessedAt79");
            Expect(world.TryGetCertificate(entity, out SafetyCertificate reissued) && reissued.IssuedTick == 79 && reissued.ExpiresTick == 80, "boundary79.recheckReissue80");
            Expect(world.TryGetAppointment(entity, out var appt79) && appt79.DueTick == 80, "boundary79.appointment80");
            long versionBeforeBoundarySample = world.PublishedVersion;
            Expect(world.SetPosition(entity, new Position(7.2 + 5.0 * 0.079, 0, 0)) == WriteStatus.Queued, "boundary79.sample79");
            Expect(world.Tick(80) == TickStatus.Published, "boundary79.tick80");
            Expect(world.PublishedVersion == versionBeforeBoundarySample + 1, "boundary79.boundarySampleSingleVersion");
            Expect(!world.TryGetCertificate(entity, out _), "boundary79.noStaleCertAfterBoundarySample");
            Expect(world.TryGetPublishedEntity(entity, out HostEntitySnapshot snap79) && snap79.HasPlan && Math.Abs(snap79.X - (7.2 + 5.0 * 0.079)) < 1e-12, "boundary79.publishedWithoutWindow");
            long versionBeforeCross = world.PublishedVersion;
            int callbackBeforeCross = callbacks.Count;
            Expect(world.SetPosition(entity, new Position(7.61, 0, 0)) == WriteStatus.Queued, "boundary79.crossSample80");
            Expect(world.Tick(81) == TickStatus.Published, "boundary79.tick81");
            Expect(world.PublishedVersion == versionBeforeCross + 1, "boundary79.crossPublishes");
            Expect(world.GetState(west, entity) == Zone.Visible && world.GetState(east, entity) == Zone.Visible, "boundary79.crossZones");
            bool westNet = false;
            bool eastNet = false;
            for (int i = callbackBeforeCross; i < callbacks.Count; i++)
            {
                if (callbacks[i].Observer == west && callbacks[i].Version == world.PublishedVersion && callbacks[i].Changes.Length == 1 &&
                    callbacks[i].Changes[0].Entity == entity && callbacks[i].Changes[0].Old == Zone.Visible && callbacks[i].Changes[0].New == Zone.Hidden)
                {
                    westNet = true;
                }

                if (callbacks[i].Observer == east && callbacks[i].Version == world.PublishedVersion && callbacks[i].Changes.Length == 1 &&
                    callbacks[i].Changes[0].Entity == entity && callbacks[i].Changes[0].Old == Zone.Hidden && callbacks[i].Changes[0].New == Zone.Visible)
                {
                    eastNet = true;
                }
            }

            Expect(eastNet && !westNet, "boundary79.crossNetOnce");
            EntityHandle[] bucket = new EntityHandle[4];
            ReadCount read = world.ReadPublishedCell(new CellKey(IndexLayer.Coarse, 1, 0), bucket);
            Expect(read.Status == ReadStatus.Complete && read.Written == 1 && bucket[0] == entity, "boundary79.newTargetCellRegistered");
            Expect(world.Diagnostics.ActiveCallbackLeaseCount == 0 && world.PublishFailures == 0, "boundary79.noFailures");
        }
    }
}

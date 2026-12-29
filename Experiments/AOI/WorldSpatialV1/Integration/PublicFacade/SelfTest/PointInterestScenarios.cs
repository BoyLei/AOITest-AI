#if AOI_INTEREST_R2
using System;
using System.Reflection;
using WorldSpatial.V1.Contracts;
using WorldSpatial.V1.Deadline;
using WorldSpatial.V1.Integration.Deadline;
using WorldSpatial.V1.Integration.PublicFacade;
using WorldSpatial.V1.Ports;

namespace A24SelfTest;

/// <summary>通过公开帧批次和真实 FishMMO 预约验证点流索引、关注区差量和代次。</summary>
internal static partial class Program
{
    private static Position Point(double x, double z = 4) => new Position(x, 0, z);

    private static ViewSpec Camera(double left, double right)
    {
        var rect = new ViewRect(left, 1, right, 7);
        return new ViewSpec(rect, rect);
    }

    private static long CheckPoint(PublicAoiWorld world, EntityHandle h, Position expected, bool cold, string label, double size = 8)
    {
        Ok(world.TryReadAuthority(h, out Position p, out long version, out CellKey? cell, out bool actualCold)
            && p == expected && cold == actualCold, label + ".authority");
        CellKey? expectedCell = cold && !world.ColdGridRegistration ? null :
            new CellKey(IndexLayer.Coarse, WorldConventions.PointCell(p.X, size), WorldConventions.PointCell(p.Z, size));
        Ok(cell == expectedCell && world.TryGetPublishedEntity(h, out var state) == !cold &&
            (cold || state.PoseVersion == version && state.X == p.X && state.Z == p.Z && state.RegisteredCells.Length > 0),
            label + ".registration");
        return version;
    }

    // 公开结果无法区分同格重挂或全场重判。只在测试侧检查前驱和最近判带批号。
    private static T EntryField<T>(PublicAoiWorld world, EntityHandle h, string field)
    {
        static object Read(object source, string name) =>
            source.GetType().GetField(name, BindingFlags.NonPublic | BindingFlags.Instance).GetValue(source);
        var entries = (Array)Read(Read(Read(world, "host"), "interest"), "entries");
        return (T)Read(entries.GetValue(h.Slot), field);
    }

    private static void PointIndexScenario(DeadlineProviderKind provider)
    {
        using var world = new PublicAoiWorld(new WorldSession(nextWorldId++, 1), provider, DefaultOptions());
        Ok(world.EnablePointInterest(true, coldGridRegistration: true), "index.enabled");
        ObserverHandle camera = world.RegisterObserver(Camera(0, 7));
        EntityHandle h = world.CreateMeasured(1, Point(-16));
        EntityHandle peer = world.CreatePoint(2, Point(-14), Box(1));
        Ok(camera != default && h != default && peer != default && world.Tick(0) == TickStatus.Published, "index.create");
        long version = CheckPoint(world, h, Point(-16), true, "index.negativeBoundary");
        Ok(EntryField<int>(world, h, "Previous") == peer.Slot, "index.sameBucket");
        long registrations = world.RegistrationScalarCount;
        long predictions = world.BoundaryPredictionCount;
        long router = world.LayerRouterVersion;
        Ok(world.SetPosition(h, Point(-13)) == WriteStatus.Queued && world.Tick(1) == TickStatus.Published, "index.sameCell");
        Ok(CheckPoint(world, h, Point(-13), true, "index.sameCell") == version + 1 &&
            EntryField<int>(world, h, "Previous") == peer.Slot, "index.noRelink");
        Ok(world.SetPointPositions(new[] { h, h }, new[] { Point(4), Point(16384) }, out int accepted) == WriteStatus.Queued &&
            accepted == 2 && world.Tick(2) == TickStatus.Published, "index.finalOnly");
        Ok(CheckPoint(world, h, Point(16384), true, "index.wideCell") == version + 2 &&
            world.RegistrationScalarCount == registrations && world.BoundaryPredictionCount == predictions &&
            world.LayerRouterVersion == router && !world.TryGetAppointment(h, out _) && !world.TryGetDynamicRoute(h, out _),
            "index.coldNoMaintenance");
        Ok(world.UpdateObserver(camera, Camera(-16, -9)) == WriteStatus.Queued && world.Tick(3) == TickStatus.Published &&
            world.GetState(camera, peer) == Zone.Visible && world.GetState(camera, h) == Zone.Hidden, "index.oldBucket");
        Ok(world.UpdateObserver(camera, Camera(16384, 16391)) == WriteStatus.Queued && world.Tick(4) == TickStatus.Published &&
            world.GetState(camera, h) == Zone.Visible && world.ObserverCount == 1, "index.cutToStationary");
        Ok(CheckPoint(world, h, Point(16384), false, "index.wake") == version + 2, "index.noSyntheticPose");
        CheckPoint(world, peer, Point(-14), true, "index.leave");
        Ok(world.Remove(h) == WriteStatus.Queued && world.Tick(5) == TickStatus.Published, "index.remove");
        EntityHandle reborn = world.CreateMeasured(1, Point(-double.Epsilon));
        Ok(reborn.Slot == h.Slot && reborn.Generation > h.Generation && world.Tick(6) == TickStatus.Published &&
            world.SetPosition(h, Point(4)) == WriteStatus.InvalidHandle && !world.TryReadAuthority(h, out _, out _, out _, out _),
            "index.generation");
        CheckPoint(world, reborn, Point(-double.Epsilon), true, "index.negativeSubnormal");
        Ok(world.UpdateObserver(camera, Camera(-7, -1)) == WriteStatus.Queued && world.Tick(7) == TickStatus.Published &&
            world.GetState(camera, reborn) == Zone.Visible && world.GetState(camera, h) == Zone.NotFound, "index.rebornVisible");
        Ok(world.Remove(peer) == WriteStatus.Queued && world.Tick(8) == TickStatus.Published &&
            !world.TryReadAuthority(peer, out _, out _, out _, out _), "index.removeCold");

        Ok(world.Remove(reborn) == WriteStatus.Queued, "index.stageReplacement");
        EntityHandle discarded = world.CreateMeasured(1, Point(4));
        Ok(discarded != default && world.TryFindById(1, out var committed) && committed == reborn &&
            world.SetPosition(reborn, Point(4)) == WriteStatus.InvalidHandle, "index.workingIsPrivate");
        world.AbortPending();
        Ok(world.SetPosition(discarded, Point(4)) == WriteStatus.InvalidHandle &&
            world.GetState(camera, reborn) == Zone.Visible, "index.abortReplacement");
        Ok(world.Remove(reborn) == WriteStatus.Queued, "index.retireForReuse");
        EntityHandle replacement = world.CreateMeasured(1, Point(76));
        Ok(replacement.Slot == reborn.Slot && replacement.Generation > discarded.Generation &&
            world.UpdateObserver(camera, Camera(72, 79)) == WriteStatus.Queued && world.Tick(9) == TickStatus.Published &&
            world.GetState(camera, replacement) == Zone.Visible && world.GetState(camera, reborn) == Zone.NotFound,
            "index.sameFrameReplacement");
        const double Limit = 2147483648d * 8;
        Ok(world.SetPosition(replacement, Point(Limit - .75)) == WriteStatus.InvalidInput &&
            world.SetPosition(replacement, Point(-Limit + .75)) == WriteStatus.Queued &&
            world.Tick(10) == TickStatus.Published, "index.closedBounds");
        CheckPoint(world, replacement, Point(-Limit + .75), true, "index.minimumCell");
        Ok(world.UpdateObserver(camera, Camera(-Limit, -Limit + 7)) == WriteStatus.Queued &&
            world.Tick(11) == TickStatus.Published && world.GetState(camera, replacement) == Zone.Visible, "index.minimumCut");
    }

    private static void PointBandScenario(DeadlineProviderKind provider)
    {
        using var world = new PublicAoiWorld(new WorldSession(nextWorldId++, 1), provider, DefaultOptions());
        Ok(world.EnablePointInterest(true), "bands.defaultMode");
        ObserverHandle camera = world.RegisterObserver(Camera(1, 29));
        EntityHandle edge = world.CreateMeasured(10, Point(30.625));
        EntityHandle inside = world.CreateMeasured(11, Point(12));
        EntityHandle remote = world.CreateMeasured(12, Point(1000));
        EntityHandle playerSide = world.CreateMeasured(13, Point(-16, -8));
        EntityHandle outside = world.CreateMeasured(14, Point(-16.125, -8));
        world.Tick(0);
        long edgeVersion = CheckPoint(world, edge, Point(30.625), true, "bands.outside");
        long insideStamp = EntryField<long>(world, inside, "ClassifiedAt");
        long remoteStamp = EntryField<long>(world, remote, "ClassifiedAt");
        Ok(world.UpdateObserver(camera, Camera(1, 29.125)) == WriteStatus.Queued &&
            world.Tick(1) == TickStatus.Published && world.GetState(camera, edge) == Zone.Visible, "bands.closedEdgeSameCell");
        Ok(CheckPoint(world, edge, Point(30.625), false, "bands.enter") == edgeVersion &&
            EntryField<long>(world, inside, "ClassifiedAt") == insideStamp &&
            EntryField<long>(world, remote, "ClassifiedAt") == remoteStamp, "bands.onlyChangedEdge");
        Ok(world.SetPlayerPosition(Point(-.1, 0)) == WriteStatus.Queued &&
            world.UpdateObserver(camera, Camera(1, 29)) == WriteStatus.Queued && world.Tick(2) == TickStatus.Published,
            "bands.cameraAndPlayer");
        CheckPoint(world, edge, Point(30.625), true, "bands.edgeLeave");
        CheckPoint(world, playerSide, Point(-16, -8), false, "bands.playerCorner");
        CheckPoint(world, outside, Point(-16.125, -8), true, "bands.outsideNine");
        Ok(world.ObserverCount == 1 && world.GetState(camera, playerSide) == Zone.Hidden &&
            world.GetState(camera, inside) == Zone.Visible, "bands.noSyntheticObserver");
        Ok(world.SetPlayerPosition(Point(double.NaN)) == WriteStatus.InvalidInput &&
            world.SetPlayerPosition(null) == WriteStatus.Queued && world.SetPosition(playerSide, Point(5)) == WriteStatus.Queued &&
            world.UpdateObserver(camera, Camera(990, 1007)) == WriteStatus.Queued && world.Tick(2) == TickStatus.Unchanged,
            "bands.repeatedTick");
        world.AbortPending();
        Ok(world.PendingStagedCount == 0 && world.Tick(3) == TickStatus.Unchanged, "bands.abort");
        CheckPoint(world, playerSide, Point(-16, -8), false, "bands.abortKeepsOld");
        long registrations = world.RegistrationScalarCount;
        int enters = 0;
        world.Changed += (observer, _, changes) =>
        {
            foreach (ZoneChange change in changes)
            {
                if (observer == camera && change.Entity == edge && change.New == Zone.Visible)
                {
                    enters++;
                }
            }
        };
        Ok(world.SetPlayerPosition(Point(996)) == WriteStatus.Queued && world.SetPosition(edge, Point(996)) == WriteStatus.Queued &&
            world.SetPosition(edge, Point(999)) == WriteStatus.Queued && world.UpdateObserver(camera, Camera(992, 1007)) == WriteStatus.Queued &&
            world.Tick(4) == TickStatus.Published && enters == 1, "bands.simultaneousSingleEnter");
        Ok(CheckPoint(world, edge, Point(999), false, "bands.coalesced") == edgeVersion + 1, "bands.onePose");
        Ok(world.RegistrationScalarCount == registrations + 2 && world.GetState(camera, remote) == Zone.Visible,
            "bands.oneRegistrationEachForMovingAndStationary");
        CheckPoint(world, playerSide, Point(-16, -8), true, "bands.playerLeft");
        Ok(world.OfferPointMotion(edge, Plan(5, 0, 200, 1)) == WriteStatus.Queued &&
            world.Tick(5) == TickStatus.Published, "bands.offerPlan");
        Ok(world.TryGetAppointment(edge, out var ticket) && world.TryGetCertificate(edge, out _), "bands.hotPlan");
        Ok(world.UpdateObserver(camera, Camera(1, 7)) == WriteStatus.Queued && world.Tick(6) == TickStatus.Published &&
            world.TryGetAppointment(edge, out var retained) && retained == ticket, "bands.overlapKeepsTicket");
        long rechecks = world.RecheckCount;
        Ok(world.SetPlayerPosition(null) == WriteStatus.Queued && world.Tick(7) == TickStatus.Published &&
            !world.TryGetAppointment(edge, out _) && !world.TryGetCertificate(edge, out _) &&
            world.RecheckCount == rechecks, "bands.playerOnlyExitRetiresPlan");
        CheckPoint(world, edge, Point(999), true, "bands.park");
        Ok(world.UpdateObserver(camera, Camera(992, 1007)) == WriteStatus.Queued && world.Tick(8) == TickStatus.Published &&
            world.TryGetPublishedEntity(edge, out var state) && !state.HasPlan && !world.TryGetAppointment(edge, out _),
            "bands.noStaleTicket");

        Ok(world.SetPosition(edge, Point(1004)) == WriteStatus.Queued && world.Tick(9) == TickStatus.Published,
            "bands.hotCross");
        CheckPoint(world, edge, Point(1004), false, "bands.hotCross");
        Ok(world.UpdateObserver(camera, Camera(992, 999)) == WriteStatus.Queued &&
            world.Tick(10) == TickStatus.Published, "bands.shrink");
        CheckPoint(world, edge, Point(1004), true, "bands.hotIndexMoved");
        Ok(world.SetPosition(edge, Point(7.1)) == WriteStatus.Queued &&
            world.OfferPointMotion(edge, Plan(5, 0, 200, 2)) == WriteStatus.Queued &&
            world.UpdateObserver(camera, Camera(0, 7)) == WriteStatus.Queued && world.Tick(11) == TickStatus.Published &&
            world.TryGetAppointment(edge, out var resumed) && resumed.MotionRevision == 2, "bands.orderedWakeAndPlan");
        Ok(world.SetPosition(edge, Point(80)) == WriteStatus.Queued && world.Tick(12) == TickStatus.Published &&
            !world.TryGetAppointment(edge, out _) && !world.TryGetCertificate(edge, out _), "bands.movingExitCancelsPlan");
        CheckPoint(world, edge, Point(80), true, "bands.movingExit");
        Ok(world.SetPlayerPosition(Point(80)) == WriteStatus.Queued && world.Tick(13) == TickStatus.Published,
            "bands.playerOnlyEntry");
        CheckPoint(world, edge, Point(80), false, "bands.stationaryByPlayer");
        Ok(world.SetPlayerPosition(Point(4)) == WriteStatus.Queued && world.SetPlayerPosition(Point(81)) == WriteStatus.Queued &&
            world.Tick(14) == TickStatus.Unchanged, "bands.playerFinalSameCell");
        var split = new ViewSpec(new ViewRect(-7, 1, -1, 7), new ViewRect(9, 1, 15, 7));
        Ok(world.SetPlayerPosition(null) == WriteStatus.Queued && world.UpdateObserver(camera, split) == WriteStatus.Queued &&
            world.Tick(15) == TickStatus.Published && world.GetState(camera, inside) == Zone.Preload, "bands.disjointPreload");
        var bucket = new EntityHandle[2];
        Ok(world.ReadPublishedCell(Key(IndexLayer.Coarse, 1, 0), bucket).Written == 1 && bucket[0] == inside,
            "bands.preloadBucket");
        ExpectThrows<InvalidOperationException>(() => world.ReadPublishedCell(Key(IndexLayer.Coarse, 0, 0), bucket),
            "bands.gapIsNotSubscribed");
        Ok(world.RemoveObserver(camera) == WriteStatus.Queued && world.Tick(16) == TickStatus.Published &&
            world.ObserverCount == 0, "bands.removeLastObserver");
        CheckPoint(world, inside, Point(12), true, "bands.emptyUnion");
    }

    private static void PointGridWidthScenario(DeadlineProviderKind provider)
    {
        foreach (var (size, guard, margin) in new[]
        {
            (5d, 1d, .25), (8d, 2d, .25), (8d, 1d, .5), (10d, 1.5, .5), (20d, 2d, 1d), (100d, 1d, 0d)
        })
        {
            string tag = $"grid.{size}.guard{guard}.margin{margin}";
            var options = new DeadlineHostOptions { CellWidth = size, SafetyMargin = margin };
            using var world = new PublicAoiWorld(new WorldSession(nextWorldId++, 1), provider, options);
            if (size != 8 || margin != .25)
            {
                Ok(!world.EnableMeasuredInterest(true), tag + ".noCompactCodec");
            }
            Ok(world.EnablePointInterest(true, guard, coldGridRegistration: true), tag + ".enable");
            IAoiWorld input = world;
            IAoiPlayerPositionInput player = (IAoiPlayerPositionInput)input;
            double right = 6 * size + 2;
            ObserverHandle camera = input.RegisterObserver(Camera(right - 1, right - .125));
            Position edgePoint = Point(right + guard + .5);
            Position cornerPoint = Point(-3 * size, -3 * size);
            EntityHandle edge = world.CreateMeasured(1, edgePoint);
            EntityHandle corner = world.CreateMeasured(2, cornerPoint);
            EntityHandle outside = world.CreateMeasured(3, Point(0, -size));
            EntityHandle mover = world.CreateMeasured(4, Point(4 * size + 1));
            Ok(camera != default && input.Tick(0) == TickStatus.Published, tag + ".cameraOnly");
            CheckPoint(world, edge, edgePoint, true, tag + ".beforeEdge", size);
            long version = CheckPoint(world, corner, cornerPoint, true, tag + ".beforePlayer", size);
            long registrations = world.RegistrationScalarCount;
            long predictions = world.BoundaryPredictionCount;
            Position target = Point(-5 * size + 2);
            Ok(input.SetPosition(mover, Point(4 * size + 1.5)) == WriteStatus.Queued && input.Tick(1) == TickStatus.Published &&
                world.SetPointPositions(new[] { mover, mover }, new[] { edgePoint, target }, out int count) == WriteStatus.Queued &&
                count == 2 && input.Tick(2) == TickStatus.Published && world.RegistrationScalarCount == registrations &&
                world.BoundaryPredictionCount == predictions && !world.TryGetAppointment(mover, out _) &&
                !world.TryGetDynamicRoute(mover, out _), tag + ".coldSameAndCross");
            CheckPoint(world, mover, target, true, tag + ".negativeCell", size);

            long stamp = EntryField<long>(world, mover, "ClassifiedAt");
            Ok(player.SetPlayerPosition(Point(-size - .25, -size - .25)) == WriteStatus.Queued &&
                input.UpdateObserver(camera, Camera(right - 1, right)) == WriteStatus.Queued &&
                input.Tick(3) == TickStatus.Published && world.ObserverCount == 1 &&
                EntryField<long>(world, mover, "ClassifiedAt") == stamp, tag + ".unionDelta");
            Ok(CheckPoint(world, corner, cornerPoint, false, tag + ".inclusiveLower", size) == version &&
                input.GetState(camera, corner) == Zone.Hidden, tag + ".stationaryPlayerEntry");
            CheckPoint(world, outside, Point(0, -size), true, tag + ".exclusiveUpper", size);
            CheckPoint(world, edge, edgePoint, false, tag + ".closedCameraEdge", size);
            Ok(player.SetPlayerPosition(Point(-size - .5, -size - .5)) == WriteStatus.Queued &&
                input.Tick(4) == TickStatus.Unchanged, tag + ".samePlayerCell");
            Ok(input.UpdateObserver(camera, Camera(target.X - 1, target.X + 1)) == WriteStatus.Queued &&
                input.Tick(5) == TickStatus.Published && input.GetState(camera, mover) == Zone.Visible, tag + ".stationaryCut");
            CheckPoint(world, corner, cornerPoint, false, tag + ".playerRetained", size);
            CheckPoint(world, edge, edgePoint, true, tag + ".cameraExit", size);

            // 稳定镜头下的热移动同时覆盖八米专用分支和其他配置的正常登记回退。
            Ok(input.SetPosition(mover, Point(target.X + .125)) == WriteStatus.Queued &&
                input.Tick(6) == TickStatus.Published && world.TryGetPublishedEntity(mover, out var hot) &&
                hot.X == target.X + .125 && hot.RegisteredCells.Length == 1 &&
                hot.RegisteredCells[0] == Key(IndexLayer.Coarse, -5, 0), tag + ".stableHotGrid");
            double limit = (int.MaxValue + 1d) * size;
            Position minimum = Point(-limit + .5 + margin);
            Position maximum = Point(limit - 1 - margin);
            EntityHandle far = world.CreateMeasured(5, maximum);
            Ok(player.SetPlayerPosition(Point(limit)) == WriteStatus.InvalidInput &&
                player.SetPlayerPosition(Point(-limit)) == WriteStatus.Queued &&
                input.SetPosition(corner, Point(limit - .5 - margin)) == WriteStatus.InvalidInput &&
                input.SetPosition(corner, minimum) == WriteStatus.Queued && input.Tick(7) == TickStatus.Published,
                tag + ".checkedExtremes");
            CheckPoint(world, corner, minimum, false, tag + ".minimumCell", size);
            CheckPoint(world, far, maximum, true, tag + ".beforeMaximum", size);
            Ok(player.SetPlayerPosition(Point(Math.BitDecrement(limit))) == WriteStatus.Queued &&
                input.Tick(8) == TickStatus.Published, tag + ".maximumPlayerCell");
            CheckPoint(world, far, maximum, false, tag + ".stationaryMaximum", size);
            CheckPoint(world, corner, minimum, true, tag + ".leaveMinimum", size);
        }

        // 5.2 米时，第三条格线的前一个 double 已属第 3 格，第七条格线的舍入乘积仍属第 6 格。
        const double Width = 5.2;
        using (var fractional = new PublicAoiWorld(new WorldSession(nextWorldId++, 1), provider,
            new DeadlineHostOptions { CellWidth = Width }))
        {
            Ok(fractional.EnablePointInterest(true), "grid.fractional");
            Position point = Point(Math.BitDecrement(3 * Width), 7 * Width);
            EntityHandle h = fractional.CreateMeasured(1, point);
            Ok(fractional.Tick(0) == TickStatus.Published &&
                fractional.SetPlayerPosition(Point(4.5 * Width, 5.5 * Width)) == WriteStatus.Queued &&
                fractional.Tick(1) == TickStatus.Published, "grid.fractionalEntry");
            CheckPoint(fractional, h, point, false, "grid.roundedHalfOpen", Width);
        }

        using var legacy = new PublicAoiWorld(new WorldSession(nextWorldId++, 1), provider, DefaultOptions());
        Ok(legacy.EnableMeasuredInterest(true), "grid.legacyEnabled");
        EntityHandle sample = legacy.CreateMeasured(1, Point(-16));
        Ok(legacy.Tick(0) == TickStatus.Published && legacy.SetPosition(sample, Point(-8)) == WriteStatus.Queued &&
            legacy.Tick(1) == TickStatus.Published && legacy.TryReadAuthority(sample, out Position actual, out _,
                out CellKey? cell, out bool cold) && cold && actual == Point(-8) && cell == Key(IndexLayer.Coarse, -1, 0),
            "grid.legacyCompactCross");
        ObserverHandle view = legacy.RegisterObserver(Camera(-7, -1));
        Ok(legacy.Tick(2) == TickStatus.Published && legacy.GetState(view, sample) == Zone.Visible &&
            legacy.TryGetPublishedEntity(sample, out var state) && state.RegisteredCells.Length == 2, "grid.legacyExpand");
    }

    private static void PointShapeScenario(DeadlineProviderKind provider)
    {
        using var world = new PublicAoiWorld(new WorldSession(nextWorldId++, 1), provider, DefaultOptions());
        Ok(world.EnablePointInterest(true), "shape.enabled");
        ObserverHandle camera = world.RegisterObserver(Camera(100, 107));
        EntityHandle offset = world.CreatePoint(20, Point(44), OffsetBox(-40, 0, 0, 2, 1, 2));
        EntityHandle large = world.Create(21, Point(28), Box(2));
        world.Tick(0);
        CheckPoint(world, offset, Point(44), true, "shape.offsetCold");
        Ok(world.SetShape(large, Box(48)) == WriteStatus.Queued && world.SetOrientation(large, new Rotation(0, 1, 0, 0)) ==
            WriteStatus.Queued && world.Tick(1) == TickStatus.Published, "shape.resizeAndRotate");
        CheckPoint(world, large, Point(28), true, "shape.largeCold");
        Ok(world.UpdateObserver(camera, Camera(1, 7)) == WriteStatus.Queued && world.Tick(2) == TickStatus.Published &&
            world.GetState(camera, offset) == Zone.Visible && world.GetState(camera, large) == Zone.Visible, "shape.offCenterWake");
        Ok(world.TryGetPublishedEntity(large, out var state) && state.Shape == Box(48) &&
            state.Orientation == new Rotation(0, 1, 0, 0), "shape.realTransform");
        Ok(world.QueueReturnRegion(true) == WriteStatus.Queued && world.UpdateObserver(camera, Camera(100, 107)) == WriteStatus.Queued &&
            world.Tick(3) == TickStatus.Published, "shape.lockAndCut");
        CheckPoint(world, offset, Point(44), true, "shape.hiddenAtOrigin");
        Ok(world.QueueReturnRegion(false) == WriteStatus.Queued && world.UpdateObserver(camera, Camera(1, 7)) == WriteStatus.Queued &&
            world.Tick(4) == TickStatus.Published && world.GetState(camera, offset) == Zone.Visible, "shape.return");
    }
}
#endif

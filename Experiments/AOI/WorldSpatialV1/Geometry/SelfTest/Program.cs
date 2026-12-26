using System;
using WorldSpatial.V1.Contracts;
using WorldSpatial.V1.Geometry;
using WorldSpatial.V1.Ports;

/// <summary>作者的几何正反自测：核对参考几何、按需 B 共享/修订失效/计数与静态原形占格；不替代独立测试。</summary>
internal static class Program
{
    private static int checks;
    private static readonly WorldSession testWorld = new WorldSession(101, 202);
    private static readonly EntityHandle testEntity = new EntityHandle(testWorld, 3, 7);
    private static readonly Rotation quarterY = new Rotation(0, Math.Sqrt(0.5), 0, Math.Sqrt(0.5));

    private static int Main()
    {
        try
        {
            ReferenceGeometry();
            WorldBoundsSemantics();
            ScalarOnlyNoBody();
            SharedBodyAndRevisions();
            OnDemandSharingAndCounts();
            StaticSphereOccupancy();
            StaticConcaveMesh();
            StaticPlanarMesh();
            NegativeInputs();
            Console.WriteLine("A05 SelfTest PASS: " + checks + " checks");
            return 0;
        }
        catch (Exception exception)
        {
            Console.Error.WriteLine("A05 SelfTest FAIL: " + exception.Message);
            return 1;
        }
    }

    private static void ReferenceGeometry()
    {
        ShapeConfig offsetBox = new ShapeConfig(ShapeKind.Box, new Position(1, 0, 0), new Position(2, 1, 2), 0, 0);
        Position origin = new Position(10, 0, 0);
        NearPosition(ShapeGeometry.WorldCenter(offsetBox, origin, quarterY), new Position(10, 0, -1), "contract local center rotation");
        WorldBounds bounds = ShapeGeometry.ComputeBounds(offsetBox, origin, quarterY);
        NearBounds(bounds, 9, -0.5, -2, 11, 0.5, 0, "rotated offset box bounds");
        Expect(ShapeGeometry.ContainsPoint(offsetBox, origin, quarterY, new Position(10.9, 0, -1)), "rotated box inside");
        Expect(!ShapeGeometry.ContainsPoint(offsetBox, origin, quarterY, new Position(11.1, 0, -1)), "rotated box outside");
        Expect(ShapeGeometry.ContainsPoint(offsetBox, origin, quarterY, new Position(10, 0.49, -1.9)), "rotated box inside offset axis");
        Expect(!ShapeGeometry.ContainsPoint(offsetBox, origin, quarterY, new Position(10, 0.6, -1.9)), "rotated box outside height");

        ShapeConfig sphere = new ShapeConfig(ShapeKind.Sphere, default, default, 2.5, 0);
        NearBounds(ShapeGeometry.ComputeBounds(sphere, default, Rotation.Identity), -2.5, -2.5, -2.5, 2.5, 2.5, 2.5, "sphere bounds");
        Expect(ShapeGeometry.ContainsPoint(sphere, default, Rotation.Identity, new Position(2.5, 0, 0)), "sphere closed boundary");
        Expect(!ShapeGeometry.ContainsPoint(sphere, default, Rotation.Identity, new Position(2.6, 0, 0)), "sphere outside");
        Expect(ShapeGeometry.IntersectsBounds(sphere, default, Rotation.Identity, new WorldBounds(2.4, -0.1, -0.1, 2.6, 0.1, 0.1)), "sphere touches bounds");
        Expect(!ShapeGeometry.IntersectsBounds(sphere, default, Rotation.Identity, new WorldBounds(2.6, -0.1, -0.1, 3.0, 0.1, 0.1)), "sphere misses bounds");

        ShapeConfig capsule = new ShapeConfig(ShapeKind.Capsule, default, default, 0.5, 3);
        Position capsuleOrigin = new Position(1, 2, 3);
        NearBounds(ShapeGeometry.ComputeBounds(capsule, capsuleOrigin, Rotation.Identity), 0.5, 0.5, 2.5, 1.5, 3.5, 3.5, "capsule bounds");
        Expect(ShapeGeometry.ContainsPoint(capsule, capsuleOrigin, Rotation.Identity, new Position(1.4, 2, 3)), "capsule side inside");
        Expect(ShapeGeometry.ContainsPoint(capsule, capsuleOrigin, Rotation.Identity, new Position(1, 3.4, 3)), "capsule cap inside");
        Expect(!ShapeGeometry.ContainsPoint(capsule, capsuleOrigin, Rotation.Identity, new Position(1, 3.6, 3)), "capsule cap outside");
        Rotation quarterZ = new Rotation(0, 0, Math.Sqrt(0.5), Math.Sqrt(0.5));
        NearBounds(ShapeGeometry.ComputeBounds(capsule, capsuleOrigin, quarterZ), -0.5, 1.5, 2.5, 2.5, 2.5, 3.5, "rotated capsule bounds");
        Expect(ShapeGeometry.IntersectsBounds(capsule, capsuleOrigin, quarterZ, new WorldBounds(2.4, 1.9, 2.9, 2.6, 2.1, 3.1)), "rotated capsule bounds overlap");
        Expect(!ShapeGeometry.IntersectsBounds(capsule, capsuleOrigin, quarterZ, new WorldBounds(-0.7, 1.9, 2.9, -0.6, 2.1, 3.1)), "rotated capsule bounds miss");

        ShapeConfig diamond = new ShapeConfig(ShapeKind.Box, default, new Position(2, 1, 2), 0, 0);
        Rotation eighthTurn = new Rotation(0, Math.Sin(Math.PI / 8), 0, Math.Cos(Math.PI / 8));
        Expect(ShapeGeometry.IntersectsBounds(diamond, default, eighthTurn, new WorldBounds(1.39, -0.1, -0.1, 1.41, 0.1, 0.1)), "rotated box tip overlap");
        Expect(!ShapeGeometry.IntersectsBounds(diamond, default, eighthTurn, new WorldBounds(1.45, -0.1, -0.1, 1.47, 0.1, 0.1)), "rotated box tip separation");
        Expect(ShapeGeometry.IntersectsBounds(diamond, default, eighthTurn, new WorldBounds(-0.1, -0.1, 1.39, 0.1, 0.1, 1.41)), "rotated box other tip overlap");
        Expect(!ShapeGeometry.IntersectsBounds(diamond, default, eighthTurn, new WorldBounds(-0.1, -0.1, 1.45, 0.1, 0.1, 1.47)), "rotated box other tip separation");
        Console.WriteLine("evidence reference: contract center, sphere, capsule, rotated box OK");
    }

    private static void WorldBoundsSemantics()
    {
        WorldBounds named = new WorldBounds(minX: 1, minY: 2, minZ: 3, maxX: 4, maxY: 5, maxZ: 6);
        Expect(named.IsValid
            && named.MinX == 1 && named.MinY == 2 && named.MinZ == 3
            && named.MaxX == 4 && named.MaxY == 5 && named.MaxZ == 6, "WorldBounds named constructor camelCase and PascalCase properties");
        var (minX, minY, minZ, maxX, maxY, maxZ) = named;
        Expect(minX == 1 && minY == 2 && minZ == 3 && maxX == 4 && maxY == 5 && maxZ == 6, "WorldBounds deconstruction values");
        WorldBounds changed = named with { MaxY = 9 };
        Expect(changed.MaxY == 9 && named.MaxY == 5 && changed.IsValid, "WorldBounds with revision preserves original");
        WorldBounds same = new WorldBounds(1, 2, 3, 4, 5, 6);
        Expect(named == same && named.Equals(same) && named.GetHashCode() == same.GetHashCode(), "WorldBounds value equality and hash");
        Expect(named != changed, "WorldBounds value inequality");
        WorldBounds collapsed = new WorldBounds(0, 0, 0, 0, 0, 0);
        Expect(collapsed.IsValid && collapsed.Contains(default(Position)) && collapsed.SizeX == 0, "WorldBounds zero size degenerate valid");
        NearBounds(named.Expand(1), 0, 1, 2, 5, 6, 7, "WorldBounds expand keeps properties");
        Console.WriteLine("evidence world-bounds: named-ctor=ok deconstruct=ok with=ok equality=ok");
    }

    private static void ScalarOnlyNoBody()
    {
        ShapeConfig offsetBox = new ShapeConfig(ShapeKind.Box, new Position(1, 0, 0), new Position(2, 1, 2), 0, 0);
        OnDemandGeometry geometry = new OnDemandGeometry();
        for (int i = 0; i < 5; i++)
        {
            RealPose pose = new RealPose(testEntity, new Position(10 + i * 2, 1, -3), quarterY, 100 + i, 5);
            RegistrationExtent extent = geometry.ComputeRegistrationExtent(pose, offsetBox, 0.25);
            Expect(extent.Version == new GeometryVersionKey(testEntity, 100 + i, 5), "scalar version stamp");
            (Position[] corners, WorldBounds tight) = BoxCornerBounds(offsetBox, pose.Position, quarterY);
            foreach (Position corner in corners)
            {
                Expect(extent.Bounds.Contains(corner), "scalar bounds contain real box corner");
            }
            NearBounds(extent.Bounds, tight.MinX - 0.25, tight.MinY - 0.25, tight.MinZ - 0.25,
                tight.MaxX + 0.25, tight.MaxY + 0.25, tight.MaxZ + 0.25, "scalar conservative expanded box");
        }
        Expect(geometry.BodyBuildCount == 0, "scalar path body builds remain zero");
        Expect(geometry.BodyReuseCount == 0, "scalar path does not reuse body");
        Expect(geometry.BodyInvalidationCount == 0, "scalar path does not invalidate body");
        Expect(geometry.CachedBodyCount == 0, "scalar path caches no body");
        Expect(geometry.RegistrationScalarCount == 5, "scalar count");
        Console.WriteLine("evidence scalar-only: bodyBuilds=0 cachedBodies=0 scalarCount=5");
    }

    private static void SharedBodyAndRevisions()
    {
        ShapeConfig offsetBox = new ShapeConfig(ShapeKind.Box, new Position(1, 0, 0), new Position(2, 1, 2), 0, 0);
        OnDemandGeometry geometry = new OnDemandGeometry();
        RealPose pose = new RealPose(testEntity, new Position(10, 0, 0), quarterY, 1, 1);
        BodyGeometry first = geometry.GetBody(pose, offsetBox);
        BodyGeometry second = geometry.GetBody(pose, offsetBox);
        Expect(ReferenceEquals(first, second), "same revision shares body");
        Expect(geometry.BodyBuildCount == 1, "shared body builds once");
        Expect(geometry.BodyReuseCount == 1, "shared body reuse count");
        Expect(geometry.BodyInvalidationCount == 0, "no invalidation before revision");
        Expect(geometry.CachedBodyCount == 1, "one cached body");
        Expect(first.Version == new GeometryVersionKey(testEntity, 1, 1), "body version key");
        NearPosition(first.WorldCenter, new Position(10, 0, -1), "body world center");
        NearPosition(first.AxisX, new Position(0, 0, -1), "body axis X");
        NearPosition(first.AxisY, new Position(0, 1, 0), "body axis Y");
        NearPosition(first.AxisZ, new Position(1, 0, 0), "body axis Z");
        NearBounds(first.Bounds, 9, -0.5, -2, 11, 0.5, 0, "body tight bounds");
        Expect(first.ContainsPoint(new Position(10.9, 0, -1)), "body contains rotated point");
        Expect(!first.ContainsPoint(new Position(11.1, 0, -1)), "body excludes rotated outside point");
        Expect(first.IntersectsBounds(new WorldBounds(9.9, -0.1, -1.1, 10.1, 0.1, -0.9)), "body bounds overlap");
        Expect(!first.IntersectsBounds(new WorldBounds(20, -0.1, -0.1, 20.2, 0.1, 0.1)), "body bounds miss");

        RealPose turned = pose with { Orientation = Rotation.Identity, PoseVersion = 2 };
        BodyGeometry turnedBody = geometry.GetBody(turned, offsetBox);
        Expect(!ReferenceEquals(first, turnedBody), "pose revision replaces body");
        Expect(geometry.BodyBuildCount == 2, "pose revision builds new body");
        Expect(geometry.BodyReuseCount == 1, "pose revision does not reuse");
        Expect(geometry.BodyInvalidationCount == 1, "pose revision invalidates old");
        Expect(geometry.CachedBodyCount == 1, "pose revision keeps one entry");
        Expect(turnedBody.Version == new GeometryVersionKey(testEntity, 2, 1), "turned version key");
        NearPosition(turnedBody.WorldCenter, new Position(11, 0, 0), "turned world center");
        NearBounds(turnedBody.Bounds, 10, -0.5, -1, 12, 0.5, 1, "turned bounds");

        ShapeConfig bigger = offsetBox with { Size = new Position(4, 2, 2) };
        RealPose resized = turned with { ShapeVersion = 2 };
        BodyGeometry resizedBody = geometry.GetBody(resized, bigger);
        Expect(!ReferenceEquals(turnedBody, resizedBody), "shape revision replaces body");
        Expect(geometry.BodyBuildCount == 3, "shape revision builds new body");
        Expect(geometry.BodyInvalidationCount == 2, "shape revision invalidates old");
        NearBounds(resizedBody.Bounds, 9, -1, -1, 13, 1, 1, "resized bounds");

        RealPose sameVersionDifferentShape = resized with { ShapeVersion = 3 };
        BodyGeometry latest = geometry.GetBody(sameVersionDifferentShape, bigger);
        Expect(!ReferenceEquals(resizedBody, latest), "new shape version builds new body");
        Expect(geometry.BodyBuildCount == 4 && geometry.BodyInvalidationCount == 3, "counters track revisions");
        Expect(geometry.Invalidate(testEntity), "explicit invalidate existing body");
        Expect(!geometry.Invalidate(testEntity), "explicit invalidate absent body");
        Expect(geometry.CachedBodyCount == 0, "invalidated cache empty");
        Expect(geometry.BodyInvalidationCount == 4, "explicit invalidation count");
        BodyGeometry rebuilt = geometry.GetBody(sameVersionDifferentShape, bigger);
        Expect(!ReferenceEquals(latest, rebuilt), "rebuilt body after invalidate is new instance");
        Expect(geometry.BodyBuildCount == 5, "rebuild increments build count");
        Console.WriteLine("evidence shared-revision: sharedBuilds=1 poseRebuild=2 shapeRebuild=3 invalidationTracked=4 rebuild=5");

        OnDemandGeometry contentGeometry = new OnDemandGeometry();
        RealPose contentPose = new RealPose(testEntity, new Position(10, 0, 0), quarterY, 7, 9);
        BodyGeometry small = contentGeometry.GetBody(contentPose, offsetBox);
        BodyGeometry contentChanged = contentGeometry.GetBody(contentPose, bigger);
        Expect(!ReferenceEquals(small, contentChanged), "shape content change invalidates despite equal version stamp");
        Expect(contentGeometry.BodyBuildCount == 2 && contentGeometry.BodyInvalidationCount == 1, "content change counters");

        OnDemandGeometry spawnGeometry = new OnDemandGeometry();
        BodyGeometry oldLife = spawnGeometry.GetBody(contentPose, offsetBox);
        EntityHandle spawn = new EntityHandle(testWorld, testEntity.Slot, testEntity.Generation + 1);
        BodyGeometry newLife = spawnGeometry.GetBody(contentPose with { Owner = spawn }, offsetBox);
        Expect(!ReferenceEquals(oldLife, newLife), "respawn generation does not share old body");
        Expect(newLife.Owner == spawn && oldLife.Owner == testEntity, "generation identities kept separate");
        Expect(spawnGeometry.BodyBuildCount == 2 && spawnGeometry.CachedBodyCount == 2, "separate generations cached separately");
    }

    private static void OnDemandSharingAndCounts()
    {
        ShapeConfig capsule = new ShapeConfig(ShapeKind.Capsule, new Position(0.2, 0, 0), default, 0.5, 3);
        OnDemandGeometry geometry = new OnDemandGeometry();
        RealPose current = new RealPose(testEntity, new Position(4, 2, -4), quarterY, 41, 12);
        for (int frame = 0; frame < 4; frame++)
        {
            RealPose scalarPose = current with { Position = new Position(4 + frame, 2, -4), PoseVersion = 38 + frame };
            geometry.ComputeRegistrationExtent(scalarPose, capsule, 0.1);
        }
        Expect(geometry.BodyBuildCount == 0 && geometry.RegistrationScalarCount == 4, "four ordinary frames build no body");
        EntityHandle far = new EntityHandle(testWorld, 9, 1);
        geometry.ComputeRegistrationExtent(new RealPose(far, new Position(500, 0, 500), Rotation.Identity, 1, 1), capsule, 0.2);
        Expect(geometry.BodyBuildCount == 0 && geometry.CachedBodyCount == 0, "far scalar frame builds no body");

        BodyGeometry observerA = geometry.GetBody(current, capsule);
        BodyGeometry observerB = geometry.GetBody(current, capsule);
        Expect(ReferenceEquals(observerA, observerB), "two observers share same geometry version");
        Expect(geometry.BodyBuildCount == 1 && geometry.BodyReuseCount == 1, "one build and one reuse for two observers");
        Expect(geometry.RegistrationScalarCount == 5, "scalar count unchanged by precise fetch");
        Expect(geometry.CachedBodyCount == 1, "only demanded entity cached");
        Expect(observerA.IntersectsBounds(new WorldBounds(3.5, 1, -4.5, 4.5, 3, -3.5)), "observer body intersects test box");
        Expect(!observerA.IntersectsBounds(new WorldBounds(100, 0, 100, 101, 1, 101)), "observer body misses far box");
        Expect(geometry.BodyBuildCount == 1 && geometry.BodyReuseCount == 1, "queries do not rebuild body");
        Console.WriteLine("evidence on-demand: ordinaryScalars=5 bodyBuilds=0 preciseBuilds=1 reuses=1 farBuilds=0");
    }

    private static void StaticSphereOccupancy()
    {
        StaticEntity entity = new StaticEntity(1, new Position(12, 0, 12), new ShapeConfig(ShapeKind.Sphere, default, default, 5, 0));
        BakedCell[] baked = new BakedCell[]
        {
            new BakedCell(1, 1),
            new BakedCell(0, 1),
            new BakedCell(2, 1),
            new BakedCell(1, 0),
            new BakedCell(1, 2),
            new BakedCell(1, 1)
        };
        StaticGeometry sphere = new StaticGeometry(entity, baked, Array.Empty<Position>(), Array.Empty<int>());
        Expect(!sphere.HasOriginalMesh, "analytic static sphere has no mesh");
        Expect(sphere.OccupiedCells.Length == 5, "sphere baked cells deduplicated keep five cells");
        NearBounds(sphere.Bounds, 7, -5, 7, 17, 5, 17, "static sphere tight bounds");
        Expect(sphere.ContainsPoint(new Position(12, 0, 12)), "static sphere center inside");
        Expect(sphere.ContainsPoint(new Position(12, 0, 17)), "static sphere closed boundary");
        Expect(!sphere.ContainsPoint(new Position(12, 0, 17.01)), "static sphere outside");
        int hitCells = 0;
        for (int x = 0; x <= 2; x++)
        {
            for (int z = 0; z <= 2; z++)
            {
                WorldBounds cellBounds = new WorldBounds(x * 8, -1, z * 8, (x + 1) * 8, 1, (z + 1) * 8);
                bool expected = (x == 1 || z == 1);
                bool actual = sphere.IntersectsBounds(cellBounds);
                Expect(actual == expected, "static sphere cell intersection at " + x + "," + z);
                Expect(sphere.Occupies(new BakedCell(x, z)) == expected, "static sphere baked occupancy at " + x + "," + z);
                if (actual)
                {
                    hitCells++;
                }
            }
        }
        Expect(hitCells == 5, "static sphere hits exactly center and four neighbors");
        WorldBounds cornerCell = new WorldBounds(0, -1, 0, 8, 1, 8);
        Expect(sphere.Bounds.Intersects(cornerCell), "sphere broad AABB overlaps corner cell");
        Expect(!sphere.IntersectsBounds(cornerCell), "sphere original geometry excludes corner cell");
        Expect(!sphere.Occupies(new BakedCell(0, 0)), "sphere corner cell absent from baked list");
        Expect(sphere.Occupies(new BakedCell(2, 2)) == false, "sphere opposite corner absent from baked list");
        foreach (BakedCell cell in sphere.OccupiedCells)
        {
            Expect(cell.X == 1 || cell.Z == 1, "only cross-shaped baked cells retained");
        }
        Console.WriteLine("evidence static-sphere: bakedCells=5 intersectCells=5 cornerAABB=true cornerTruth=false");
    }

    private static void StaticConcaveMesh()
    {
        BakedCell[] cells = new BakedCell[]
        {
            new BakedCell(0, 0),
            new BakedCell(1, 0),
            new BakedCell(2, 0),
            new BakedCell(0, 1),
            new BakedCell(0, 2)
        };
        (Position[] vertices, int[] triangles) = BuildLPrism(0, 4);
        StaticEntity entity = new StaticEntity(3, default, new ShapeConfig(ShapeKind.Box, new Position(12, 2, 12), new Position(24, 4, 24), 0, 0));
        StaticGeometry solid = new StaticGeometry(entity, cells, vertices, triangles);
        Expect(solid.HasOriginalMesh, "L prism has original mesh");
        Expect(solid.Bounds.SizeX == 24 && solid.Bounds.SizeY == 4 && solid.Bounds.SizeZ == 24, "L prism bounds");
        Expect(solid.OccupiedCells.Length == 5, "L baked cell count is five");
        Expect(!solid.Occupies(new BakedCell(1, 1)), "L hole cell not in baked list");
        Expect(!solid.Occupies(new BakedCell(2, 2)), "L far hole cell not in baked list");
        Expect(solid.Occupies(new BakedCell(2, 0)), "L bottom-right cell listed");
        Expect(solid.Occupies(new BakedCell(0, 2)), "L left-top cell listed");
        Expect(solid.ContainsPoint(new Position(4, 2, 4)), "L bottom arm inside");
        Expect(solid.ContainsPoint(new Position(4, 2, 16)), "L left arm inside");
        Expect(solid.ContainsPoint(new Position(16, 2, 4)), "L right bottom arm inside");
        Expect(!solid.ContainsPoint(new Position(12, 2, 12)), "L hole center outside");
        Expect(!solid.ContainsPoint(new Position(20, 2, 20)), "L far hole outside");
        Expect(!solid.ContainsPoint(new Position(12, 5, 12)), "L above height outside");
        Expect(solid.IntersectsBounds(new WorldBounds(10, 1, 10, 22, 3, 22)) == false, "hole box misses L");
        Expect(solid.IntersectsBounds(new WorldBounds(10, 1, 2, 22, 3, 6)), "bottom arm box hits L");
        Expect(solid.IntersectsBounds(new WorldBounds(2, 1, 10, 6, 3, 22)), "left arm box hits L");
        Expect(solid.IntersectsBounds(new WorldBounds(2, 5, 2, 6, 6, 6)) == false, "box above L misses");
        Expect(solid.IntersectsBounds(new WorldBounds(2, 1, 2, 6, 3, 6)), "interior box inside solid hits via containment");
        Expect(solid.IntersectsBounds(new WorldBounds(-1, -1, -1, 25, 5, 25)), "outer box containing L hits");
        WorldBounds broadL = new WorldBounds(0, 0, 0, 24, 4, 24);
        Expect(broadL.Intersects(new WorldBounds(10, 1, 10, 22, 3, 22)), "L broad AABB would cover hole");
        Console.WriteLine("evidence static-concave: bakedCells=5 holePoint=false holeBox=false arms=true interior=true");
    }

    private static void StaticPlanarMesh()
    {
        BakedCell[] cells = new BakedCell[]
        {
            new BakedCell(0, 0),
            new BakedCell(1, 0),
            new BakedCell(2, 0),
            new BakedCell(0, 1),
            new BakedCell(0, 2)
        };
        double[] fx = new double[] { 0, 24, 24, 8, 8, 0 };
        double[] fz = new double[] { 0, 0, 8, 8, 24, 24 };
        Position[] vertices = new Position[6];
        for (int i = 0; i < vertices.Length; i++)
        {
            vertices[i] = new Position(fx[i], 0, fz[i]);
        }
        int[] triangles = new int[12];
        int cursor = 0;
        for (int i = 1; i < 5; i++)
        {
            triangles[cursor++] = 0;
            triangles[cursor++] = i;
            triangles[cursor++] = i + 1;
        }
        StaticEntity entity = new StaticEntity(4, default, new ShapeConfig(ShapeKind.Box, new Position(12, 2, 12), new Position(24, 4, 24), 0, 0));
        StaticGeometry flat = new StaticGeometry(entity, cells, vertices, triangles);
        Expect(flat.HasOriginalMesh, "flat L has mesh");
        Expect(flat.ContainsPoint(new Position(4, 0, 4)), "flat L bottom arm inside");
        Expect(flat.ContainsPoint(new Position(4, 0, 16)), "flat L left arm inside");
        Expect(!flat.ContainsPoint(new Position(12, 0, 12)), "flat L hole point outside");
        Expect(!flat.ContainsPoint(new Position(4, 1, 16)), "flat L off plane outside");
        Expect(!flat.IntersectsBounds(new WorldBounds(10, -1, 10, 22, 1, 22)), "flat L hole box misses");
        Expect(flat.IntersectsBounds(new WorldBounds(2, -1, 2, 6, 1, 6)), "flat L arm box hits");
        Expect(!flat.Occupies(new BakedCell(1, 1)), "flat L hole not occupied");
        Console.WriteLine("evidence static-planar: planarContainsArm=true hole=false offPlane=false holeBox=false");
    }

    private static void NegativeInputs()
    {
        ShapeConfig box = new ShapeConfig(ShapeKind.Box, default, new Position(2, 1, 2), 0, 0);
        ShapeConfig badCapsule = new ShapeConfig(ShapeKind.Capsule, default, default, 2, 3);
        OnDemandGeometry geometry = new OnDemandGeometry();
        RealPose pose = new RealPose(testEntity, new Position(1, 2, 3), Rotation.Identity, 1, 1);
        ExpectThrows<ArgumentOutOfRangeException>(() => geometry.ComputeRegistrationExtent(default, box, 0), "default pose rejected");
        ExpectThrows<ArgumentOutOfRangeException>(() => geometry.ComputeRegistrationExtent(pose with { Orientation = default }, box, 0), "zero orientation rejected");
        ExpectThrows<ArgumentOutOfRangeException>(() => geometry.ComputeRegistrationExtent(pose with { Position = new Position(double.NaN, 0, 0) }, box, 0), "nonfinite position rejected");
        ExpectThrows<ArgumentOutOfRangeException>(() => geometry.ComputeRegistrationExtent(pose, badCapsule, 0), "invalid capsule rejected");
        ExpectThrows<ArgumentOutOfRangeException>(() => geometry.ComputeRegistrationExtent(pose, box, -0.1), "negative margin rejected");
        ExpectThrows<ArgumentOutOfRangeException>(() => geometry.ComputeRegistrationExtent(pose, box, double.PositiveInfinity), "infinite margin rejected");
        ExpectThrows<ArgumentOutOfRangeException>(() => geometry.GetBody(pose, badCapsule), "invalid shape body rejected");
        ExpectThrows<ArgumentOutOfRangeException>(() => geometry.GetBody(pose with { PoseVersion = -1 }, box), "negative pose version rejected");
        ExpectThrows<ArgumentOutOfRangeException>(() => geometry.Invalidate(default), "invalid handle invalidate rejected");
        Expect(geometry.BodyBuildCount == 0 && geometry.RegistrationScalarCount == 0 && geometry.CachedBodyCount == 0, "rejected inputs change no counters");
        Expect(!geometry.Invalidate(new EntityHandle(testWorld, 99, 1)), "absent valid handle invalidate returns false");

        BodyGeometry body = geometry.GetBody(pose, box);
        long builds = geometry.BodyBuildCount;
        long invalidations = geometry.BodyInvalidationCount;
        ExpectThrows<ArgumentOutOfRangeException>(() => geometry.GetBody(pose, badCapsule), "rejected replacement keeps cache");
        Expect(geometry.BodyBuildCount == builds && geometry.BodyInvalidationCount == invalidations, "rejected replacement leaves counters");
        Expect(ReferenceEquals(body, geometry.GetBody(pose, box)), "valid body still cached after rejected call");
        ExpectThrows<ArgumentOutOfRangeException>(() => body.ContainsPoint(new Position(double.NaN, 0, 0)), "body rejects nonfinite point");
        ExpectThrows<ArgumentOutOfRangeException>(() => body.IntersectsBounds(new WorldBounds(2, 0, 0, 1, 1, 1)), "body rejects invalid bounds");

        StaticEntity sphereEntity = new StaticEntity(1, new Position(12, 0, 12), new ShapeConfig(ShapeKind.Sphere, default, default, 5, 0));
        BakedCell[] cells = new BakedCell[] { new BakedCell(1, 1) };
        ExpectThrows<ArgumentOutOfRangeException>(() => new StaticGeometry(new StaticEntity(1, new Position(double.NaN, 0, 0), sphereEntity.BroadGeometry), cells, Array.Empty<Position>(), Array.Empty<int>()), "static rejects nonfinite position");
        ExpectThrows<ArgumentOutOfRangeException>(() => new StaticGeometry(sphereEntity, cells, new Position[] { new Position(0, 0, 0) }, Array.Empty<int>()), "static rejects vertices without triangles");
        ExpectThrows<ArgumentOutOfRangeException>(() => new StaticGeometry(sphereEntity, cells, new Position[] { new Position(0, 0, 0), new Position(1, 0, 0), new Position(0, 0, 1) }, new int[] { 0, 1, 3 }), "static rejects out-of-range triangle index");
        ExpectThrows<ArgumentOutOfRangeException>(() => new StaticGeometry(sphereEntity, cells, new Position[] { new Position(0, 0, 0), new Position(double.NaN, 0, 0), new Position(0, 0, 1) }, new int[] { 0, 1, 2 }), "static rejects nonfinite vertex");
        StaticGeometry validStatic = new StaticGeometry(sphereEntity, cells, Array.Empty<Position>(), Array.Empty<int>());
        ExpectThrows<ArgumentOutOfRangeException>(() => validStatic.ContainsPoint(new Position(double.NaN, 0, 0)), "static rejects nonfinite query point");
        ExpectThrows<ArgumentOutOfRangeException>(() => validStatic.IntersectsBounds(new WorldBounds(2, 0, 0, 1, 1, 1)), "static rejects invalid bounds");
        Console.WriteLine("evidence negative: rejected pose/shape/margin/body/static inputs throw without state change");
    }

    private static (Position[] Corners, WorldBounds Bounds) BoxCornerBounds(ShapeConfig shape, Position origin, Rotation orientation)
    {
        double halfX = shape.Size.X * 0.5;
        double halfY = shape.Size.Y * 0.5;
        double halfZ = shape.Size.Z * 0.5;
        Position[] corners = new Position[8];
        int index = 0;
        double minX = double.PositiveInfinity;
        double minY = double.PositiveInfinity;
        double minZ = double.PositiveInfinity;
        double maxX = double.NegativeInfinity;
        double maxY = double.NegativeInfinity;
        double maxZ = double.NegativeInfinity;
        for (int sx = -1; sx <= 1; sx += 2)
        {
            for (int sy = -1; sy <= 1; sy += 2)
            {
                for (int sz = -1; sz <= 1; sz += 2)
                {
                    Position local = new Position(
                        shape.LocalCenter.X + sx * halfX,
                        shape.LocalCenter.Y + sy * halfY,
                        shape.LocalCenter.Z + sz * halfZ);
                    Position rotated = Rotate(orientation, local);
                    Position world = new Position(origin.X + rotated.X, origin.Y + rotated.Y, origin.Z + rotated.Z);
                    corners[index++] = world;
                    minX = Math.Min(minX, world.X);
                    minY = Math.Min(minY, world.Y);
                    minZ = Math.Min(minZ, world.Z);
                    maxX = Math.Max(maxX, world.X);
                    maxY = Math.Max(maxY, world.Y);
                    maxZ = Math.Max(maxZ, world.Z);
                }
            }
        }
        return (corners, new WorldBounds(minX, minY, minZ, maxX, maxY, maxZ));
    }

    private static Position Rotate(Rotation orientation, Position vector)
    {
        double norm = Math.Sqrt(
            orientation.X * orientation.X + orientation.Y * orientation.Y
            + orientation.Z * orientation.Z + orientation.W * orientation.W);
        double x = orientation.X / norm;
        double y = orientation.Y / norm;
        double z = orientation.Z / norm;
        double w = orientation.W / norm;
        double xx = x * x;
        double yy = y * y;
        double zz = z * z;
        double xy = x * y;
        double xz = x * z;
        double yz = y * z;
        double wx = w * x;
        double wy = w * y;
        double wz = w * z;
        return new Position(
            (1 - 2 * (yy + zz)) * vector.X + 2 * (xy - wz) * vector.Y + 2 * (xz + wy) * vector.Z,
            2 * (xy + wz) * vector.X + (1 - 2 * (xx + zz)) * vector.Y + 2 * (yz - wx) * vector.Z,
            2 * (xz - wy) * vector.X + 2 * (yz + wx) * vector.Y + (1 - 2 * (xx + yy)) * vector.Z);
    }

    private static (Position[] Vertices, int[] Triangles) BuildLPrism(double bottomY, double topY)
    {
        double[] footprintX = new double[] { 0, 24, 24, 8, 8, 0 };
        double[] footprintZ = new double[] { 0, 0, 8, 8, 24, 24 };
        int count = footprintX.Length;
        Position[] vertices = new Position[count * 2];
        for (int i = 0; i < count; i++)
        {
            vertices[i] = new Position(footprintX[i], bottomY, footprintZ[i]);
            vertices[count + i] = new Position(footprintX[i], topY, footprintZ[i]);
        }
        int[] triangles = new int[(count - 2) * 6 + count * 6];
        int cursor = 0;
        for (int i = 1; i < count - 1; i++)
        {
            triangles[cursor++] = 0;
            triangles[cursor++] = i;
            triangles[cursor++] = i + 1;
        }
        for (int i = 1; i < count - 1; i++)
        {
            triangles[cursor++] = count;
            triangles[cursor++] = count + i + 1;
            triangles[cursor++] = count + i;
        }
        for (int i = 0; i < count; i++)
        {
            int next = (i + 1) % count;
            triangles[cursor++] = i;
            triangles[cursor++] = count + next;
            triangles[cursor++] = next;
            triangles[cursor++] = i;
            triangles[cursor++] = count + i;
            triangles[cursor++] = count + next;
        }
        return (vertices, triangles);
    }

    private static void Expect(bool value, string label)
    {
        if (!value)
        {
            throw new InvalidOperationException(label);
        }
        checks++;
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
            return;
        }
        catch (Exception exception)
        {
            throw new InvalidOperationException(label + ": wrong exception " + exception.GetType().Name + " (" + exception.Message + ")");
        }
        throw new InvalidOperationException(label + ": no exception thrown");
    }

    private static void Near(double actual, double expected, string label, double tolerance = 1e-9)
    {
        if (double.IsNaN(actual) || Math.Abs(actual - expected) > tolerance)
        {
            throw new InvalidOperationException(label + ": expected " + expected + ", actual " + actual);
        }
        checks++;
    }

    private static void NearPosition(Position actual, Position expected, string label)
    {
        Near(actual.X, expected.X, label + ".X");
        Near(actual.Y, expected.Y, label + ".Y");
        Near(actual.Z, expected.Z, label + ".Z");
    }

    private static void NearBounds(
        WorldBounds actual,
        double minX,
        double minY,
        double minZ,
        double maxX,
        double maxY,
        double maxZ,
        string label)
    {
        Near(actual.MinX, minX, label + ".MinX");
        Near(actual.MinY, minY, label + ".MinY");
        Near(actual.MinZ, minZ, label + ".MinZ");
        Near(actual.MaxX, maxX, label + ".MaxX");
        Near(actual.MaxY, maxY, label + ".MaxY");
        Near(actual.MaxZ, maxZ, label + ".MaxZ");
    }
}

using System;
using WorldSpatial.V1.Contracts;
using WorldSpatial.V1.Geometry;
using WorldSpatial.V1.Ports;

namespace WorldSpatial.V1.Independent.A05
{
    /// <summary>动态按需几何独立用例：旋转盒交叉轴分离、相切、旋转偏心、胶囊与缓存计数。</summary>
    internal static class DynamicCases
    {
        private static readonly Rotation tiltedRotation = new Rotation(0.5, 0.5, -0.5, 0.5);
        private const double HalfRootTwo = 0.7071067811865476;

        /// <summary>q = qY(30°) * qX(60°)，手算轴为 (√3/2,0,-1/2) | (√3/4,1/2,3/4) | (1/4,-√3/2,1/4)。</summary>
        private static readonly Rotation crossAxisRotation = new Rotation(
            0.4829629131445341, 0.2241438680420134, -0.12940952255126034, 0.8365163037378079);

        public static void CrossAxisSeparatedRotatedBox(CheckLog log)
        {
            const string CaseId = "G01";
            var provider = new OnDemandGeometry();
            EntityHandle owner = MakeOwner(1, 1);
            ShapeConfig shape = Box(new Position(0, 0, 0), new Position(10, 2, 0.2));
            RealPose pose = MakePose(owner, new Position(0, 0, 0), crossAxisRotation, 3, 1);

            RegistrationExtent extent = provider.ComputeRegistrationExtent(pose, shape, 0.5);
            Oracle.OracleBounds expectedBounds = Oracle.ComputeBounds(shape, pose.Position, pose.Orientation).Expand(0.5);
            log.Assert(Oracle.Approx(expectedBounds, extent.Bounds), CaseId, "scalar-margin-bounds",
                "expected=" + expectedBounds + ";actual=" + extent.Bounds);
            log.Assert(extent.Version == new GeometryVersionKey(owner, 3, 1) &&
                provider.RegistrationScalarCount == 1 && provider.BodyBuildCount == 0 &&
                provider.CachedBodyCount == 0, CaseId, "scalar-does-not-materialize-b",
                "scalar=1;bodyBuild=0;cached=0");

            BodyGeometry body = provider.GetBody(pose, shape);
            (Position axisX, Position axisY, Position axisZ) = Oracle.Axes(crossAxisRotation);
            log.Assert(Oracle.Approx(body.AxisX, axisX) && Oracle.Approx(body.AxisY, axisY) &&
                Oracle.Approx(body.AxisZ, axisZ), CaseId, "hand-derived-axes",
                "expected=(0.866025,0,-0.5)|(0.433013,0.5,0.75)|(0.25,-0.866025,0.433013);actual=" +
                body.AxisX + "|" + body.AxisY + "|" + body.AxisZ);
            log.Assert(Oracle.Approx(body.WorldCenter, new Position(0, 0, 0)) &&
                Oracle.Approx(new Oracle.OracleBounds(-4.7881397208, -0.5866025404, -3.2933012702,
                    4.7881397208, 0.5866025404, 3.2933012702), body.Bounds),
                CaseId, "hand-derived-bounds", "center=origin;bounds=±(4.78814,0.58660,3.29330);actual=" + body.Bounds);
            log.Assert(provider.BodyBuildCount == 1 && provider.CachedBodyCount == 1,
                CaseId, "first-body-build", "build=1;cached=1");

            WorldBounds separated = MakeBox(-0.5, 0, -2.5, 0.5, 1, 0.5);
            WorldBounds overlapping = MakeBox(0, 0, -1.5, 0.5, 1, 0.5);
            log.Assert(!body.IntersectsBounds(separated), CaseId, "cross-axis-only-separation",
                "hand-pinned SAT false: only worldY x axisX separates, gap=0.81603");
            log.Assert(body.IntersectsBounds(overlapping), CaseId, "cross-axis-neighbor-hit",
                "hand-pinned SAT true for AABB center (0,0,-1.5)");

            WorldBounds insideCoarse = MakeBox(-3, 0, 3.75, 0.5, 0.5, 0.5);
            WorldBounds insideNeighbor = MakeBox(-3, 0, 3.5, 0.5, 0.5, 0.5);
            log.Assert(body.Bounds.Intersects(insideCoarse) &&
                !body.IntersectsBounds(insideCoarse) && body.IntersectsBounds(insideNeighbor),
                CaseId, "aabb-coarse-hit-but-sat-separate",
                "AABB [-3.5,-0.5,3.25]x[-0.5,0.5]x[3.25,4.25] inside OBB AABB;SAT false gap=0.14856;neighbor true");

            int gridMatches = 0;
            for (int gx = -2; gx <= 2; gx++)
            {
                for (int gz = -2; gz <= 2; gz++)
                {
                    WorldBounds candidate = MakeBox(gx, 0, gz, 0.5, 1, 0.5);
                    bool productHit = body.IntersectsBounds(candidate);
                    bool oracleHit = Oracle.IntersectsBounds(shape, pose.Position, pose.Orientation,
                        Oracle.FromWorldBounds(candidate));
                    if (productHit == oracleHit)
                    {
                        gridMatches++;
                    }
                }
            }

            log.Assert(gridMatches == 25, CaseId, "independent-sat-grid", "matches=25/25");

            log.Assert(body.ContainsPoint(body.WorldCenter) &&
                body.ContainsPoint(Oracle.Add(body.WorldCenter, Oracle.Scale(axisX, 4.9))) &&
                !body.ContainsPoint(Oracle.Add(body.WorldCenter, Oracle.Scale(axisX, 5.1))) &&
                body.ContainsPoint(Oracle.Add(body.WorldCenter, Oracle.Scale(axisZ, 0.05))) &&
                !body.ContainsPoint(Oracle.Add(body.WorldCenter, Oracle.Scale(axisZ, 0.15))),
                CaseId, "hand-pinned-contained-points",
                "local halfX=5,halfZ=0.1;inside 4.9/0.05,outside 5.1/0.15");
        }

        public static void TangencyClosedBoundary(CheckLog log)
        {
            const string CaseId = "G02";
            ShapeConfig sphere = new ShapeConfig(ShapeKind.Sphere, new Position(0, 0, 0),
                default, 2, 0);
            RealPose spherePose = MakePose(MakeOwner(2, 1), new Position(0, 0, 0), Rotation.Identity, 1, 1);
            BodyGeometry sphereBody = new OnDemandGeometry().GetBody(spherePose, sphere);
            log.Assert(sphereBody.IntersectsBounds(new WorldBounds(2, -1, -1, 4, 1, 1)) &&
                !sphereBody.IntersectsBounds(new WorldBounds(2.01, -1, -1, 4, 1, 1)) &&
                sphereBody.ContainsPoint(new Position(2, 0, 0)) &&
                !sphereBody.ContainsPoint(new Position(2.01, 0, 0)) &&
                Oracle.IntersectsBounds(sphere, spherePose.Position, Rotation.Identity,
                    new Oracle.OracleBounds(2, -1, -1, 4, 1, 1)) &&
                !Oracle.IntersectsBounds(sphere, spherePose.Position, Rotation.Identity,
                    new Oracle.OracleBounds(2.01, -1, -1, 4, 1, 1)),
                CaseId, "sphere-tangent", "contact at x=2 true;x=2.01 false");

            ShapeConfig box = Box(new Position(0, 0, 0), new Position(4, 4, 4));
            BodyGeometry boxBody = new OnDemandGeometry().GetBody(
                MakePose(MakeOwner(2, 2), new Position(0, 0, 0), Rotation.Identity, 1, 1), box);
            log.Assert(boxBody.IntersectsBounds(new WorldBounds(2, -1, -1, 4, 1, 1)) &&
                !boxBody.IntersectsBounds(new WorldBounds(2.001, -1, -1, 4, 1, 1)) &&
                boxBody.ContainsPoint(new Position(2, 2, 2)) &&
                !boxBody.ContainsPoint(new Position(2.001, 2, 2)),
                CaseId, "box-face-corner-tangent", "face x=2 true;corner (2,2,2) true;outside false");

            ShapeConfig capsule = new ShapeConfig(ShapeKind.Capsule, default, default, 1, 6);
            BodyGeometry capsuleBody = new OnDemandGeometry().GetBody(
                MakePose(MakeOwner(2, 3), new Position(0, 0, 0), Rotation.Identity, 1, 1), capsule);
            log.Assert(capsuleBody.IntersectsBounds(new WorldBounds(1, -0.5, -0.5, 3, 0.5, 0.5)) &&
                !capsuleBody.IntersectsBounds(new WorldBounds(1.001, -0.5, -0.5, 3, 0.5, 0.5)) &&
                capsuleBody.ContainsPoint(new Position(1, 0, 0)) &&
                !capsuleBody.ContainsPoint(new Position(1, 2.5, 0)),
                CaseId, "capsule-side-tangent", "radius=1,halfSegment=2;contact true;outside false");

            ShapeConfig tiltedBox = Box(new Position(0, 0, 0), new Position(10, 2, 0.2));
            BodyGeometry tiltedBody = new OnDemandGeometry().GetBody(
                MakePose(MakeOwner(2, 4), new Position(0, 0, 0), tiltedRotation, 1, 1), tiltedBox);
            Position facePoint = Oracle.Add(tiltedBody.WorldCenter, Oracle.Scale(tiltedBody.AxisX, 5));
            WorldBounds touching = MakeBox(facePoint.X, facePoint.Y, facePoint.Z, 0.1, 0.1, 0.1);
            Position outward = Oracle.Add(facePoint, Oracle.Scale(tiltedBody.AxisX, 0.5));
            WorldBounds separated = MakeBox(outward.X, outward.Y, outward.Z, 0.1, 0.1, 0.1);
            log.Assert(tiltedBody.IntersectsBounds(touching) && !tiltedBody.IntersectsBounds(separated) &&
                tiltedBody.ContainsPoint(facePoint),
                CaseId, "rotated-box-face-tangent",
                "face point=" + facePoint + ";touch true;0.5m outward false");
        }

        public static void RotatedOffCenter(CheckLog log)
        {
            const string CaseId = "G03";
            Rotation quarterY = new Rotation(0, HalfRootTwo, 0, HalfRootTwo);
            ShapeConfig contractShape = Box(new Position(1, 0, 0), new Position(2, 2, 2));
            RealPose contractPose = MakePose(MakeOwner(3, 1), new Position(10, 0, 0), quarterY, 2, 4);
            var provider = new OnDemandGeometry();
            BodyGeometry body = provider.GetBody(contractPose, contractShape);

            log.Assert(Oracle.Approx(body.WorldCenter, new Position(10, 0, -1)),
                CaseId, "contract-rotated-center", "expected=(10,0,-1);actual=" + body.WorldCenter);
            log.Assert(Oracle.Approx(new Oracle.OracleBounds(9, -1, -2, 11, 1, 0), body.Bounds),
                CaseId, "contract-rotated-bounds", "expected=[9,11]x[-1,1]x[-2,0];actual=" + body.Bounds);
            log.Assert(Oracle.Approx(body.AxisX, new Position(0, 0, -1)) &&
                Oracle.Approx(body.AxisY, new Position(0, 1, 0)) &&
                Oracle.Approx(body.AxisZ, new Position(1, 0, 0)),
                CaseId, "contract-rotated-axes", "AxisX=(0,0,-1);AxisY=(0,1,0);AxisZ=(1,0,0)");
            log.Assert(body.ContainsPoint(new Position(10, 0, -1)) &&
                body.ContainsPoint(new Position(10, 0, -2)) &&
                body.ContainsPoint(new Position(11, 0, -1)) &&
                !body.ContainsPoint(new Position(10, 0, 0.01)) &&
                body.IntersectsBounds(new WorldBounds(9.5, -0.5, -2.5, 10.5, 0.5, -1.5)) &&
                !body.IntersectsBounds(new WorldBounds(9.5, -0.5, 0.01, 10.5, 0.5, 1)),
                CaseId, "contract-rotated-membership",
                "center/passes true;world origin side false;box membership matches rotated shape");

            ShapeConfig offCenterShape = Box(new Position(2, -1, 3), new Position(4, 2, 2));
            RealPose offCenterPose = MakePose(MakeOwner(3, 2), new Position(1, 0, -2), tiltedRotation, 5, 2);
            BodyGeometry offCenter = provider.GetBody(offCenterPose, offCenterShape);
            Oracle.OracleBounds expected = Oracle.ComputeBounds(offCenterShape,
                offCenterPose.Position, offCenterPose.Orientation);
            log.Assert(Oracle.Approx(offCenter.WorldCenter,
                    Oracle.WorldCenter(offCenterShape, offCenterPose.Position, offCenterPose.Orientation)) &&
                Oracle.Approx(expected, offCenter.Bounds),
                CaseId, "general-rotated-off-center",
                "center=" + offCenter.WorldCenter + ";bounds=" + offCenter.Bounds);

            RegistrationExtent extent = provider.ComputeRegistrationExtent(offCenterPose, offCenterShape, 0.25);
            log.Assert(Oracle.Approx(expected.Expand(0.25), extent.Bounds),
                CaseId, "registration-matches-body-bounds-plus-margin",
                "expected=" + expected.Expand(0.25) + ";actual=" + extent.Bounds);

            int pointMatches = 0;
            for (int i = -4; i <= 4; i++)
            {
                Position point = new Position(1 + (i * 0.75), -1 + (i * 0.25), -2 + (i * 0.5));
                bool oracleHit = Oracle.ContainsPoint(offCenterShape, offCenterPose.Position,
                    offCenterPose.Orientation, point);
                if (offCenter.ContainsPoint(point) == oracleHit)
                {
                    pointMatches++;
                }
            }

            log.Assert(pointMatches == 9, CaseId, "independent-point-grid", "matches=9/9");
        }

        public static void RotatedCapsule(CheckLog log)
        {
            const string CaseId = "G04";
            ShapeConfig capsule = new ShapeConfig(ShapeKind.Capsule, new Position(0.5, 0, 0),
                default, 1, 6);
            RealPose pose = MakePose(MakeOwner(4, 1), new Position(3, 0, 1), tiltedRotation, 7, 3);
            var provider = new OnDemandGeometry();
            BodyGeometry body = provider.GetBody(pose, capsule);
            Oracle.OracleBounds expected = Oracle.ComputeBounds(capsule, pose.Position, pose.Orientation);

            log.Assert(Oracle.Approx(expected, body.Bounds) &&
                Oracle.Approx(Oracle.WorldCenter(capsule, pose.Position, pose.Orientation), body.WorldCenter),
                CaseId, "rotated-capsule-bounds",
                "oracle=" + expected + ";actual=" + body.Bounds);
            log.Assert(body.ContainsPoint(body.WorldCenter) &&
                body.ContainsPoint(Oracle.Add(body.WorldCenter, Oracle.Scale(body.AxisY, 2))) &&
                body.ContainsPoint(Oracle.Add(body.WorldCenter, Oracle.Scale(body.AxisY, -2))) &&
                !body.ContainsPoint(Oracle.Add(body.WorldCenter, Oracle.Scale(body.AxisY, 3.5))),
                CaseId, "rotated-capsule-cap-membership",
                "radius=1;halfSegment=2;caps and center true;3.5 along axis false");

            int boundsMatches = 0;
            double[] centers = { -2, -1, 0, 1, 2, 3, 4 };
            for (int i = 0; i < centers.Length; i++)
            {
                for (int j = 0; j < centers.Length; j++)
                {
                    WorldBounds target = MakeBox(centers[i], -1, centers[j], 0.6, 1, 0.6);
                    bool oracleHit = Oracle.IntersectsBounds(capsule, pose.Position, pose.Orientation,
                        Oracle.FromWorldBounds(target));
                    if (body.IntersectsBounds(target) == oracleHit)
                    {
                        boundsMatches++;
                    }
                }
            }

            log.Assert(boundsMatches == centers.Length * centers.Length,
                CaseId, "independent-capsule-bounds-grid",
                "matches=" + boundsMatches + "/" + (centers.Length * centers.Length));

            ShapeConfig degenerate = new ShapeConfig(ShapeKind.Capsule, default, default, 1.5, 3);
            BodyGeometry sphereLike = provider.GetBody(
                MakePose(MakeOwner(4, 2), new Position(-5, 2, 0), Rotation.Identity, 1, 1), degenerate);
            log.Assert(Oracle.Approx(new Oracle.OracleBounds(-6.5, 0.5, -1.5, -3.5, 3.5, 1.5),
                    sphereLike.Bounds) &&
                sphereLike.ContainsPoint(new Position(-3.5, 2, 0)) &&
                !sphereLike.ContainsPoint(new Position(-3.49, 2, 0)),
                CaseId, "degenerate-height-equals-diameter",
                "halfSegment=0;bounded by radius=1.5;actual=" + sphereLike.Bounds);
        }

        public static void OnDemandCacheAndCounts(CheckLog log)
        {
            const string CaseId = "G06";
            var provider = new OnDemandGeometry();
            EntityHandle owner = MakeOwner(6, 1);
            ShapeConfig shape = Box(new Position(0.5, 0, -0.25), new Position(2, 3, 4));
            for (int frame = 0; frame < 60; frame++)
            {
                Position origin = new Position(frame * 0.5, 0, -frame * 0.25);
                RealPose pose = MakePose(owner, origin, tiltedRotation, frame, 1);
                RegistrationExtent extent = provider.ComputeRegistrationExtent(pose, shape, 0.2);
                Oracle.OracleBounds expected = Oracle.ComputeBounds(shape, origin, tiltedRotation).Expand(0.2);
                if (!Oracle.Approx(expected, extent.Bounds) || provider.BodyBuildCount != 0 ||
                    provider.CachedBodyCount != 0)
                {
                    log.Assert(false, CaseId, "normal-movement-frames",
                        "first divergence at frame=" + frame + ";scalar=" + provider.RegistrationScalarCount +
                        ";bodyBuild=" + provider.BodyBuildCount);
                    return;
                }
            }

            log.Assert(provider.RegistrationScalarCount == 60 && provider.BodyBuildCount == 0 &&
                provider.BodyReuseCount == 0 && provider.BodyInvalidationCount == 0 &&
                provider.CachedBodyCount == 0,
                CaseId, "normal-movement-no-b", "scalar=60;bodyBuild=0;cached=0");

            RealPose published = MakePose(owner, new Position(10, 0, 5), tiltedRotation, 60, 1);
            BodyGeometry observerA = provider.GetBody(published, shape);
            BodyGeometry observerB = provider.GetBody(published, shape);
            log.Assert(ReferenceEquals(observerA, observerB) &&
                observerA.Version == new GeometryVersionKey(owner, 60, 1) &&
                provider.BodyBuildCount == 1 && provider.BodyReuseCount == 1 &&
                provider.BodyInvalidationCount == 0 && provider.CachedBodyCount == 1,
                CaseId, "two-observers-share-version",
                "same instance;build=1;reuse=1;invalidation=0;cached=1");

            BodyGeometry movedPose = provider.GetBody(MakePose(owner, new Position(10, 0, 5), tiltedRotation, 61, 1), shape);
            log.Assert(!ReferenceEquals(observerA, movedPose) && provider.BodyBuildCount == 2 &&
                provider.BodyInvalidationCount == 1 && provider.CachedBodyCount == 1,
                CaseId, "pose-revision-invalidates", "build=2;invalidation=1;cached=1");

            BodyGeometry resized = provider.GetBody(MakePose(owner, new Position(10, 0, 5), tiltedRotation, 61, 2), shape);
            log.Assert(!ReferenceEquals(movedPose, resized) && provider.BodyBuildCount == 3 &&
                provider.BodyInvalidationCount == 2 && provider.CachedBodyCount == 1,
                CaseId, "shape-revision-invalidates", "build=3;invalidation=2;cached=1");

            ShapeConfig changedSize = Box(new Position(0.5, 0, -0.25), new Position(6, 3, 4));
            BodyGeometry contentChanged = provider.GetBody(
                MakePose(owner, new Position(10, 0, 5), tiltedRotation, 61, 2), changedSize);
            log.Assert(!ReferenceEquals(resized, contentChanged) && provider.BodyBuildCount == 4 &&
                provider.BodyInvalidationCount == 3 && provider.CachedBodyCount == 1,
                CaseId, "same-version-different-shape-rebuilds", "build=4;invalidation=3;cached=1");

            log.Assert(provider.Invalidate(owner) && provider.CachedBodyCount == 0 &&
                provider.BodyInvalidationCount == 4, CaseId, "explicit-invalidate",
                "invalidate=true;invalidation=4;cached=0");
            log.Assert(!provider.Invalidate(owner) && provider.BodyInvalidationCount == 4,
                CaseId, "double-invalidate-no-count", "invalidate=false;invalidation unchanged");
            log.AssertThrows<ArgumentOutOfRangeException>(() => provider.Invalidate(default),
                CaseId, "invalid-identity-throws");

            long builds = provider.BodyBuildCount;
            long scalars = provider.RegistrationScalarCount;
            long invalidations = provider.BodyInvalidationCount;
            log.AssertThrows<ArgumentOutOfRangeException>(() => provider.ComputeRegistrationExtent(
                published, shape, -0.1), CaseId, "negative-margin-rejected");
            log.AssertThrows<ArgumentOutOfRangeException>(() => provider.ComputeRegistrationExtent(
                published, shape, double.NaN), CaseId, "nan-margin-rejected");
            log.AssertThrows<ArgumentOutOfRangeException>(() => provider.ComputeRegistrationExtent(
                MakePose(owner, new Position(double.PositiveInfinity, 0, 0), tiltedRotation, 1, 1), shape, 0),
                CaseId, "nonfinite-position-rejected");
            log.AssertThrows<ArgumentOutOfRangeException>(() => provider.GetBody(
                published, new ShapeConfig(ShapeKind.Capsule, default, default, 2, 3)),
                CaseId, "invalid-capsule-shape-rejected");
            log.AssertThrows<ArgumentOutOfRangeException>(() => provider.GetBody(
                MakePose(owner, new Position(1, 2, 3), default, 1, 1), shape),
                CaseId, "zero-quaternion-rejected");
            log.Assert(provider.BodyBuildCount == builds && provider.RegistrationScalarCount == scalars &&
                provider.BodyInvalidationCount == invalidations && provider.CachedBodyCount == 0,
                CaseId, "rejected-inputs-leave-cache-unchanged",
                "build=" + builds + ";scalar=" + scalars + ";invalidation=" + invalidations + ";cached=0");
        }

        private static EntityHandle MakeOwner(int slot, long generation)
        {
            return new EntityHandle(new WorldSession(1, 1), slot, generation);
        }

        private static RealPose MakePose(EntityHandle owner, Position position,
            Rotation orientation, long poseVersion, long shapeVersion)
        {
            return new RealPose(owner, position, orientation, poseVersion, shapeVersion);
        }

        private static ShapeConfig Box(Position localCenter, Position size)
        {
            return new ShapeConfig(ShapeKind.Box, localCenter, size, 0, 0);
        }

        private static WorldBounds MakeBox(double centerX, double centerY, double centerZ,
            double halfX, double halfY, double halfZ)
        {
            return new WorldBounds(centerX - halfX, centerY - halfY, centerZ - halfZ,
                centerX + halfX, centerY + halfY, centerZ + halfZ);
        }
    }
}

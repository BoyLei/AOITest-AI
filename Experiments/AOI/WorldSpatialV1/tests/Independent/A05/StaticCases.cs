using System;
using System.Collections.Generic;
using WorldSpatial.V1.Contracts;
using WorldSpatial.V1.Geometry;

namespace WorldSpatial.V1.Independent.A05
{
    /// <summary>静态凹形原形独立用例：平面与实体 L 形、真实占格空洞、原形精确判定与多帧不重构。</summary>
    internal static class StaticCases
    {
        private static readonly BakedCell[] lCells =
        {
            new BakedCell(0, 0), new BakedCell(1, 0), new BakedCell(2, 0),
            new BakedCell(0, 1), new BakedCell(0, 2)
        };

        public static void ConcavePlanarAndSolid(CheckLog log)
        {
            const string CaseId = "G05";
            StaticEntity entity = new StaticEntity(42, new Position(0, 0, 0),
                new ShapeConfig(ShapeKind.Box, new Position(12, 2, 12), new Position(24, 4, 24), 0, 0));
            Position[] planarVertices = BuildPlanarLVertices();
            int[] planarTriangles = BuildPlanarLTriangles();
            BakedCell[] mutableCells = (BakedCell[])lCells.Clone();
            Position[] mutableVertices = (Position[])planarVertices.Clone();
            int[] mutableTriangles = (int[])planarTriangles.Clone();
            var planar = new StaticGeometry(entity, mutableCells, mutableVertices, mutableTriangles);

            log.Assert(planar.HasOriginalMesh && planar.OccupiedCells.Length == 5 &&
                planar.OriginalVertices.Length == planarVertices.Length &&
                planar.OriginalTriangles.Length == planarTriangles.Length,
                CaseId, "planar-original-and-cells",
                "mesh=true;cells=5;vertices=" + planar.OriginalVertices.Length +
                ";triangles=" + planar.OriginalTriangles.Length);
            log.Assert(Oracle.Approx(new Oracle.OracleBounds(0, 0, 0, 24, 0, 24), planar.Bounds),
                CaseId, "planar-mesh-bounds", "expected=[0,24]x[0,0]x[0,24];actual=" + planar.Bounds);
            int cellsMatch = 0;
            for (int i = 0; i < lCells.Length; i++)
            {
                if (planar.Occupies(lCells[i]))
                {
                    cellsMatch++;
                }
            }

            log.Assert(cellsMatch == 5 && !planar.Occupies(new BakedCell(1, 1)) &&
                !planar.Occupies(new BakedCell(2, 2)) && !planar.Occupies(new BakedCell(3, 0)),
                CaseId, "baked-cells-preserve-hole",
                "five L cells occupied;hole (1,1) and outside cells absent");

            mutableCells[0] = new BakedCell(99, 99);
            mutableVertices[0] = new Position(999, 999, 999);
            mutableTriangles[0] = 999;
            log.Assert(planar.Occupies(lCells[0]) && !planar.Occupies(new BakedCell(99, 99)) &&
                planar.OriginalVertices[0] == planarVertices[0] &&
                planar.OriginalTriangles[0] == planarTriangles[0] &&
                Oracle.Approx(new Oracle.OracleBounds(0, 0, 0, 24, 0, 24), planar.Bounds),
                CaseId, "frozen-input-isolation",
                "post-construction mutation of caller arrays does not affect geometry");

            log.Assert(!planar.ContainsPoint(new Position(12, 0, 12)) &&
                planar.ContainsPoint(new Position(4, 0, 4)) &&
                planar.ContainsPoint(new Position(20, 0, 4)) &&
                planar.ContainsPoint(new Position(4, 0, 20)) &&
                !planar.ContainsPoint(new Position(20, 0, 20)) &&
                !planar.ContainsPoint(new Position(12, 0.5, 12)),
                CaseId, "planar-hole-and-arm-points",
                "hole (12,0,12) false;three arms true;far corner false;off-plane false");
            log.Assert(!planar.IntersectsBounds(new WorldBounds(10, -1, 10, 14, 1, 14)) &&
                planar.IntersectsBounds(new WorldBounds(2, -1, 2, 6, 1, 6)) &&
                !planar.IntersectsBounds(new WorldBounds(2, 0.01, 2, 6, 1, 6)),
                CaseId, "planar-hole-box-vs-arm-box",
                "hole box inside AABB is false;arm box true;off-plane box false");

            int planarPointMatches = 0;
            int planarBoundsMatches = 0;
            double[] samples = { 2, 6, 10, 14, 18, 22 };
            for (int i = 0; i < samples.Length; i++)
            {
                for (int j = 0; j < samples.Length; j++)
                {
                    Position point = new Position(samples[i], 0, samples[j]);
                    if (planar.ContainsPoint(point) == Oracle.PlanarLContainsPoint(point))
                    {
                        planarPointMatches++;
                    }

                    WorldBounds box = new WorldBounds(samples[i] - 2, -0.2, samples[j] - 2,
                        samples[i] + 2, 0.2, samples[j] + 2);
                    if (planar.IntersectsBounds(box) == Oracle.LIntersectsBounds(
                            Oracle.FromWorldBounds(box), true))
                    {
                        planarBoundsMatches++;
                    }
                }
            }

            log.Assert(planarPointMatches == 36 && planarBoundsMatches == 36,
                CaseId, "planar-independent-grid",
                "pointMatches=" + planarPointMatches + "/36;boundsMatches=" + planarBoundsMatches + "/36");

            Position[] solidVertices = BuildSolidLVertices();
            int[] solidTriangles = BuildSolidLTriangles();
            var solid = new StaticGeometry(entity, lCells, solidVertices, solidTriangles);
            log.Assert(solid.HasOriginalMesh &&
                Oracle.Approx(new Oracle.OracleBounds(0, 0, 0, 24, 4, 24), solid.Bounds),
                CaseId, "solid-mesh-bounds", "expected=[0,24]x[0,4]x[0,24];actual=" + solid.Bounds);
            log.Assert(!solid.ContainsPoint(new Position(12, 2, 12)) &&
                solid.ContainsPoint(new Position(4, 2, 4)) &&
                solid.ContainsPoint(new Position(20, 2, 4)) &&
                solid.ContainsPoint(new Position(4, 2, 20)) &&
                !solid.ContainsPoint(new Position(20, 2, 20)) &&
                !solid.ContainsPoint(new Position(12, 5, 12)),
                CaseId, "solid-hole-and-arm-points",
                "hole (12,2,12) false;three arms true;above y=4 false");
            log.Assert(!solid.IntersectsBounds(new WorldBounds(10, 1, 10, 14, 3, 14)) &&
                solid.IntersectsBounds(new WorldBounds(2, 1, 2, 6, 3, 6)) &&
                solid.IntersectsBounds(new WorldBounds(6, 1, 10, 10, 3, 14)) &&
                solid.IntersectsBounds(new WorldBounds(8, 1, 8, 10, 3, 10)) &&
                !solid.IntersectsBounds(new WorldBounds(8.01, 1, 8.01, 10, 3, 10)),
                CaseId, "solid-hole-tangent-and-arm",
                "hole box false;arm and corner-touch boxes true;strictly inside hole false");

            int solidPointMatches = 0;
            int solidBoundsMatches = 0;
            double[] heights = { 0, 2, 4, 5 };
            for (int i = 0; i < samples.Length; i++)
            {
                for (int j = 0; j < samples.Length; j++)
                {
                    for (int h = 0; h < heights.Length; h++)
                    {
                        Position point = new Position(samples[i], heights[h], samples[j]);
                        if (solid.ContainsPoint(point) == Oracle.SolidLContainsPoint(point))
                        {
                            solidPointMatches++;
                        }
                    }

                    WorldBounds box = new WorldBounds(samples[i] - 2, 1, samples[j] - 2,
                        samples[i] + 2, 3, samples[j] + 2);
                    if (solid.IntersectsBounds(box) == Oracle.LIntersectsBounds(
                            Oracle.FromWorldBounds(box), false))
                    {
                        solidBoundsMatches++;
                    }
                }
            }

            log.Assert(solidPointMatches == 144 && solidBoundsMatches == 36,
                CaseId, "solid-independent-grid",
                "pointMatches=" + solidPointMatches + "/144;boundsMatches=" + solidBoundsMatches + "/36");

            StaticEntity analyticEntity = new StaticEntity(43, new Position(5, 0, 7),
                new ShapeConfig(ShapeKind.Sphere, default, default, 3, 0));
            BakedCell[] analyticCells = { new BakedCell(0, 0), new BakedCell(1, 0) };
            var analytic = new StaticGeometry(analyticEntity, analyticCells,
                ReadOnlySpan<Position>.Empty, ReadOnlySpan<int>.Empty);
            ShapeConfig sphere = analyticEntity.BroadGeometry;
            log.Assert(!analytic.HasOriginalMesh &&
                Oracle.Approx(new Oracle.OracleBounds(2, -3, 4, 8, 3, 10), analytic.Bounds) &&
                analytic.OccupiedCells.Length == 2 &&
                analytic.ContainsPoint(new Position(5, 0, 7)) &&
                analytic.ContainsPoint(new Position(8, 0, 7)) &&
                !analytic.ContainsPoint(new Position(8.01, 0, 7)) &&
                analytic.IntersectsBounds(new WorldBounds(8, -1, 6, 10, 1, 8)) &&
                !analytic.IntersectsBounds(new WorldBounds(8.01, -1, 6, 10, 1, 8)),
                CaseId, "analytic-no-mesh-static",
                "sphere r=3 at (5,0,7);bounds and exact hit match oracle");
        }

        public static void StaticStableAcrossFrames(CheckLog log)
        {
            const string CaseId = "G07";
            StaticEntity entity = new StaticEntity(44, new Position(0, 0, 0),
                new ShapeConfig(ShapeKind.Box, new Position(12, 2, 12), new Position(24, 4, 24), 0, 0));
            var solid = new StaticGeometry(entity, lCells, BuildSolidLVertices(), BuildSolidLTriangles());
            Position probePoint = new Position(12, 2, 12);
            WorldBounds holeBox = new WorldBounds(10, 1, 10, 14, 3, 14);
            WorldBounds armBox = new WorldBounds(2, 1, 2, 6, 3, 6);
            int stable = 0;
            for (int frame = 0; frame < 200; frame++)
            {
                bool pointOk = solid.ContainsPoint(probePoint) == Oracle.SolidLContainsPoint(probePoint);
                bool holeOk = solid.IntersectsBounds(holeBox) == Oracle.LIntersectsBounds(
                    Oracle.FromWorldBounds(holeBox), false);
                bool armOk = solid.IntersectsBounds(armBox) == Oracle.LIntersectsBounds(
                    Oracle.FromWorldBounds(armBox), false);
                bool cellsOk = solid.OccupiedCells.Length == 5 &&
                    solid.Occupies(new BakedCell(0, 0)) && !solid.Occupies(new BakedCell(1, 1));
                bool boundsOk = Oracle.Approx(new Oracle.OracleBounds(0, 0, 0, 24, 4, 24), solid.Bounds);
                if (pointOk && holeOk && armOk && cellsOk && boundsOk)
                {
                    stable++;
                }
            }

            log.Assert(stable == 200, CaseId, "two-hundred-frames-no-rebuild",
                "stableFrames=" + stable + "/200;original mesh and baked cells never reconstructed");
        }

        private static Position[] BuildPlanarLVertices()
        {
            return new[]
            {
                new Position(0, 0, 0), new Position(24, 0, 0), new Position(24, 0, 8),
                new Position(8, 0, 8), new Position(8, 0, 24), new Position(0, 0, 24)
            };
        }

        private static int[] BuildPlanarLTriangles()
        {
            return new[] { 0, 1, 2, 0, 2, 3, 0, 3, 4, 0, 4, 5 };
        }

        private static Position[] BuildSolidLVertices()
        {
            Position[] polygon = BuildPlanarLVertices();
            var vertices = new Position[12];
            for (int i = 0; i < 6; i++)
            {
                vertices[i] = polygon[i];
                vertices[i + 6] = new Position(polygon[i].X, 4, polygon[i].Z);
            }

            return vertices;
        }

        private static int[] BuildSolidLTriangles()
        {
            var triangles = new List<int>();
            triangles.AddRange(new[] { 0, 2, 1, 0, 3, 2, 0, 4, 3, 0, 5, 4 });
            triangles.AddRange(new[] { 6, 7, 8, 6, 8, 9, 6, 9, 10, 6, 10, 11 });
            for (int i = 0; i < 6; i++)
            {
                int j = (i + 1) % 6;
                triangles.Add(i);
                triangles.Add(j);
                triangles.Add(j + 6);
                triangles.Add(i);
                triangles.Add(j + 6);
                triangles.Add(i + 6);
            }

            return triangles.ToArray();
        }
    }
}

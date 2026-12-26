using System.Collections.Generic;
using UnityEngine;

namespace O2.Horizon
{
    public readonly struct WorldGrid
    {
        public readonly float OriginX;
        public readonly float OriginZ;
        public readonly float CellSize;

        public WorldGrid(Vector3 origin, float cellSize)
        {
            OriginX = origin.x;
            OriginZ = origin.z;
            CellSize = Mathf.Max(1f, cellSize);
        }

        public bool Matches(WorldGrid other)
            => Mathf.Approximately(OriginX, other.OriginX)
            && Mathf.Approximately(OriginZ, other.OriginZ)
            && Mathf.Approximately(CellSize, other.CellSize);

        public CellCoord CoordAt(Vector3 worldPosition) => new CellCoord(
            Mathf.FloorToInt((worldPosition.x - OriginX) / CellSize),
            Mathf.FloorToInt((worldPosition.z - OriginZ) / CellSize));

        public Vector3 CellMin(CellCoord c) => new Vector3(OriginX + c.X * CellSize, 0f, OriginZ + c.Z * CellSize);

        public Vector3 CellCenter(CellCoord c) => new Vector3(
            OriginX + (c.X + 0.5f) * CellSize,
            0f,
            OriginZ + (c.Z + 0.5f) * CellSize);

        public Bounds CellBounds(CellCoord c, float height = 1000f)
            => new Bounds(CellCenter(c) + Vector3.up * height * 0.5f, new Vector3(CellSize, height, CellSize));

        public float DistanceXZ(Vector3 point, CellCoord c)
        {
            Vector3 min = CellMin(c);
            float dx = Mathf.Max(min.x - point.x, 0f, point.x - (min.x + CellSize));
            float dz = Mathf.Max(min.z - point.z, 0f, point.z - (min.z + CellSize));
            return Mathf.Sqrt(dx * dx + dz * dz);
        }

        public void CellsInCircle(Vector3 center, float radius, HashSet<CellCoord> results)
        {
            if (radius <= 0f)
                return;

            CellCoord min = CoordAt(new Vector3(center.x - radius, 0f, center.z - radius));
            CellCoord max = CoordAt(new Vector3(center.x + radius, 0f, center.z + radius));
            for (int x = min.X - 1; x <= max.X + 1; x++)
            for (int z = min.Z - 1; z <= max.Z + 1; z++)
            {
                var c = new CellCoord(x, z);
                if (DistanceXZ(center, c) <= radius)
                    results.Add(c);
            }
        }

        public void CellsAlongSegment(Vector3 a, Vector3 b, float radius, HashSet<CellCoord> results)
        {
            float length = Vector3.Distance(new Vector3(a.x, 0f, a.z), new Vector3(b.x, 0f, b.z));
            float step = CellSize * 0.5f;
            int samples = Mathf.Max(1, Mathf.CeilToInt(length / step));
            for (int i = 0; i <= samples; i++)
            {
                Vector3 p = Vector3.Lerp(a, b, (float)i / samples);
                CellsInCircle(p, radius, results);
            }
        }
    }
}

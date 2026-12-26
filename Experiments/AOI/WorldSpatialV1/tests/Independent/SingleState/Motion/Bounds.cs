using System;
using System.Collections.Generic;

namespace WorldSpatial.V1.Tests.Independent.SingleState.Motion
{
    /// <summary>只按冷体型、外部位姿和闭区间推导当前 B、登记 A 以及证书扫掠盒。</summary>
    internal readonly record struct Bounds(double MinX, double MinY, double MinZ, double MaxX, double MaxY, double MaxZ)
    {
        /// <summary>仅覆盖样本实际使用的竖直胶囊、球和绕 Y 轴的盒，拒绝未建模朝向。</summary>
        internal static Bounds At(Point p, Facing rotation, Body shape)
        {
            if (rotation != Facing.Identity && rotation != Facing.Yaw90)
            {
                throw new ArgumentException("Unmodelled rotation");
            }
            double sin = 2 * rotation.Y * rotation.W;
            double cos = 1 - 2 * rotation.Y * rotation.Y;
            double x = p.X + (cos * shape.Center.X + sin * shape.Center.Z);
            double z = p.Z + (cos * shape.Center.Z - sin * shape.Center.X);
            double y = p.Y + shape.Center.Y;
            (double dx, double dy, double dz) = shape.Kind switch
            {
                "Box" => ((Math.Abs(cos) * shape.Size.X + Math.Abs(sin) * shape.Size.Z) / 2,
                    shape.Size.Y / 2, (Math.Abs(sin) * shape.Size.X + Math.Abs(cos) * shape.Size.Z) / 2),
                "Sphere" => (shape.Radius, shape.Radius, shape.Radius),
                "Capsule" => (shape.Radius, shape.Height / 2, shape.Radius),
                _ => throw new ArgumentException("Unmodelled body")
            };
            return new Bounds(x - dx, y - dy, z - dz, x + dx, y + dy, z + dz);
        }

        internal Bounds Inflate(double margin) => new(MinX - margin, MinY - margin, MinZ - margin,
            MaxX + margin, MaxY + margin, MaxZ + margin);

        internal bool Contains(Bounds b) => MinX <= b.MinX && MinY <= b.MinY && MinZ <= b.MinZ
            && MaxX >= b.MaxX && MaxY >= b.MaxY && MaxZ >= b.MaxZ;

        internal Bounds Sweep(Point velocity, long ticks)
        {
            double duration = ticks / 1000d;
            double x = velocity.X * duration;
            double y = velocity.Y * duration;
            double z = velocity.Z * duration;
            return new Bounds(MinX + Math.Min(x, 0), MinY + Math.Min(y, 0), MinZ + Math.Min(z, 0),
                MaxX + Math.Max(x, 0), MaxY + Math.Max(y, 0), MaxZ + Math.Max(z, 0));
        }

        /// <summary>右端落在格线上时保留该格，极小负数除法下溢也属于负格。</summary>
        internal Cell[] Cells()
        {
            var result = new List<Cell>();
            for (int x = Grid(MinX); x <= Grid(MaxX); x++)
            {
                for (int z = Grid(MinZ); z <= Grid(MaxZ); z++)
                {
                    result.Add(new Cell(x, z));
                }
            }
            return result.ToArray();
        }

        private static int Grid(double n) => n < 0 && n / 8 == 0 ? -1 : checked((int)Math.Floor(n / 8));

        /// <summary>矩形视域精判。盒只取直角朝向，竖直胶囊与球用轴段到视域的最短距离。</summary>
        internal bool Hits(Rect rect, Watch view, Body shape)
        {
            if (shape.Kind == "Box")
            {
                return MaxX >= rect.MinX && MinX <= rect.MaxX && MaxZ >= rect.MinZ && MinZ <= rect.MaxZ
                    && MaxY >= view.MinY && MinY <= view.MaxY;
            }
            double cx = (MinX + MaxX) / 2;
            double cz = (MinZ + MaxZ) / 2;
            double dx = cx - Math.Clamp(cx, rect.MinX, rect.MaxX);
            double dz = cz - Math.Clamp(cz, rect.MinZ, rect.MaxZ);
            double dy = Math.Max(0, Math.Max(MinY + shape.Radius - view.MaxY, view.MinY - MaxY + shape.Radius));
            return dx * dx + dy * dy + dz * dz <= shape.Radius * shape.Radius;
        }
    }
}

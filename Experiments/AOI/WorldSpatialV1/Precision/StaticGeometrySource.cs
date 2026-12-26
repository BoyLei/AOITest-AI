using System;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;
using WorldSpatial.V1.Contracts;
using WorldSpatial.V1.Geometry;
using WorldSpatial.V1.Ports;
using WorldSpatial.V1.StaticIndex;

namespace WorldSpatial.V1.Precision
{
    /// <summary>同一静态原形、真实占格与网格证明的不可变快照。持有快照不代表键仍然存活。</summary>
    public sealed class StaticPrecisionGeometry
    {
        internal StaticPrecisionGeometry(StaticKey key, StaticGeometry geometry, double cellWidth,
            long proofVersion, bool isComplete)
        {
            Key = key;
            Geometry = geometry;
            CellWidth = cellWidth;
            ProofVersion = proofVersion;
            IsComplete = isComplete;
        }

        public StaticKey Key { get; }
        public StaticGeometry Geometry { get; }
        public double CellWidth { get; }
        public long ProofVersion { get; }
        /// <summary>仅当真实占格足以覆盖原形闭包且能够安全分类时为真。假值仍可作原形精判。</summary>
        public bool IsComplete { get; }
    }

    /// <summary>
    /// 单写者按完整键读取当前 A04 记录。每个冻结视图首次使用时才物化原形和证明，
    /// 弱键避免几何源延长已卸载视图及其共享占格池的寿命。
    /// </summary>
    public sealed class StaticGeometrySource
    {
        // 限制单次证明和外部格分类的工作量。超限时仍用完整原形精判。
        private const int MaxProofCells = 4096;
        private readonly StaticSpatialIndex index;
        private readonly ConditionalWeakTable<StaticObjectView, StaticPrecisionGeometry> snapshots = new();
        private readonly double cellWidth;
        private readonly long proofVersion;

        /// <summary>绑定本世界索引与实际冻结格宽。证明修订只随静态网格证明规则改变，不传世界发布版本。</summary>
        public StaticGeometrySource(StaticSpatialIndex index, double cellWidth, long proofVersion = 1)
        {
            ArgumentNullException.ThrowIfNull(index);
            if (!double.IsFinite(cellWidth) || cellWidth <= 0)
            {
                throw new ArgumentOutOfRangeException(nameof(cellWidth));
            }
            if (proofVersion < 0)
            {
                throw new ArgumentOutOfRangeException(nameof(proofVersion));
            }

            this.index = index;
            this.cellWidth = cellWidth;
            this.proofVersion = proofVersion;
        }

        /// <summary>先向 A04 核实当前完整身份，再复用快照。键失效或原形边界不可表示时返回 false 和 null。</summary>
        public bool TryGet(StaticKey key, [NotNullWhen(true)] out StaticPrecisionGeometry? input)
        {
            if (!TryPrepare(key, out input, out StaticObjectView? pending))
            {
                return false;
            }
            Retain(pending, input);
            return true;
        }

        /// <summary>借用已有快照或在局部构建新快照。精判临时读或回调失败时不写入几何源。</summary>
        internal bool TryPrepare(StaticKey key, [NotNullWhen(true)] out StaticPrecisionGeometry? input,
            out StaticObjectView? pending)
        {
            pending = null;
            input = null;
            if (!index.TryGet(key, out StaticObjectView? item))
            {
                return false;
            }
            if (snapshots.TryGetValue(item, out input))
            {
                return true;
            }

            StaticGeometry geometry;
            try
            {
                // 网格顶点已是世界坐标。无网格时由 A05 直接解释原始解析形状，包括点、线、面。
                geometry = new StaticGeometry(item.Entity, item.Cells, item.OriginalVertices, item.OriginalTriangles);
            }
            catch (ArgumentOutOfRangeException)
            {
                // A04 的有限分量在求世界边界时仍可能溢出，不能将不可用伪装成全外。
                return false;
            }

            input = new StaticPrecisionGeometry(key, geometry, cellWidth, proofVersion, CoversBounds(geometry));
            pending = item;
            return true;
        }

        internal void Retain(StaticObjectView? pending, StaticPrecisionGeometry input)
        {
            if (pending is not null)
            {
                snapshots.TryAdd(pending, input);
            }
        }

        private bool CoversBounds(StaticGeometry geometry)
        {
            ReadOnlySpan<BakedCell> cells = geometry.OccupiedCells;
            WorldBounds bounds = geometry.Bounds;
            ViewRect rect = new(bounds.MinX, bounds.MinZ, bounds.MaxX, bounds.MaxZ);
            if (cells.IsEmpty || cells.Length > MaxProofCells ||
                !TryGetClosedRange(rect, cellWidth, out CellKey first, out CellKey last) ||
                !TryGetCellRect(first, cellWidth, out ViewRect start) ||
                !TryGetCellRect(last, cellWidth, out ViewRect end) ||
                start.MinX > rect.MinX || start.MinZ > rect.MinZ || end.MaxX < rect.MaxX || end.MaxZ < rect.MaxZ)
            {
                return false;
            }

            long columns = (long)last.X - first.X + 1;
            long rows = (long)last.Z - first.Z + 1;
            if (columns > cells.Length / rows)
            {
                return false;
            }

            // A05 已去重。只数闭范围内的真实格，范围外的多余格不能抵消缺格。
            // 包括 Large 在内均不枚举外接矩形或补写登记。乘积已受实际格数约束。
            int covered = 0;
            foreach (BakedCell cell in cells)
            {
                if (!TryGetCellRect(new CellKey(IndexLayer.Static, cell.X, cell.Z), cellWidth, out _))
                {
                    return false;
                }
                if (cell.X >= first.X && cell.X <= last.X && cell.Z >= first.Z && cell.Z <= last.Z)
                {
                    covered++;
                }
            }
            return covered == columns * rows;
        }

        /// <summary>按世界闭轴约定求静态首尾格。端点无法表示时放弃覆盖证明，保留原形精判。</summary>
        private static bool TryGetClosedRange(ViewRect rect, double width, out CellKey first, out CellKey last)
        {
            (int Start, int EndInclusive) x;
            (int Start, int EndInclusive) z;
            try
            {
                x = WorldConventions.ClosedAxisCells(rect.MinX, rect.MaxX, width);
                z = WorldConventions.ClosedAxisCells(rect.MinZ, rect.MaxZ, width);
            }
            catch (ArgumentOutOfRangeException)
            {
                first = default;
                last = default;
                return false;
            }

            first = new CellKey(IndexLayer.Static, x.Start, z.Start);
            last = new CellKey(IndexLayer.Static, x.EndInclusive, z.EndInclusive);
            return true;
        }

        /// <summary>仅接受静态格和正有限格宽。最大格边界先提升为 double 再加一，避免整数回绕。</summary>
        private static bool TryGetCellRect(CellKey cell, double width, out ViewRect rect)
        {
            rect = default;
            if (cell.Layer != IndexLayer.Static || !double.IsFinite(width) || width <= 0)
            {
                return false;
            }

            double minX = (double)cell.X * width;
            double minZ = (double)cell.Z * width;
            double maxX = ((double)cell.X + 1.0) * width;
            double maxZ = ((double)cell.Z + 1.0) * width;
            if (!double.IsFinite(minX) || !double.IsFinite(minZ) ||
                !double.IsFinite(maxX) || !double.IsFinite(maxZ))
            {
                return false;
            }

            rect = new ViewRect(minX, minZ, maxX, maxZ);
            return true;
        }
    }
}

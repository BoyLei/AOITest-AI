using System;
using System.Collections.Generic;
using System.Linq;
using WorldSpatial.V1.Contracts;
using WorldSpatial.V1.Integration.Deadline;
using WorldSpatial.V1.Integration.PublicFacade;
using WorldSpatial.V1.Membership.LayerRouter;
using WorldSpatial.V1.Ports;
using WorldSpatial.V1.Precision;
using WorldSpatial.V1.Prediction.Safety;
using WorldSpatial.V1.Storage.Rows;

namespace WorldSpatial.V1.Tests.SingleState.Geometry
{
    /// <summary>采集一个发布版本的公共读回。精判只在目标拍和末拍读取，避免提前污染缓存。</summary>
    internal sealed class FrameReader
    {
        /// <summary>单实体世界批读的完整结果。</summary>
        internal sealed record Members(ReadCount Count, EntityHandle[] Handles);

        /// <summary>区分真实发布格和 A08 报告格。</summary>
        internal sealed record PublishedCell(CellKey Cell, Members Members);

        /// <summary>显式复制覆盖格，避免跨拍持有借用跨度。</summary>
        internal sealed record Coverage(bool Found, IndexLayer Layer, long Version, bool Complete, CellKey[] Cells);

        /// <summary>保留精判接口成功标志、裁剪原因、缓存及几何物化结果。</summary>
        internal sealed record Evaluation(bool Succeeded, PrecisionResult Result);

        /// <summary>一个观察者的粗态、归约态、批读及两次精判。</summary>
        internal sealed record Observer(ObserverHandle Handle, Zone State, bool Found, Zone Reduced,
            Members Visible, Members Preload, Evaluation Proved, Evaluation Fallback);

        /// <summary>保留完整实体、身份定位、A08/A18、时间轮、回调与真实计数，分离有效证与历史字段。</summary>
        internal sealed record State(long Tick, long Version, int Pending, int ObserverCount, int DenseCount,
            bool Found, EntityHandle ById, bool HasRow, HotRow Row, bool HasHandle, EntityHandle ByRow,
            bool Published, HostEntitySnapshot Snapshot, bool Routed, DynamicRoute Route, long RouterVersion,
            bool Certified, SafetyCertificate Certificate, TicketProbe.Receipt Receipt, PublishedCell[] Cells,
            Coverage Coverage, Coverage FallbackCoverage, Observer[] Observers,
            long ProcessedDue, long Issues, long Poses, long Rechecks, long Rebuilds, long RejectedDue,
            long PublishFailures, long ObserverSyncFailures, long AppointmentFailures, CallbackFailure[] CallbackFailures,
            long CallbackBatches, long CallbackChanges, int CallbackLeases, long PrecisionEvaluations);

        private readonly PublicAoiWorld world;
        private readonly BoxPrecisionView precision;
        private readonly TicketProbe tickets;

        internal FrameReader(PublicAoiWorld world, BoxPrecisionView precision)
        {
            this.world = world;
            this.precision = precision;
            tickets = new TicketProbe(world);
        }

        /// <summary>分别读取 A18 各格及注册表未报告的邻格，保持原始观察者顺序。</summary>
        internal State Capture(EntityHandle entity, IReadOnlyList<ObserverHandle> observers,
            TicketProbe.Receipt previous, bool evaluate)
        {
            bool published = world.TryGetPublishedEntity(entity, out HostEntitySnapshot snapshot);
            bool found = world.TryFindById(1, out EntityHandle byId);
            bool hasRow = world.Diagnostics.TryGetDenseRow(entity, out HotRow row);
            bool hasHandle = world.Diagnostics.TryGetDenseHandle(0, out EntityHandle byRow);
            bool routed = world.TryGetDynamicRoute(entity, out DynamicRoute route);
            bool certified = world.TryGetCertificate(entity, out SafetyCertificate certificate);
            TicketProbe.Receipt receipt = tickets.Read(world, entity, previous);
            CellKey[] registered = snapshot?.RegisteredCells ?? Array.Empty<CellKey>();
            PublishedCell[] cells = Enumerable.Range(-1, 3).Select(x => new CellKey(IndexLayer.Coarse, x, 0))
                .Union(registered).Select(ReadCell).ToArray();
            Coverage coverage = ReadCoverage(entity, true);
            Coverage fallbackCoverage = ReadCoverage(entity, false);
            Observer[] states = observers.Select(handle => ReadObserver(handle, entity, evaluate)).ToArray();
            return new State(world.NowTick, world.PublishedVersion, world.PendingStagedCount, world.ObserverCount,
                world.Diagnostics.DenseRowCount, found, byId, hasRow, row, hasHandle, byRow, published, snapshot,
                routed, route, world.LayerRouterVersion, certified, certificate, receipt, cells, coverage,
                fallbackCoverage, states, world.ProcessedDueCount, world.IssuedCertificateCount,
                world.PoseOnlySampleCount, world.RecheckCount, world.RebuildCount, world.RejectedDue,
                world.PublishFailures, world.ObserverSyncFailures, world.AppointmentFailures,
                world.CallbackFailures.ToArray(), world.Diagnostics.CallbackBatchCount,
                world.Diagnostics.CallbackChangeCount, world.Diagnostics.ActiveCallbackLeaseCount,
                world.PrecisionEvaluationCount);
        }

        private PublishedCell ReadCell(CellKey cell)
        {
            var buffer = new EntityHandle[1];
            ReadCount result = world.ReadPublishedCell(cell, buffer);
            return new PublishedCell(cell, new Members(result, buffer.Take(result.Written).ToArray()));
        }

        private Coverage ReadCoverage(EntityHandle entity, bool proved)
        {
            if (!world.TryBuildPrecisionCoverage(entity, proved, out PrecisionCoverage coverage))
            {
                return new Coverage(false, default, -1, false, Array.Empty<CellKey>());
            }
            return new Coverage(true, coverage.Layer, coverage.RegistrationVersion, coverage.IsComplete,
                coverage.Cells.ToArray());
        }

        private Observer ReadObserver(ObserverHandle handle, EntityHandle entity, bool evaluate)
        {
            Zone state = world.GetState(handle, entity);
            bool found = world.TryGetObserverZone(handle, entity, out Zone reduced);
            var visibleBuffer = new EntityHandle[1];
            var preloadBuffer = new EntityHandle[1];
            ReadCount visible = world.GetVisible(handle, visibleBuffer);
            ReadCount preload = world.GetPreload(handle, preloadBuffer);
            Evaluation proved = null;
            Evaluation fallback = null;
            if (evaluate)
            {
                proved = Evaluate(handle, entity, true);
                fallback = Evaluate(handle, entity, false);
            }
            return new Observer(handle, state, found, reduced,
                new Members(visible, visibleBuffer.Take(visible.Written).ToArray()),
                new Members(preload, preloadBuffer.Take(preload.Written).ToArray()), proved, fallback);
        }

        private Evaluation Evaluate(ObserverHandle handle, EntityHandle entity, bool proved)
        {
            bool success = world.TryEvaluatePrecision(handle, entity, precision, proved, out PrecisionResult result);
            return new Evaluation(success, result);
        }
    }
}

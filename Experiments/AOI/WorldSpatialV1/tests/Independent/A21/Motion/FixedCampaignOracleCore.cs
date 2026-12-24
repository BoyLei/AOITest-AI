using System;
using System.Collections.Generic;
using WorldSpatial.V1.Contracts;

namespace WorldSpatial.V1.Independent.A21Motion;

/// <summary>
/// A21 固定 motion/joint campaign 的独立真值引擎：从公开 campaign 输入描述与冻结合同
/// 推导真实坐标、登记格 G、粗区带、净变化、最早触边/计划余期/世界期限与计数；不调用产品算法。
/// </summary>
internal sealed partial class FixedCampaignOracle
{
    private readonly List<ModelEntity> entityList = new List<ModelEntity>();
    private readonly Dictionary<string, ModelEntity> entities = new Dictionary<string, ModelEntity>(StringComparer.Ordinal);
    private readonly Dictionary<string, ModelObserver> observers = new Dictionary<string, ModelObserver>(StringComparer.Ordinal);
    private readonly HashSet<string> staticPackages = new HashSet<string>(StringComparer.Ordinal);
    private readonly List<ModelOp> pending = new List<ModelOp>();
    private List<GridCell> probeCells = new List<GridCell>();
    private int fineLimit;
    private int coarseLimit;
    private int coarseRatio;
    private long predictionLimit;
    private string providerKind = "";
    private long version;
    private long nowTick;
    private long poseOnlyCount;
    private long processedDueCount;
    private long predictionCount;
    private long issuedCount;
    private long rebuildCount;
    private bool fallbackThisFrame;

    /// <summary>构造指定固定 campaign 与 provider 的独立真值帧列表。</summary>
    public static List<ModelFrame> Build(string campaignId, string provider)
    {
        FixedCampaignOracle oracle = new FixedCampaignOracle();
        oracle.Configure(campaignId);
        oracle.providerKind = provider;
        List<CampaignFrameScript> script = campaignId == "motion"
            ? CampaignScripts.BuildMotion()
            : CampaignScripts.BuildJoint();
        List<ModelFrame> frames = new List<ModelFrame>();
        for (int index = 0; index < script.Count; index++)
        {
            CampaignFrameScript frameScript = script[index];
            long versionBefore = oracle.version;
            oracle.fallbackThisFrame = false;
            // 先保留旧票身份，再受理当前帧；重新预约或撤销均使旧票无效。
            oracle.nowTick = frameScript.Tick;
            List<(ModelEntity Entity, long Revision)> due = new();
            foreach (ModelEntity entity in oracle.entityList)
            {
                if (entity.Present && entity.HasAppt && entity.ApptDue <= frameScript.Tick)
                {
                    due.Add((entity, entity.TicketSerial));
                }
            }
            oracle.pending.Clear();
            foreach (ModelOp op in frameScript.Ops)
            {
                if (op.Kind == "AbortPending")
                {
                    oracle.pending.Clear();
                }
                else if (op.Kind == "FallbackToReference")
                {
                    oracle.providerKind = "Reference";
                    oracle.fallbackThisFrame = true;
                }
                else if (op.Kind != "CommitPending")
                {
                    oracle.pending.Add(op);
                }
            }
            // 此固定脚本所有帧中的样本都发生真实变化；只有末帧/纯到期帧可能无输入。
            bool inputChanged = oracle.pending.Count != 0;
            foreach (ModelOp op in oracle.pending)
            {
                oracle.Apply(op);
            }
            long beforeDue = oracle.processedDueCount;
            oracle.ProcessDue(due);
            bool publish = inputChanged || oracle.processedDueCount != beforeDue;
            oracle.version = versionBefore + (publish ? 1 : 0);
            string tickStatus = publish ? "Published" : "Unchanged";
            frames.Add(oracle.CaptureFrame(index, frameScript.Tick, frameScript.Kind, tickStatus, versionBefore));
        }

        return frames;
    }

    private void Configure(string campaignId)
    {
        if (campaignId == "motion")
        {
            fineLimit = 64;
            coarseLimit = 16;
            coarseRatio = 2;
            predictionLimit = 200;
            probeCells = new List<GridCell>
            {
                new GridCell(0, 0), new GridCell(1, 0), new GridCell(2, 0), new GridCell(0, 1),
                new GridCell(1, 1), new GridCell(2, 1), new GridCell(0, 2), new GridCell(3, 0)
            };
        }
        else
        {
            fineLimit = 1;
            coarseLimit = 1;
            coarseRatio = 2;
            predictionLimit = 200;
            probeCells = new List<GridCell>
            {
                new GridCell(-2, 0), new GridCell(-1, 0), new GridCell(0, 0), new GridCell(1, 0),
                new GridCell(2, 0), new GridCell(3, 0), new GridCell(0, 1), new GridCell(1, 1),
                new GridCell(2, 1), new GridCell(0, 2), new GridCell(1, 2), new GridCell(3, 1),
                new GridCell(5, 1)
            };
        }
    }

    private void ProcessDue(List<(ModelEntity Entity, long Revision)> due)
    {
        foreach ((ModelEntity entity, long revision) in due)
        {
            if (!entity.Present || !entity.HasAppt || entity.TicketSerial != revision ||
                !entity.HasPlan || entity.Plan.Revision != entity.ApptMotionRev)
            {
                continue;
            }
            processedDueCount++;
            ApplyActualAtCurrent(entity);
            IssueAttempt(entity);
        }
    }

    private void ApplyActualAtCurrent(ModelEntity entity)
    {
        if (TruthGeometry.CoversTight(entity.Coverage, entity.Position, entity.Shape, entity.Orientation))
        {
            return;
        }

        Rebuild(entity);
    }

    private void Rebuild(ModelEntity entity)
    {
        entity.G = TruthGeometry.FatCells(entity.Position, entity.Shape, entity.Orientation, TruthGeometry.CellWidth);
        entity.Coverage = new HashSet<GridCell>(entity.G);
        entity.Route = TruthGeometry.RouteOf(entity.Coverage, fineLimit, coarseLimit, coarseRatio);
        rebuildCount++;
    }

    private bool IssueAttempt(ModelEntity entity)
    {
        predictionCount++;
        bool ok = TryIssue(entity, nowTick);
        if (ok)
        {
            issuedCount++;
        }

        return ok;
    }

    private bool TryIssue(ModelEntity entity, long now)
    {
        if (!entity.Present || !entity.HasPlan)
        {
            ClearEvidence(entity);
            return false;
        }

        MotionPlan plan = entity.Plan;
        if (plan.Trust != MotionTrust.GuaranteedLinear || plan.ValidUntilTick <= now)
        {
            ClearEvidence(entity);
            return false;
        }

        long horizon = Math.Min(predictionLimit, plan.ValidUntilTick - now);
        long edgeTicks = TruthGeometry.EdgeTicks(
            entity.Position,
            entity.Shape,
            entity.Orientation,
            entity.Coverage,
            plan.VelocityPerSecond,
            1000);
        if (edgeTicks < horizon)
        {
            horizon = edgeTicks;
        }

        if (horizon <= 0)
        {
            ClearEvidence(entity);
            return false;
        }

        entity.HasCert = true;
        entity.Issued = now;
        entity.Expires = now + horizon;
        entity.Horizon = horizon;
        entity.CertPlanRevision = plan.Revision;
        entity.CertStart = entity.Position;
        entity.CertIssued = now;
        if (plan.VelocityPerSecond.X != 0 || plan.VelocityPerSecond.Z != 0)
        {
            entity.TicketSerial++;
            entity.HasAppt = true;
            entity.ApptDue = entity.Expires;
            entity.ApptMotionRev = plan.Revision;
        }
        else
        {
            entity.HasAppt = false;
        }

        return true;
    }

    private static void ClearEvidence(ModelEntity entity)
    {
        entity.HasCert = false;
        entity.HasAppt = false;
    }

    private static bool IsOnPath(ModelEntity entity, Position position, long tick)
    {
        if (!entity.HasCert)
        {
            return false;
        }

        double seconds = (tick - entity.CertIssued) / 1000.0;
        double expectedX = entity.CertStart.X + entity.Plan.VelocityPerSecond.X * seconds;
        double expectedY = entity.CertStart.Y + entity.Plan.VelocityPerSecond.Y * seconds;
        double expectedZ = entity.CertStart.Z + entity.Plan.VelocityPerSecond.Z * seconds;
        double dx = position.X - expectedX;
        double dy = position.Y - expectedY;
        double dz = position.Z - expectedZ;
        return dx * dx + dy * dy + dz * dz <= 1e-18;
    }
}

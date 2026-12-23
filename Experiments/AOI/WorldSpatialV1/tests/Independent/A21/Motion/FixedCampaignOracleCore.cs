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
            oracle.ProcessTick(frameScript.Tick);
            string tickStatus = oracle.version != versionBefore ? "Published" : "Unchanged";
            oracle.fallbackThisFrame = false;
            for (int opIndex = 0; opIndex < frameScript.Ops.Count; opIndex++)
            {
                oracle.Apply(frameScript.Ops[opIndex]);
            }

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

    private void ProcessTick(long tick)
    {
        if (tick > nowTick)
        {
            nowTick = tick;
        }

        List<ModelEntity> due = new List<ModelEntity>();
        for (int index = 0; index < entityList.Count; index++)
        {
            ModelEntity entity = entityList[index];
            if (entity.Present && entity.HasAppt && entity.ApptDue <= nowTick)
            {
                due.Add(entity);
            }
        }

        for (int index = 0; index < due.Count; index++)
        {
            ModelEntity entity = due[index];
            if (!entity.Present || !entity.HasPlan || entity.Plan.Revision != entity.ApptMotionRev)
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
        version++;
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

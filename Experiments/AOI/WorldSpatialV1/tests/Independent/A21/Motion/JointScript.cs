using System;
using System.Collections.Generic;
using WorldSpatial.V1.Contracts;

namespace WorldSpatial.V1.Independent.A21Motion;

/// <summary>固定 joint campaign 的输入时间线（18 帧，含运动/时钟/截止/迁移部分）。</summary>
internal static class JointScript
{
    public static List<CampaignFrameScript> Build()
    {
        List<CampaignFrameScript> frames = new List<CampaignFrameScript>();
        CampaignFrameScript first = new CampaignFrameScript { Tick = 0, Kind = "joint-initial" };
        first.Ops.Add(new ModelOp { Kind = "ImportStatic", Key = "scene-core" });
        first.Ops.Add(new ModelOp { Kind = "ImportStatic", Key = "scene-dup" });
        first.Ops.Add(ScriptOps.Register("camA", CampaignScripts.View(0, 0, 2, 0)));
        first.Ops.Add(ScriptOps.Register("camB", CampaignScripts.View(1, 0, 3, 0)));
        first.Ops.Add(ScriptOps.Register("camC", CampaignScripts.View(1, 1, 2, 1)));
        first.Ops.Add(ScriptOps.Create("actor", CampaignScripts.Pos(4, 0, 4), CampaignScripts.Box(1, 1, 1)));
        first.Ops.Add(ScriptOps.Create("large", CampaignScripts.Pos(20, 0, 4), CampaignScripts.Box(1, 1, 1)));
        first.Ops.Add(ScriptOps.Create("rotator", CampaignScripts.Pos(12, 0, 4), CampaignScripts.Box(1, 1, 1)));
        first.Ops.Add(ScriptOps.Create("guest", CampaignScripts.Pos(12, 0, 12), CampaignScripts.Box(1, 1, 1)));
        first.Ops.Add(ScriptOps.Create("abort", CampaignScripts.Pos(28, 0, 4), CampaignScripts.Box(1, 1, 1)));
        first.Ops.Add(ScriptOps.SetMotion("actor", CampaignScripts.Plan(1, 0, 0, 1000, 1)));
        first.Ops.Add(ScriptOps.SetMotion("rotator", CampaignScripts.Plan(1, 0, 0, 1000, 1)));
        first.Ops.Add(ScriptOps.UpdateLayerCoverage("large", CampaignScripts.Cell(-2, 0), CampaignScripts.Cell(0, 0)));
        frames.Add(first);
        for (long tick = 20; tick <= 340; tick += 20)
        {
            CampaignFrameScript frame = new CampaignFrameScript { Tick = tick, Kind = KindOf(tick) };
            if (tick == 220)
            {
                frame.Ops.Add(ScriptOps.StageSetPosition("abort", CampaignScripts.Pos(20, 0, 4)));
                frame.Ops.Add(ScriptOps.AbortPending());
            }

            if (tick == 300)
            {
                frame.Ops.Add(new ModelOp { Kind = "UnloadStatic", Key = "scene-dup" });
            }

            if (tick == 320)
            {
                frame.Ops.Add(ScriptOps.FallbackToReference());
            }

            if (tick <= 180)
            {
                frame.Ops.Add(ScriptOps.SetPosition("actor", CampaignScripts.Pos(4.0 + tick / 1000.0, 0, 4)));
            }

            if (tick == 220)
            {
                frame.Ops.Add(ScriptOps.SetPosition("actor", CampaignScripts.Pos(4.22, 0, 4)));
            }

            if (tick == 240)
            {
                frame.Ops.Add(ScriptOps.SetMotion("actor", CampaignScripts.Plan(2, 0, 0, 1000, 2)));
                frame.Ops.Add(ScriptOps.SetPosition("abort", CampaignScripts.Pos(20, 0, 4)));
            }

            if (tick >= 260 && tick <= 320)
            {
                frame.Ops.Add(ScriptOps.SetPosition("actor", CampaignScripts.Pos(4.22 + 2.0 * (tick - 240) / 1000.0, 0, 4)));
            }

            if (tick == 100)
            {
                frame.Ops.Add(ScriptOps.UpdateLayerCoverage("large", CampaignScripts.Cell(1, 0), CampaignScripts.Cell(3, 0)));
            }

            if (tick == 120)
            {
                frame.Ops.Add(ScriptOps.SetOrientation("rotator", new Rotation(0, Math.Sqrt(0.5), 0, Math.Sqrt(0.5))));
            }

            if (tick == 160)
            {
                frame.Ops.Add(ScriptOps.SetShape("rotator", CampaignScripts.Box(3, 3, 3)));
            }

            if (tick == 260)
            {
                frame.Ops.Add(ScriptOps.StageSetPosition("abort", CampaignScripts.Pos(12, 0, 12)));
                frame.Ops.Add(ScriptOps.StageObserverUpdate("camA", CampaignScripts.View(0, 0, 0, 1)));
                frame.Ops.Add(ScriptOps.CommitPending());
            }

            if (tick == 280)
            {
                frame.Ops.Add(ScriptOps.Remove("large"));
                frame.Ops.Add(ScriptOps.UpdateLayerCoverage("large", CampaignScripts.Cell(0, 0)));
                frame.Ops.Add(ScriptOps.Create("rebornLarge", CampaignScripts.Pos(4, 0, 4), CampaignScripts.Box(1, 1, 1)));
            }

            frames.Add(frame);
        }

        return frames;
    }

    private static string KindOf(long tick)
    {
        switch (tick)
        {
            case 100:
                return "large-move";
            case 120:
                return "turn";
            case 160:
                return "shape-change";
            case 200:
                return "due-actor";
            case 220:
                return "sample-after-due-abort";
            case 240:
                return "replan-apply-aborted";
            case 260:
                return "batch";
            case 280:
                return "large-death-rebirth";
            case 300:
                return "static-unload";
            case 320:
                return "fallback-reference";
            case 340:
                return "joint-final";
            default:
                return "sample";
        }
    }
}

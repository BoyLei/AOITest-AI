using System.Collections.Generic;
using WorldSpatial.V1.Contracts;

namespace WorldSpatial.V1.Independent.A21Motion;

/// <summary>固定 motion campaign 的输入时间线（真实 A10/A12/A11 时间线，33 帧）。</summary>
internal static class MotionScript
{
    public static List<CampaignFrameScript> Build()
    {
        List<CampaignFrameScript> frames = new List<CampaignFrameScript>();
        CampaignFrameScript first = new CampaignFrameScript { Tick = 0, Kind = "motion-initial" };
        first.Ops.Add(new ModelOp { Kind = "ImportStatic", Key = "scene-core" });
        first.Ops.Add(new ModelOp { Kind = "ImportStatic", Key = "scene-dup" });
        first.Ops.Add(ScriptOps.Register("west", CampaignScripts.View(0, 0, 0, 1)));
        first.Ops.Add(ScriptOps.Register("east", CampaignScripts.View(1, 0, 1, 1)));
        first.Ops.Add(ScriptOps.Create("edge", CampaignScripts.Pos(7.0, 0, 4), CampaignScripts.Box(1, 1, 1)));
        first.Ops.Add(ScriptOps.Create("limit", CampaignScripts.Pos(4.0, 0, 4), CampaignScripts.Box(1, 1, 1)));
        first.Ops.Add(ScriptOps.Create("slow", CampaignScripts.Pos(12.0, 0, 12), CampaignScripts.Box(1, 1, 1)));
        first.Ops.Add(ScriptOps.Create("wake", CampaignScripts.Pos(4.0, 0, 8), CampaignScripts.Box(1, 1, 1)));
        first.Ops.Add(ScriptOps.Create("inv", CampaignScripts.Pos(15.0, 0, 12), CampaignScripts.Box(1, 1, 1)));
        first.Ops.Add(ScriptOps.Create("batch", CampaignScripts.Pos(20.0, 0, 4), CampaignScripts.Box(1, 1, 1)));
        first.Ops.Add(ScriptOps.SetMotion("edge", CampaignScripts.Plan(5, 0, 0, 1000, 1)));
        first.Ops.Add(ScriptOps.SetMotion("limit", CampaignScripts.Plan(1, 0, 0, 50, 1)));
        first.Ops.Add(ScriptOps.SetMotion("slow", CampaignScripts.Plan(1, 0, 0, 1000, 1)));
        first.Ops.Add(ScriptOps.SetMotion("wake", CampaignScripts.Plan(0, 0, 0, 1000, 1)));
        first.Ops.Add(ScriptOps.SetMotion("inv", CampaignScripts.Plan(2, 0, 0, 1000, 1)));
        frames.Add(first);
        for (long tick = 10; tick <= 320; tick += 10)
        {
            CampaignFrameScript frame = new CampaignFrameScript { Tick = tick, Kind = KindOf(tick) };
            if (tick == 140)
            {
                frame.Ops.Add(ScriptOps.StageSetPosition("batch", CampaignScripts.Pos(20.5, 0, 4)));
                frame.Ops.Add(ScriptOps.AbortPending());
            }

            if (tick == 270)
            {
                frame.Ops.Add(ScriptOps.FallbackToReference());
            }

            if (tick <= 90)
            {
                frame.Ops.Add(ScriptOps.SetPosition("edge", CampaignScripts.Pos(7.0 + 5.0 * tick / 1000.0, 0, 4)));
            }

            if (tick == 100)
            {
                frame.Ops.Add(ScriptOps.SetPosition("edge", CampaignScripts.Pos(7.5, 0, 4)));
            }

            if (tick == 120)
            {
                frame.Ops.Add(ScriptOps.SetMotion("edge", CampaignScripts.Plan(2, 0, 0, 1000, 2)));
            }

            if (tick >= 130 && tick <= 310)
            {
                frame.Ops.Add(ScriptOps.SetPosition("edge", CampaignScripts.Pos(7.5 + 2.0 * (tick - 120) / 1000.0, 0, 4)));
            }

            if (tick <= 40)
            {
                frame.Ops.Add(ScriptOps.SetPosition("limit", CampaignScripts.Pos(4.0 + tick / 1000.0, 0, 4)));
            }

            if (tick == 60)
            {
                frame.Ops.Add(ScriptOps.SetMotion("limit", CampaignScripts.Plan(1, 0, 0, 1000, 2)));
            }

            if (tick >= 70 && tick <= 240)
            {
                frame.Ops.Add(ScriptOps.SetPosition("limit", CampaignScripts.Pos(4.04 + (tick - 60) / 1000.0, 0, 4)));
            }

            if (tick <= 190)
            {
                frame.Ops.Add(ScriptOps.SetPosition("slow", CampaignScripts.Pos(12.0 + tick / 1000.0, 0, 12)));
            }

            if (tick == 120)
            {
                frame.Ops.Add(ScriptOps.SetMotion("wake", CampaignScripts.Plan(0, 0, 2, 1000, 2)));
            }

            if (tick >= 130 && tick <= 310)
            {
                frame.Ops.Add(ScriptOps.SetPosition("wake", CampaignScripts.Pos(4, 0, 8.0 + 2.0 * (tick - 120) / 1000.0)));
            }

            if (tick == 150)
            {
                frame.Ops.Add(ScriptOps.InvalidateMotion("inv"));
                frame.Ops.Add(ScriptOps.SetPosition("batch", CampaignScripts.Pos(20.5, 0, 4)));
            }

            if (tick == 160 || tick == 170 || tick == 180)
            {
                frame.Ops.Add(ScriptOps.SetPosition("inv", CampaignScripts.Pos(15.0 + (tick - 150) / 1000.0, 0, 12)));
            }

            frames.Add(frame);
        }

        return frames;
    }

    private static string KindOf(long tick)
    {
        switch (tick)
        {
            case 50:
                return "due-plan-limit";
            case 100:
                return "due-edge-cross";
            case 120:
                return "replan";
            case 140:
                return "abort-batch";
            case 150:
                return "invalidate-and-abort-apply";
            case 200:
                return "due-world-limit";
            case 270:
                return "fallback-reference";
            case 320:
                return "due-recheck";
            default:
                return "sample";
        }
    }
}

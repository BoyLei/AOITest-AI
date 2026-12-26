using System;
using System.Collections.Generic;
using WorldSpatial.V1.Integration.World;

namespace WorldSpatial.V1.Independent.A21Motion;

/// <summary>测试侧故障负控执行器：向同一具名断言注入漏报、区带漏报、错真值或非法 provider 观察值。</summary>
internal static class FaultScenarios
{
    public static string ExpectedAssertion(string faultName)
    {
        switch (faultName)
        {
            case "fault-drop-boundary-cell":
                return "MOTION.FishMMO.FIXED.EDGE.CROSS.CELLS";
            case "fault-center-threshold":
                return "MOTION.FishMMO.FIXED.EDGE.DUE.100";
            case "fault-zone-miss":
                return "MOTION.FishMMO.FIXED.EDGE.ZONE.EAST";
            case "fault-provider-fallback":
                return "MOTION.FishMMO.FIXED.CONTINUITY.FISH";
            default:
                return "";
        }
    }

    public static void Run(string faultName)
    {
        Faults.Active = faultName;
        try
        {
            string tag = "MOTION.FishMMO.";
            Dictionary<long, WorldFrameReadout> frames = FixedCampaignChecks.RunDriver("motion", "FishMMO");
            switch (faultName)
            {
                case "fault-drop-boundary-cell":
                    MotionFixedChecks.AssertEdgeCrossing(frames[100], tag);
                    break;
                case "fault-center-threshold":
                    MotionFixedChecks.AssertEdgeDueAndThresholds(frames[0], tag);
                    break;
                case "fault-zone-miss":
                    MotionFixedChecks.AssertEdgeCrossingZones(frames[100], tag);
                    break;
                case "fault-provider-fallback":
                    MotionFixedChecks.AssertContinuity(frames, tag);
                    break;
                default:
                    throw new MotionAssertionException("FAULT.UNKNOWN", "unknown fault " + faultName);
            }
        }
        finally
        {
            Faults.Active = "";
        }
    }
}

using System;

namespace WorldSpatial.V1.Independent.A21Motion;

/// <summary>A21 Motion 分包非作者独立验收执行器：固定 campaign 全帧真值与补充合同边界，另含可撤故障负控。</summary>
internal static class Program
{
    public static int Main(string[] args)
    {
        if (args.Length == 2 && args[0] == "--fault")
        {
            return RunFault(args[1]);
        }

        if (args.Length == 1 && args[0] == "--same-tick")
        {
            Suite.RunCase("M06_SAME_TICK_REPLAN_AND_REBIRTH", M06OldTicketCheck.CheckSameTickReplacement);
            return ReportResult();
        }
        if (args.Length != 0)
        {
            Console.Error.WriteLine("Usage: Independent [--same-tick | --fault <fault-name>]");
            return 2;
        }

        Suite.RunCase("FIXED_MOTION_REFERENCE", () => FixedCampaignChecks.VerifyCampaign("motion", "Reference"));
        Suite.RunCase("FIXED_MOTION_FISHMMO", () => FixedCampaignChecks.VerifyCampaign("motion", "FishMMO"));
        Suite.RunCase("FIXED_JOINT_REFERENCE", () => FixedCampaignChecks.VerifyCampaign("joint", "Reference"));
        Suite.RunCase("FIXED_JOINT_FISHMMO", () => FixedCampaignChecks.VerifyCampaign("joint", "FishMMO"));
        Suite.RunCase("M01_TRAJECTORY_CONTINUATION", M01Check.Run);
        Suite.RunCase("M02_WINDOW_ZERO_CHECK_AND_REVERSE", M02Check.Run);
        Suite.RunCase("M03_EDGE_AND_PLAN_LIMIT", M03Check.Run);
        Suite.RunCase("M03_DIRECTION_AND_ZERO_AXIS", M03DirectionCheck.Run);
        Suite.RunCase("M06_REGION_LIMITS_AND_EARLIER", M03RegionCheck.Run);
        Suite.RunCase("M04_ACTUAL_CROSSING", M04CrossingCheck.Run);
        Suite.RunCase("M04_PLAN_STOP_NO_MIGRATION", M04PlanStopCheck.Run);
        Suite.RunCase("M04_REVOKE_AND_RECOMPUTE", M04RevokeCheck.Run);
        Suite.RunCase("M05_MULTI_CELL_CROSSING", M05Check.Run);
        Suite.RunCase("M05_REVERSE_COVERAGE_RESET", M05ReverseCheck.Run);
        Suite.RunCase("M06_SCHEDULE_FAIRNESS_TWO_PROVIDERS", M06ScheduleCheck.Run);
        Suite.RunCase("M06_SIMULTANEOUS_CLOCK_SKIP_WAKE", M06SimultaneousCheck.Run);
        Suite.RunCase("M06_OLD_TICKET_REARM", M06OldTicketCheck.Run);
        Suite.RunCase("M06_SAME_TICK_REPLAN_AND_REBIRTH", M06OldTicketCheck.CheckSameTickReplacement);
        Suite.RunCase("M06_SAME_SLOT_REBIRTH", M06RebirthCheck.Run);
        Suite.RunCase("M06_TWO_WORLD_ISOLATION", M06TwoWorldCheck.Run);
        return ReportResult();
    }

    private static int ReportResult()
    {
        int passed = Suite.Cases - Suite.Failures;
        Console.WriteLine("INDEPENDENT_RESULT cases=" + Suite.Cases + " passed=" + passed + " failed=" + Suite.Failures +
            " assertions=" + Suite.Assertions + " frames=" + Suite.Frames);
        if (Suite.FirstError.Length > 0)
        {
            Console.WriteLine("FIRST_ERROR=" + Suite.FirstError);
        }

        return Suite.Failures == 0 ? 0 : 1;
    }

    private static int RunFault(string faultName)
    {
        string expected = FaultScenarios.ExpectedAssertion(faultName);
        if (expected.Length == 0)
        {
            Console.WriteLine("UNKNOWN_FAULT " + faultName);
            return 5;
        }

        try
        {
            FaultScenarios.Run(faultName);
            Console.WriteLine("FAULT_NOT_HIT fault=" + faultName + " expected=" + expected);
            return 4;
        }
        catch (MotionAssertionException exception)
        {
            if (exception.AssertionId == expected)
            {
                Console.WriteLine("RED_HIT assertion=" + exception.AssertionId + " fault=" + faultName);
                return 3;
            }

            Console.WriteLine("FAULT_MISMATCH fault=" + faultName + " expected=" + expected + " actual=" + exception.AssertionId);
            return 5;
        }
        catch (Exception exception)
        {
            Console.WriteLine("FAULT_ERROR fault=" + faultName + " " + exception.GetType().Name + ": " + exception.Message);
            return 5;
        }
    }
}

using System;
using WorldSpatial.V1.Deadline;

namespace A23R0Independent;

/// <summary>测试侧可撤负控清单：注入单类错误并断言命中指定独立断言标签；撤除后正常档全绿。</summary>
internal static class Negative
{
    public static readonly string[] Names = new[]
    {
        "fake-off",
        "instantaneous-only",
        "off-residual-cert",
        "off-no-recheck",
        "off-no-net-diff",
        "on-default-off"
    };

    public static string ExpectedLabel(string name)
    {
        switch (name)
        {
            case "fake-off":
                return "off.fish.setMotion.noPredictionAndNoCertificate";
            case "instantaneous-only":
                return "off.fish.setMotion.realGuaranteedLinearPlanStored";
            case "off-residual-cert":
                return "off.fish.residue.afterAdd";
            case "off-no-recheck":
                return "off.fish.ordinary.sameCellRecheckPublished";
            case "off-no-net-diff":
                return "off.fish.crossCell.dualObserversNetBatches";
            case "on-default-off":
                return "on.fish.default.predictionAndCertificateActive";
            default:
                return "";
        }
    }

    public static int Run(string name)
    {
        if (Array.IndexOf(Names, name) < 0)
        {
            Console.WriteLine("FAULT " + name + " UNKNOWN");
            Console.Error.WriteLine("FAULT " + name + " UNKNOWN");
            return 2;
        }
        Fault.Set(name);
        Check.BeginProvider("negative");
        try
        {
            RunScenario(name);
            string notHit = "FAULT " + name + " NOT_HIT expected=" + ExpectedLabel(name);
            Console.WriteLine(notHit);
            Console.Error.WriteLine(notHit);
            return 2;
        }
        catch (AssertionFailureException exception)
        {
            bool hit = string.Equals(exception.Label, ExpectedLabel(name), StringComparison.Ordinal);
            string line = "FAULT " + name + " " + (hit ? "HIT" : "MISMATCH") + " " + exception.Label + " | actual=" + exception.Detail;
            Console.WriteLine(line);
            Console.Error.WriteLine(line);
            return hit ? 1 : 2;
        }
        catch (Exception exception)
        {
            string line = "FAULT " + name + " ERROR " + exception.GetType().Name + ": " + exception.Message;
            Console.WriteLine(line);
            Console.Error.WriteLine(line);
            return 3;
        }
    }

    private static void RunScenario(string name)
    {
        switch (name)
        {
            case "fake-off":
            case "instantaneous-only":
            case "off-residual-cert":
            case "off-no-recheck":
                ScenariosOff.RunOffMotion(DeadlineProviderKind.FishMMO, "fish");
                return;
            case "off-no-net-diff":
                ScenariosOff.RunOffOrdinary(DeadlineProviderKind.FishMMO, "fish");
                return;
            case "on-default-off":
                ScenariosOn.RunForProvider(DeadlineProviderKind.FishMMO);
                return;
            default:
                throw new InvalidOperationException("unknown fault " + name);
        }
    }
}

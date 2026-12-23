using System;
using WorldSpatial.V1.Deadline;
using WorldSpatial.V1.Integration.World;

namespace A21SelfTest;

/// <summary>负控执行入口与作者自测总入口。</summary>
internal static partial class Program
{
    private static readonly string[] faultNames =
    {
        "miss-due", "wrong-zone", "fake-bucket", "borrow-tamper", "layer-label", "callback-reentry-pollute"
    };

    private static void ExecuteFaultScenario(string fault)
    {
        switch (fault)
        {
            case "miss-due":
            {
                CheckMissDue(fault);
                break;
            }
            case "wrong-zone":
            {
                CheckWrongZone(fault);
                break;
            }
            case "fake-bucket":
            {
                CheckFakeBucket(fault);
                break;
            }
            case "borrow-tamper":
            {
                CheckBorrow(fault);
                break;
            }
            case "layer-label":
            {
                CheckLayerLabel(fault);
                break;
            }
            case "callback-reentry-pollute":
            {
                CheckReentryPollute(fault);
                break;
            }
            default:
            {
                throw new ArgumentOutOfRangeException(nameof(fault));
            }
        }
    }

    private static int RunSingleFault(string name)
    {
        bool known = false;
        for (int i = 0; i < faultNames.Length; i++)
        {
            if (faultNames[i] == name)
            {
                known = true;
            }
        }

        if (!known)
        {
            Console.Error.WriteLine("A21 NEGATIVE unknown fault " + name);
            return 2;
        }

        try
        {
            ExecuteFaultScenario(name);
            Console.WriteLine("A21 NEGATIVE " + name + " MISS");
            return 2;
        }
        catch (InvalidOperationException exception)
        {
            if (exception.Message.StartsWith("FAIL neg." + name + ".", StringComparison.Ordinal))
            {
                Console.WriteLine("A21 NEGATIVE " + name + " HIT " + exception.Message);
                return 1;
            }

            Console.WriteLine("A21 NEGATIVE " + name + " UNEXPECTED " + exception.Message);
            return 2;
        }
    }

    private static void RunNegativeSelfChecks()
    {
        CheckMissDue("");
        CheckWrongZone("");
        CheckFakeBucket("");
        CheckBorrow("");
        CheckLayerLabel("");
        CheckReentryPollute("");
        for (int i = 0; i < faultNames.Length; i++)
        {
            string fault = faultNames[i];
            bool hit = false;
            string message = "";
            try
            {
                ExecuteFaultScenario(fault);
            }
            catch (InvalidOperationException exception)
            {
                hit = true;
                message = exception.Message;
            }

            Expect(hit && message.StartsWith("FAIL neg." + fault + ".", StringComparison.Ordinal), "negative." + fault + "HitsTargetedAssertion");
        }
    }

    private static void RunAll()
    {
        RunGeometry(DeadlineProviderKind.Reference);
        RunGeometry(DeadlineProviderKind.FishMMO);
        RunMotion(DeadlineProviderKind.Reference);
        RunMotion(DeadlineProviderKind.FishMMO);
        RunObserver(DeadlineProviderKind.Reference);
        RunObserver(DeadlineProviderKind.FishMMO);
        RunJoint(DeadlineProviderKind.Reference);
        RunJoint(DeadlineProviderKind.FishMMO);
        RunConservativeBoundaries();
        RunConservativeBoundary79();
        RunCallbackIsolationAndReentry();
        RunAbortInsideCallbackAndCapacity();
        RunCrossWorldAndDeterminism();
        RunNegativeSelfChecks();
    }
}

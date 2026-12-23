using System;
using WorldSpatial.V1.Deadline;
using WorldSpatial.V1.Integration.World;

namespace A21SelfTest;

/// <summary>测试侧可撤负控断言场景集合。</summary>
internal static partial class Program
{
    private static void CheckWrongZone(string fault)
    {
        using WorldFrameDriver driver = WorldFrameDriver.Create("geometry", DeadlineProviderKind.Reference);
        driver.Run();
        WorldFrameReadout frame = Frame(driver, 100);
        Expect(ZoneFaulted(frame, "west", "big", fault) == "Visible", "neg.wrong-zone.westVisible");
    }

    private static void CheckFakeBucket(string fault)
    {
        using WorldFrameDriver driver = WorldFrameDriver.Create("geometry", DeadlineProviderKind.Reference);
        driver.Run();
        WorldFrameReadout frame = Frame(driver, 200);
        Expect(ZonesEqual(BucketFaulted(frame, "Coarse:3:0", fault), "big"), "neg.fake-bucket.eastBucket");
        Expect(BucketFaulted(frame, "Coarse:-2:0", fault).Length == 0, "neg.fake-bucket.oldBucketEmpty");
    }

    private static void CheckLayerLabel(string fault)
    {
        using WorldFrameDriver driver = WorldFrameDriver.Create("geometry", DeadlineProviderKind.Reference);
        driver.Run();
        WorldFrameReadout frame = Frame(driver, 0);
        Expect(PrecisionLayerFaulted(frame, 0, fault) == "Coarse", "neg.layer-label.coarse");
        Expect(PrecisionLayerFaulted(frame, 4, fault) == "Coarse", "neg.layer-label.largeCoverageLayer");
    }

    private static void CheckMissDue(string fault)
    {
        using WorldFrameDriver driver = WorldFrameDriver.Create("motion", DeadlineProviderKind.Reference);
        driver.Run();
        WorldFrameReadout frame = Frame(driver, 200);
        Expect(SlowDueReissuedFaulted(frame, fault), "neg.miss-due.slowReissued400");
    }

    private static void CheckBorrow(string fault)
    {
        using WorldFrameDriver driver = WorldFrameDriver.Create("observer", DeadlineProviderKind.Reference);
        driver.Run();
        WorldFrameReadout frame = Frame(driver, 100);
        var tuples = CallbackTuplesFaulted(frame, fault);
        Expect(tuples.Length == 3, "neg.borrow-tamper.fullNetChanges");
        Expect(tuples[0].Entity == "e1" && tuples[0].Old == "Visible" && tuples[0].New == "Hidden", "neg.borrow-tamper.firstChangeExact");
    }

    private static void CheckReentryPollute(string fault)
    {
        using WorldFrameDriver driver = WorldFrameDriver.Create("observer", DeadlineProviderKind.Reference);
        driver.Run();
        WorldFrameReadout frame = Frame(driver, 100);
        var tuples = CallbackTuplesFaulted(frame, fault);
        Expect(tuples.Length == 3, "neg.callback-reentry-pollute.noGhostRecord");
        bool sawGhost = false;
        for (int i = 0; i < tuples.Length; i++)
        {
            if (tuples[i].Entity == "ghost")
            {
                sawGhost = true;
            }
        }

        Expect(!sawGhost, "neg.callback-reentry-pollute.noPollutedEntity");
    }
}

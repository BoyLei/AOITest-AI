using System;
using System.Collections.Generic;
using WorldSpatial.V1.Deadline;
using WorldSpatial.V1.Integration.World;

namespace WorldSpatial.V1.Independent.A21Motion;

/// <summary>固定 campaign 黑盒驱动：读取真实帧输出并按独立真值比较，再执行本包具名断言。</summary>
internal static class FixedCampaignChecks
{
    public const string FixtureHash = "1e37d9fd6b6445c35d5aa0166dd9a572732fe4acd42266045f56f7a3e1f0cbc3";

    public static Dictionary<long, WorldFrameReadout> RunDriver(string campaignId, string providerName)
    {
        DeadlineProviderKind provider = providerName == "Reference" ? DeadlineProviderKind.Reference : DeadlineProviderKind.FishMMO;
        using WorldFrameDriver driver = WorldFrameDriver.Create(campaignId, provider);
        IReadOnlyList<WorldFrameReadout> frames = driver.Run();
        string tag = campaignId.ToUpperInvariant() + "." + providerName + ".";
        Suite.Equal(campaignId, driver.CampaignId, tag + "DRIVER", "campaign id");
        Suite.Equal(FixtureHash, driver.FixtureHash, tag + "DRIVER", "fixture hash");
        Suite.Equal(ExpectedCampaignHash(campaignId), driver.CampaignHash, tag + "DRIVER", "campaign hash");
        Suite.Equal(ExpectedFrameCount(campaignId), frames.Count, tag + "DRIVER", "frame count");
        Suite.Equal(ExpectedFramesHash(campaignId, providerName), driver.FramesHash, tag + "DRIVER", "frames hash");
        Dictionary<long, WorldFrameReadout> byTick = new Dictionary<long, WorldFrameReadout>();
        int callbackTotal = 0;
        for (int index = 0; index < frames.Count; index++)
        {
            callbackTotal += frames[index].Callbacks.Length;
            Suite.True(byTick.TryAdd(frames[index].Tick, frames[index]), tag + "DRIVER", "duplicate tick " + frames[index].Tick);
            Suite.AddFrame();
        }

        Suite.Equal(callbackTotal, driver.Callbacks.Count, tag + "DRIVER", "driver callback total");
        Console.WriteLine("CAMPAIGN_RECORD campaign=" + campaignId + " provider=" + providerName + " frames=" + frames.Count +
            " campaignHash=" + driver.CampaignHash + " fixtureHash=" + driver.FixtureHash +
            " framesHash=" + driver.FramesHash + " providerId=" + frames[0].Diagnostics.ProviderId);
        return byTick;
    }

    public static void VerifyCampaign(string campaignId, string providerName)
    {
        Dictionary<long, WorldFrameReadout> frames = RunDriver(campaignId, providerName);
        List<ModelFrame> model = FixedCampaignOracle.Build(campaignId, providerName);
        CompareAll(frames, model, campaignId.ToUpperInvariant() + "." + providerName + ".");
        if (campaignId == "motion")
        {
            MotionFixedChecks.Verify(frames, providerName);
        }
        else
        {
            JointFixedChecks.Verify(frames, providerName);
        }
    }

    private static void CompareAll(
        Dictionary<long, WorldFrameReadout> frames,
        List<ModelFrame> model,
        string tag)
    {
        Suite.Equal(model.Count, frames.Count, tag + "MODEL", "model frame count");
        CompareState state = new CompareState();
        ModelFrame? previous = null;
        WorldFrameReadout[] ordered = new WorldFrameReadout[frames.Count];
        foreach (WorldFrameReadout frame in frames.Values)
        {
            ordered[frame.Index] = frame;
        }

        for (int index = 0; index < model.Count; index++)
        {
            WorldFrameReadout actual = ordered[index];
            string frameTag = tag + "F" + actual.Tick + ".";
            FrameComparator.Compare(actual, model[index], previous, frameTag, state);
            previous = model[index];
        }
    }

    public static string ExpectedCampaignHash(string campaignId)
    {
        if (campaignId == "motion")
        {
            return "e2a58abd9e1a406e7df6e13c5380244e4d5098c93b36998206a7c9cedb3d4250";
        }

        return "e60a9152a7373f8c4fd141991ad217f70a231ab2eab738589c218a7d7df7cc10";
    }

    public static int ExpectedFrameCount(string campaignId)
    {
        return campaignId == "motion" ? 33 : 18;
    }

    public static string ExpectedFramesHash(string campaignId, string providerName)
    {
        if (campaignId == "motion")
        {
            return providerName == "Reference"
                ? "dfdecfe580e6492fb3be283f446773c8418195ee1f59f86885439968bdee305b"
                : "a52c1b4b0fd5bfeba4132be2b18a8cdd2ed874bb371e27e42e7eb96846b3841d";
        }

        return providerName == "Reference"
            ? "f5f3876946af91078828120c926f5f8c74e1f4363367df76b1ae1eb77be76fc0"
            : "b8a0067fa3c9dc1da9daa90308dd975242280660aaad42da2d1f0a5a52695a56";
    }
}

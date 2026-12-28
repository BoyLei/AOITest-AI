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
        if (providerName != "FishMMO")
        {
            throw new ArgumentOutOfRangeException(nameof(providerName));
        }
        DeadlineProviderKind provider = DeadlineProviderKind.FishMMO;
        using WorldFrameDriver driver = WorldFrameDriver.Create(campaignId, provider);
        IReadOnlyList<WorldFrameReadout> frames = driver.Run();
        string tag = campaignId.ToUpperInvariant() + "." + providerName + ".";
        Suite.Equal(campaignId, driver.CampaignId, tag + "DRIVER", "campaign id");
        Suite.Equal(FixtureHash, driver.FixtureHash, tag + "DRIVER", "fixture hash");
        Suite.Equal(ExpectedFrameCount(campaignId), frames.Count, tag + "DRIVER", "frame count");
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
        List<ModelFrame> model = FixedCampaignOracle.Build(campaignId, providerName);
        CompareAll(byTick, model, tag);
        Suite.Equal(ExpectedCampaignHash(campaignId), driver.CampaignHash, tag + "DRIVER", "campaign hash");
        Suite.Equal(ExpectedFramesHash(campaignId, providerName), driver.FramesHash, tag + "DRIVER", "frames hash");
        return byTick;
    }

    public static void VerifyCampaign(string campaignId, string providerName)
    {
        Dictionary<long, WorldFrameReadout> frames = RunDriver(campaignId, providerName);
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
            return "7d34b85aa173affdb3972dfdffb8f1959c31ea1b79b6bcf0443c83e1592307c3";
        }

        return "a98b67fafac4613c9b1881cabecbd02834c25964acbfac60e9a6a431e61a6e9f";
    }

    public static int ExpectedFrameCount(string campaignId)
    {
        return campaignId == "motion" ? 33 : 18;
    }

    public static string ExpectedFramesHash(string campaignId, string providerName)
    {
        if (providerName != "FishMMO")
        {
            throw new ArgumentOutOfRangeException(nameof(providerName));
        }

        // Hashes frozen independently in c2 author evidence, before this suite is run.
        return campaignId == "motion"
            ? "8edad4ed3e749cdcd735f217a6053d99d9cc88f36ffc90d4ce85caac16556971"
            : "50d6856cd5d1febbbca217eff2336e6c5da94212ef4036a1b58df1459d08a779";
    }
}

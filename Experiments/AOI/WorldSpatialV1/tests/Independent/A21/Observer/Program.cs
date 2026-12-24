using System;
using System.Collections.Generic;
using System.Linq;
using WorldSpatial.V1.Contracts;
using WorldSpatial.V1.Deadline;
using WorldSpatial.V1.Integration.World;
using WorldSpatial.V1.Integration.PublicFacade;

namespace Independent.A21.Observer;

/// <summary>A21 Observer 独立验收入口：固定 campaign 双 provider、双世界、公开接口补充真值与测试侧负控。</summary>
internal static class Program
{
    private static int framesRun;

    private static int Main(string[] args)
    {
        string fault = "";
        if (args.Length == 2 && args[0] == "--fault")
        {
            fault = args[1];
        }
        else if (args.Length != 0 && !(args.Length == 1 && args[0] == "--custom"))
        {
            Console.Error.WriteLine("Usage: Independent [--custom | --fault <miss-jump-callback|wrong-zone-band|wrong-precision-layer>]");
            return 2;
        }
        try
        {
            if (args.Length == 1 && args[0] == "--custom")
            {
                CustomTests.RunAll();
                Console.WriteLine("A21 OBSERVER CUSTOM PASS checks=" + Check.Count);
                return 0;
            }
            RunCampaigns(fault);
            RunDoubleWorldIsolation();
            CustomTests.RunAll();
            if (fault.Length > 0)
            {
                Console.Error.WriteLine("A21 OBSERVER NEGATIVE " + fault + " HIT FAIL NOT_TRIGGERED");
                return 4;
            }
            Console.WriteLine("A21 OBSERVER PASS checks=" + Check.Count + " frames=" + framesRun + " fault=none");
            return 0;
        }
        catch (CheckFailedException error)
        {
            if (fault.Length > 0)
            {
                string expected = fault switch
                {
                    "miss-jump-callback" => "obs.frame1.callbacks",
                    "wrong-zone-band" => "obs.frame1.obsA.zones",
                    "wrong-precision-layer" => "obs.frame0.precision[0].layer",
                    _ => ""
                };
                string label = error.Message.Split(" expected=", StringSplitOptions.None)[0];
                if (expected.Length == 0 || label != expected)
                {
                    Console.Error.WriteLine("A21 OBSERVER NEGATIVE MISMATCH " + fault + ": " + error.Message);
                    return 5;
                }
                Console.Error.WriteLine("A21 OBSERVER NEGATIVE " + fault + " HIT FAIL " + error.Message);
            }
            else
            {
                Console.Error.WriteLine("A21 OBSERVER FAIL " + error.Message);
            }
            return 1;
        }
        catch (Exception error)
        {
            Console.Error.WriteLine("A21 OBSERVER ERROR " + error.GetType().Name + ": " + error.Message);
            return 1;
        }
    }

    private static void RunCampaigns(string fault)
    {
        foreach (bool fish in new[] { false, true })
        {
            string tag = fish ? "FishMMO" : "Reference";
            using WorldFrameDriver driver = WorldFrameDriver.Create("observer", fish ? DeadlineProviderKind.FishMMO : DeadlineProviderKind.Reference);
            driver.Run();
            framesRun += driver.Frames.Count;
            Check.Equal(driver.CampaignId, "observer", tag + ".campaignId");
            Check.Equal(driver.FixtureHash, Oracle.FixtureHash, tag + ".observer.fixtureHash");
            Check.Equal(driver.Frames.Count, 7, tag + ".observer.frameCount");
            List<FrameData> expected = OracleCampaign.ObserverCampaign(fish);
            List<FrameData> actual = ExtractFrames(driver, fault);
            Compare.Campaign(expected, actual);
            ExpectCallbackIntegrity("observer." + tag, actual);
            Check.Equal(driver.CampaignHash, Oracle.ObserverCampaignHash, tag + ".observer.campaignHash");
            Check.Equal(driver.FramesHash, fish ? Oracle.ObserverFishFramesHash : Oracle.ObserverReferenceFramesHash, tag + ".observer.framesHash");
        }
        foreach (bool fish in new[] { false, true })
        {
            string tag = fish ? "FishMMO" : "Reference";
            using WorldFrameDriver driver = WorldFrameDriver.Create("joint", fish ? DeadlineProviderKind.FishMMO : DeadlineProviderKind.Reference);
            driver.Run();
            framesRun += driver.Frames.Count;
            Check.Equal(driver.CampaignId, "joint", tag + ".campaignId");
            Check.Equal(driver.FixtureHash, Oracle.FixtureHash, tag + ".joint.fixtureHash");
            Check.Equal(driver.Frames.Count, 18, tag + ".joint.frameCount");
            List<FrameData> expected = OracleCampaign.JointCampaign(fish);
            List<FrameData> actual = ExtractFrames(driver, fault);
            Compare.Campaign(expected, actual);
            ExpectCallbackIntegrity("joint." + tag, actual);
            Check.Equal(driver.CampaignHash, Oracle.JointCampaignHash, tag + ".joint.campaignHash");
            Check.Equal(driver.FramesHash, fish ? Oracle.JointFishFramesHash : Oracle.JointReferenceFramesHash, tag + ".joint.framesHash");
        }
    }

    private static List<FrameData> ExtractFrames(WorldFrameDriver driver, string fault)
    {
        List<FrameData> frames = new();
        foreach (WorldFrameReadout readout in driver.Frames)
        {
            FrameData frame = Extract.From(readout);
            if (fault.Length > 0)
            {
                FaultInjector.Apply(fault, frame);
            }
            frames.Add(frame);
        }
        return frames;
    }

    private static void ExpectCallbackIntegrity(string tag, List<FrameData> frames)
    {
        HashSet<string> globalSignatures = new();
        foreach (FrameData frame in frames)
        {
            HashSet<string> frameObserverVersions = new();
            long lastVersion = -1;
            foreach (BatchData batch in frame.Callbacks)
            {
                Check.True(batch.Version >= lastVersion, tag + ".frame" + frame.Index + ".callback.versionOrder");
                lastVersion = batch.Version;
                string observerVersion = batch.Observer + "|" + batch.Version;
                Check.True(frameObserverVersions.Add(observerVersion), tag + ".frame" + frame.Index + ".callback.perEventUnique." + observerVersion);
                List<string> changes = batch.Changes.Select(x => x.Entity + ":" + x.OldZone + ">" + x.NewZone)
                    .OrderBy(x => x, StringComparer.Ordinal).ToList();
                Check.Equal(changes.Distinct().Count(), changes.Count, tag + ".frame" + frame.Index + ".callback.noDuplicateChange." + observerVersion);
                string signature = observerVersion + "|" + string.Join(";", changes);
                Check.True(globalSignatures.Add(signature), tag + ".callback.identicalSignature." + signature);
            }
        }
    }

    private static void RunDoubleWorldIsolation()
    {
        using WorldFrameDriver first = WorldFrameDriver.Create("observer", DeadlineProviderKind.Reference, new WorldSession(901, 1));
        using WorldFrameDriver second = WorldFrameDriver.Create("observer", DeadlineProviderKind.Reference, new WorldSession(902, 2));
        first.Run();
        second.Run();
        framesRun += first.Frames.Count + second.Frames.Count;
        Check.Equal(first.FramesHash, Oracle.ObserverReferenceFramesHash, "doubleWorld.observer.first.hash");
        Check.Equal(second.FramesHash, Oracle.ObserverReferenceFramesHash, "doubleWorld.observer.second.hash");
        List<FrameData> firstFrames = ExtractFrames(first, "");
        List<FrameData> secondFrames = ExtractFrames(second, "");
        Compare.Campaign(OracleCampaign.ObserverCampaign(false), firstFrames);
        Compare.Campaign(OracleCampaign.ObserverCampaign(false), secondFrames);
        using WorldFrameDriver third = WorldFrameDriver.Create("joint", DeadlineProviderKind.Reference, new WorldSession(903, 3));
        using WorldFrameDriver fourth = WorldFrameDriver.Create("joint", DeadlineProviderKind.Reference, new WorldSession(904, 4));
        third.Run();
        fourth.Run();
        framesRun += third.Frames.Count + fourth.Frames.Count;
        Check.Equal(third.FramesHash, Oracle.JointReferenceFramesHash, "doubleWorld.joint.third.hash");
        Check.Equal(fourth.FramesHash, Oracle.JointReferenceFramesHash, "doubleWorld.joint.fourth.hash");
        List<FrameData> thirdFrames = ExtractFrames(third, "");
        List<FrameData> fourthFrames = ExtractFrames(fourth, "");
        Compare.Campaign(OracleCampaign.JointCampaign(false), thirdFrames);
        Compare.Campaign(OracleCampaign.JointCampaign(false), fourthFrames);
    }
}

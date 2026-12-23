using System;
using System.Collections.Generic;
using WorldSpatial.V1.Contracts;
using WorldSpatial.V1.Deadline;
using WorldSpatial.V1.Integration.World;

namespace A21GeometryIndependent;

/// <summary>A21 Geometry 独立黑盒验收主程序：两真 provider 跑 geometry/joint 固定 campaign，对照独立 oracle 与可撤负控。</summary>
internal static class Program
{
    private const string FixtureHash = "1e37d9fd6b6445c35d5aa0166dd9a572732fe4acd42266045f56f7a3e1f0cbc3";
    private const string GeometryCampaignHash = "bf1fc73c842b2dd216bb3e8705f5ce2e721a726006a31456ada03bc583f5e594";
    private const string JointCampaignHash = "e60a9152a7373f8c4fd141991ad217f70a231ab2eab738589c218a7d7df7cc10";

    private static int Main(string[] args)
    {
        string fault = args.Length > 0 ? args[0] : "none";
        if (fault != "none")
        {
            FaultInjection.Active = fault;
            string expected = ExpectedLabel(fault);
            try
            {
                RunGeometry(DeadlineProviderKind.Reference);
                Console.WriteLine("A21-GEOMETRY NEGATIVE " + fault + " NOT HIT");
                return 0;
            }
            catch (Exception exception)
            {
                bool hit = exception.Message.StartsWith("A21 Geometry INDEPENDENT failed: " + expected, StringComparison.Ordinal);
                Console.WriteLine("A21-GEOMETRY NEGATIVE " + fault + " " + (hit ? "HIT " : "MISMATCH ") + exception.Message);
                Console.Error.WriteLine(exception.Message);
                return hit ? 1 : 2;
            }
        }
        try
        {
            RunGeometry(DeadlineProviderKind.Reference);
            RunJoint(DeadlineProviderKind.Reference);
            SupplementalBoundary.Run(DeadlineProviderKind.Reference);
            RunGeometry(DeadlineProviderKind.FishMMO);
            RunJoint(DeadlineProviderKind.FishMMO);
            SupplementalBoundary.Run(DeadlineProviderKind.FishMMO);
            Console.WriteLine("A21 Geometry independent PASS: checks=" + Check.Checks + "; providers=2; geometryFrames=9; jointFrames=18; firstError=none; fixtureHash=" + FixtureHash);
            return 0;
        }
        catch (Exception exception)
        {
            Console.Error.WriteLine(exception.Message);
            return 1;
        }
    }

    private static void RunGeometry(DeadlineProviderKind provider)
    {
        int before = Check.Checks;
        CampaignEngine expected = GeometryExpectation.Build();
        using WorldFrameDriver driver = WorldFrameDriver.Create("geometry", provider);
        driver.Run();
        Check.Equal(driver.CampaignHash, GeometryCampaignHash, "geom.campaignHash");
        Check.Equal(driver.FixtureHash, FixtureHash, "geom.fixtureHash");
        Check.Equal(driver.FramesHash, ExpectedGeometryFramesHash(provider), "geom.framesHash");
        Check.Equal(ReadoutParser.RecomputeFramesHash(driver.Frames), ExpectedGeometryFramesHash(provider), "geom.framesHash.recompute");
        CampaignCompare.Compare(driver, expected, "geom", true);
        using WorldFrameDriver second = WorldFrameDriver.Create("geometry", provider, new WorldSession(991, 7));
        second.Run();
        Check.Equal(second.World.Owner.WorldId, 991, "geom.twoWorld.ownerWorld");
        Check.Equal(second.World.Owner.SessionId, 7, "geom.twoWorld.ownerSession");
        Check.Equal(second.Frames.Count, 9, "geom.twoWorld.frames");
        Check.Equal(second.FramesHash, driver.FramesHash, "geom.twoWorld.framesHash");
        for (int i = 0; i < driver.Frames.Count; i++)
        {
            Check.Equal(second.Frames[i].Digest, driver.Frames[i].Digest, "geom.twoWorld.digest." + i);
        }
        SemanticChecks.Geometry(driver);
        Console.WriteLine("A21 Geometry provider " + DeadlineProviders.GetProviderId(provider) + " geometry PASS checks=" + (Check.Checks - before) + " frames=9");
    }

    private static void RunJoint(DeadlineProviderKind provider)
    {
        int before = Check.Checks;
        CampaignEngine expected = JointExpectation.Build();
        using WorldFrameDriver driver = WorldFrameDriver.Create("joint", provider);
        driver.Run();
        Check.Equal(driver.CampaignHash, JointCampaignHash, "joint.campaignHash");
        Check.Equal(driver.FixtureHash, FixtureHash, "joint.fixtureHash");
        Check.Equal(driver.FramesHash, ExpectedJointFramesHash(provider), "joint.framesHash");
        Check.Equal(ReadoutParser.RecomputeFramesHash(driver.Frames), ExpectedJointFramesHash(provider), "joint.framesHash.recompute");
        CampaignCompare.Compare(driver, expected, "joint", false);
        Console.WriteLine("A21 Geometry provider " + DeadlineProviders.GetProviderId(provider) + " joint PASS checks=" + (Check.Checks - before) + " frames=18");
    }

    private static string ExpectedGeometryFramesHash(DeadlineProviderKind provider)
    {
        return provider == DeadlineProviderKind.Reference
            ? "778410344c5167450b7bec98436680a8fcd0049d601e39d668b6efe065c554e1"
            : "2360154dc7e29cdb1bffbcd91844c9bfdbf6cac4a9e10fcb206803370ed0fd29";
    }

    private static string ExpectedJointFramesHash(DeadlineProviderKind provider)
    {
        return provider == DeadlineProviderKind.Reference
            ? "f5f3876946af91078828120c926f5f8c74e1f4363367df76b1ae1eb77be76fc0"
            : "b8a0067fa3c9dc1da9daa90308dd975242280660aaad42da2d1f0a5a52695a56";
    }

    private static string ExpectedLabel(string fault)
    {
        if (fault == "drop-endpoint")
        {
            return "geom.frame.0.entity.neg.cells";
        }
        if (fault == "wrong-route")
        {
            return "geom.frame.0.entity.neg.route";
        }
        if (fault == "fill-hole")
        {
            return "geom.frame.0.static.query.4,1";
        }
        if (fault == "ignore-unload")
        {
            return "geom.frame.500.static.scenes";
        }
        if (fault == "drop-large-net")
        {
            return "geom.frame.200.callbacks.count";
        }
        throw new InvalidOperationException("unknown fault " + fault);
    }
}

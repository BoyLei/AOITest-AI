using System;
using System.Collections.Generic;
using WorldSpatial.V1.Contracts;
using WorldSpatial.V1.Deadline;
using WorldSpatial.V1.Integration.World;

namespace A21GeometryIndependent;

/// <summary>A21 Geometry 独立黑盒验收主程序：单一真实 FishMMO 跑 geometry/joint 固定 campaign，对照独立 oracle 与可撤负控。</summary>
internal static class Program
{
    private const string FixtureHash = "1e37d9fd6b6445c35d5aa0166dd9a572732fe4acd42266045f56f7a3e1f0cbc3";
    private const string GeometryCampaignHash = "2b3a47d2d9d3d7c74eb49a90cf0fe812a45e5cae288258293b22b809a9874dbf";
    private const string JointCampaignHash = "a98b67fafac4613c9b1881cabecbd02834c25964acbfac60e9a6a431e61a6e9f";

    private static int Main(string[] args)
    {
        string fault = args.Length > 0 ? args[0] : "none";
        if (fault != "none")
        {
            FaultInjection.Active = fault;
            string expected = ExpectedLabel(fault);
            try
            {
                RunGeometry(DeadlineProviderKind.FishMMO);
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
            RunGeometry(DeadlineProviderKind.FishMMO);
            RunJoint(DeadlineProviderKind.FishMMO);
            SupplementalBoundary.Run(DeadlineProviderKind.FishMMO);
            Console.WriteLine("A21 Geometry independent PASS: checks=" + Check.Checks + "; providers=1; geometryFrames=9; jointFrames=18; firstError=none; fixtureHash=" + FixtureHash);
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
        CampaignCompare.Compare(driver, expected, "geom", true);
        Console.WriteLine("VERIFIED_SEMANTICS geom " + provider + " campaign=" + driver.CampaignHash + " frames=" + ReadoutParser.RecomputeFramesHash(driver.Frames));
        Check.Equal(driver.CampaignHash, GeometryCampaignHash, "geom.campaignHash");
        Check.Equal(driver.FixtureHash, FixtureHash, "geom.fixtureHash");
        Check.Equal(driver.FramesHash, GeometryFishFramesHash, "geom.framesHash");
        Check.Equal(ReadoutParser.RecomputeFramesHash(driver.Frames), GeometryFishFramesHash, "geom.framesHash.recompute");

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
        CampaignCompare.Compare(driver, expected, "joint", false);
        Console.WriteLine("VERIFIED_SEMANTICS joint " + provider + " campaign=" + driver.CampaignHash + " frames=" + ReadoutParser.RecomputeFramesHash(driver.Frames));
        Check.Equal(driver.CampaignHash, JointCampaignHash, "joint.campaignHash");
        Check.Equal(driver.FixtureHash, FixtureHash, "joint.fixtureHash");
        Check.Equal(driver.FramesHash, JointFishFramesHash, "joint.framesHash");
        Check.Equal(ReadoutParser.RecomputeFramesHash(driver.Frames), JointFishFramesHash, "joint.framesHash.recompute");

        SemanticChecks.SameFishContinuity(driver);
        Console.WriteLine("A21 Geometry provider " + DeadlineProviders.GetProviderId(provider) + " joint PASS checks=" + (Check.Checks - before) + " frames=18");
    }

    // 几何输入仅升迁 v2，没有改轨迹或旧 Fish 语义；联合摘要冻结自 c2 独立逐帧通过的原始记录。
    private const string GeometryFishFramesHash = "df8147cf3c39c0e4d8ae9dcacb84d838fab87bcdc083e4379c4c43f457c20dd6";
    private const string JointFishFramesHash = "50d6856cd5d1febbbca217eff2336e6c5da94212ef4036a1b58df1459d08a779";

    private static string ExpectedLabel(string fault)
    {
        if (fault == "premature-version")
        {
            return "geom.frame.0.ops.0.versionAfter";
        }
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

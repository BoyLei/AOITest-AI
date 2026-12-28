using System;
using System.Collections.Generic;
using WorldSpatial.V1.Contracts;
using WorldSpatial.V1.Integration.World;

namespace A21GeometryIndependent;

/// <summary>黑盒读出与独立 oracle 的逐帧比较：操作、实体几何、观察者、桶、静态与精判。</summary>
internal static partial class CampaignCompare
{
    public static void Compare(WorldFrameDriver driver, CampaignEngine expected, string campaignId, bool geometryCampaign)
    {
        Check.Equal(driver.Frames.Count, expected.Frames.Count, campaignId + ".frames.count");
        for (int i = 0; i < expected.Frames.Count; i++)
        {
            CompareFrame(driver.Frames[i], expected.Frames[i], campaignId, geometryCampaign);
        }
    }

    private static void CompareFrame(WorldFrameReadout actual, ExpectedFrame expected, string campaignId, bool geometryCampaign)
    {
        string prefix = campaignId + ".frame." + expected.Tick;
        Check.Equal(actual.Tick, expected.Tick, prefix + ".tick");
        Check.Equal(actual.Kind, expected.Kind, prefix + ".kind");
        Check.Equal(actual.TickStatus, expected.TickStatus, prefix + ".tickStatus");
        Check.Equal(actual.VersionBefore, expected.VersionBefore, prefix + ".versionBefore");
        Check.Equal(actual.VersionAfter, expected.VersionAfter, prefix + ".versionAfter");
        CompareOps(actual, expected, prefix);
        CompareEntities(actual, expected, prefix, geometryCampaign);
        CompareObservers(actual, expected, prefix);
        CompareBuckets(actual, expected, prefix);
        CompareStatic(actual, expected, prefix);
        ComparePrecision(actual, expected, prefix);
        CompareCallbacks(actual, expected, prefix);
    }

    private static void CompareOps(WorldFrameReadout actual, ExpectedFrame expected, string prefix)
    {
        Check.Equal(actual.Operations.Length, expected.Ops.Count, prefix + ".ops.count");
        for (int i = 0; i < expected.Ops.Count; i++)
        {
            WorldOpReadout op = actual.Operations[i];
            ExpectedOp exp = expected.Ops[i];
            string label = prefix + ".ops." + i;
            Check.Equal(op.Index, exp.Index, label + ".index");
            Check.Equal(op.Kind, exp.Kind, label + ".kind");
            Check.Equal(op.Target, exp.Target, label + ".target");
            Check.Equal(op.Status, exp.Status, label + ".status");
            Check.Equal(op.Route, exp.Route, label + ".route");
            Check.Equal(op.MembershipChanges, exp.MembershipChanges, label + ".membershipChanges");
            Check.Equal(FaultInjection.ReadCommandVersion(op), exp.VersionAfter, label + ".versionAfter");
        }
    }
}

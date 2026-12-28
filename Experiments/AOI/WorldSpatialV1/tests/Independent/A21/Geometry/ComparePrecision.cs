using System.Collections.Generic;
using WorldSpatial.V1.Integration.World;

namespace A21GeometryIndependent;

/// <summary>独立比较器的 A16 精判探针读出比较。</summary>
internal static partial class CampaignCompare
{
    private static void ComparePrecision(WorldFrameReadout actual, ExpectedFrame expected, string prefix)
    {
        Check.Equal(actual.Precision.Length, expected.Precision.Count, prefix + ".precision.count");
        for (int i = 0; i < expected.Precision.Count; i++)
        {
            WorldPrecisionReadout obs = actual.Precision[i];
            ExpectedPrecision exp = expected.Precision[i];
            string label = prefix + ".precision." + i;
            Check.Equal(obs.ObserverKey, exp.Observer, label + ".observer");
            Check.Equal(obs.EntityKey, exp.Entity, label + ".entity");
            Check.Equal(obs.Built, exp.Built, label + ".built");
            Check.Equal(obs.Layer, exp.Layer, label + ".layer");
            Check.Equal(obs.RegistrationVersion, exp.RegistrationVersion, label + ".registrationVersion");
            Check.Equal(obs.IsComplete, exp.IsComplete, label + ".isComplete");
            Check.SetEqual(obs.CoverageCells, exp.CoverageCells, label + ".coverageCells");
            Check.Equal(obs.Evaluated, exp.Evaluated, label + ".evaluated");
            Check.Equal(obs.Verdict, exp.Verdict, label + ".verdict");
            Check.Equal(obs.Decision, exp.Decision, label + ".decision");
            Check.Equal(obs.FromCache, exp.FromCache, label + ".fromCache");
            Check.Equal(obs.BodyBuilt, exp.BodyBuilt, label + ".bodyBuilt");
        }
    }
}

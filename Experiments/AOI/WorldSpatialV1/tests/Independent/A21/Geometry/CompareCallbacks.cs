using System.Collections.Generic;
using WorldSpatial.V1.Integration.World;

namespace A21GeometryIndependent;

/// <summary>独立比较器的逐帧净回调批规范比较。</summary>
internal static partial class CampaignCompare
{
    private static void CompareCallbacks(WorldFrameReadout actual, ExpectedFrame expected, string prefix)
    {
        List<string> observed = FaultInjection.CallbackCanonical(actual);
        List<string> wanted = FaultInjection.ExpectedCallbackCanonical(expected);
        Check.Equal(observed.Count, wanted.Count, prefix + ".callbacks.count");
        for (int i = 0; i < wanted.Count; i++)
        {
            Check.Equal(observed[i], wanted[i], prefix + ".callbacks." + i);
        }
    }
}

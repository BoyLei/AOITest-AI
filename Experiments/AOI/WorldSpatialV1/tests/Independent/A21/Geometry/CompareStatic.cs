using System;
using System.Collections.Generic;
using WorldSpatial.V1.Integration.World;

namespace A21GeometryIndependent;

/// <summary>独立比较器的静态场景数量、版本、查询与身份视图比较。</summary>
internal static partial class CampaignCompare
{
    private static void CompareStatic(WorldFrameReadout actual, ExpectedFrame expected, string prefix)
    {
        ExpectedStatic observed = FaultInjection.Static(actual);
        Check.Equal(observed.Scenes, expected.Static.Scenes, prefix + ".static.scenes");
        Check.Equal(observed.Entities, expected.Static.Entities, prefix + ".static.entities");
        Check.Equal(observed.Version, expected.Static.Version, prefix + ".static.version");
        Dictionary<string, string> expectedQueries = ToMap("=>", expected.Static.Queries);
        Dictionary<string, string> observedQueries = ToMap("=>", observed.Queries);
        Check.Equal(observedQueries.Count, expectedQueries.Count, prefix + ".static.queries.count");
        foreach (KeyValuePair<string, string> pair in expectedQueries)
        {
            Check.Ok(observedQueries.TryGetValue(pair.Key, out string value), prefix + ".static.query." + pair.Key + ".missing");
            Check.Equal(value, pair.Value, prefix + ".static.query." + pair.Key);
        }
        Dictionary<string, string> expectedIdentities = ToMap("=>", expected.Static.Identities);
        Dictionary<string, string> observedIdentities = ToMap("=>", observed.Identities);
        Check.Equal(observedIdentities.Count, expectedIdentities.Count, prefix + ".static.identities.count");
        foreach (KeyValuePair<string, string> pair in expectedIdentities)
        {
            Check.Ok(observedIdentities.TryGetValue(pair.Key, out string value), prefix + ".static.identity." + pair.Key + ".missing");
            Check.Equal(value, pair.Value, prefix + ".static.identity." + pair.Key);
        }
    }

    private static Dictionary<string, string> ToMap(string separator, List<string> lines)
    {
        Dictionary<string, string> map = new Dictionary<string, string>(StringComparer.Ordinal);
        for (int i = 0; i < lines.Count; i++)
        {
            int at = lines[i].IndexOf(separator, StringComparison.Ordinal);
            map.Add(lines[i].Substring(0, at), lines[i].Substring(at + separator.Length));
        }
        return map;
    }
}

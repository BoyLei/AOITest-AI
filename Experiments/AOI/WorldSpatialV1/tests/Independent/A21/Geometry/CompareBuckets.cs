using System;
using System.Collections.Generic;
using WorldSpatial.V1.Integration.World;

namespace A21GeometryIndependent;

/// <summary>独立比较器的已发布反向桶成员比较。</summary>
internal static partial class CampaignCompare
{
    private static void CompareBuckets(WorldFrameReadout actual, ExpectedFrame expected, string prefix)
    {
        SortedDictionary<string, SortedSet<string>> observed = new SortedDictionary<string, SortedSet<string>>(StringComparer.Ordinal);
        for (int i = 0; i < actual.Buckets.Length; i++)
        {
            WorldBucketReadout bucket = actual.Buckets[i];
            if (bucket.Members.Length == 0)
            {
                continue;
            }
            observed.Add(bucket.Cell, new SortedSet<string>(bucket.Members, StringComparer.Ordinal));
        }
        Check.Equal(observed.Count, expected.Buckets.Count, prefix + ".buckets.count");
        foreach (KeyValuePair<string, SortedSet<string>> pair in expected.Buckets)
        {
            Check.Ok(observed.TryGetValue(pair.Key, out SortedSet<string> members), prefix + ".bucket." + pair.Key + ".missing");
            Check.Ok(members.SetEquals(pair.Value), prefix + ".bucket." + pair.Key + ".members");
        }
    }
}

using System;
using System.Collections.Generic;
using WorldSpatial.V1.Deadline;
using WorldSpatial.V1.Integration.World;

namespace A21SelfTest;

/// <summary>测试侧负控读取变换工具：只改测试观察结果注入症状，不改产品。</summary>
internal static partial class Program
{
    private static string ZoneFaulted(WorldFrameReadout frame, string observerKey, string entityKey, string fault)
    {
        string zone = ZoneOf(frame, observerKey, entityKey);
        if (fault == "wrong-zone" && entityKey == "big" && zone == "Visible")
        {
            return "Preload";
        }

        return zone;
    }

    private static string[] BucketFaulted(WorldFrameReadout frame, string cell, string fault)
    {
        string[] members = BucketOf(frame, cell);
        if (fault != "fake-bucket")
        {
            return members;
        }

        List<string> altered = new();
        for (int i = 0; i < members.Length; i++)
        {
            if (members[i] != "big")
            {
                altered.Add(members[i]);
            }
        }

        return altered.ToArray();
    }

    private static string PrecisionLayerFaulted(WorldFrameReadout frame, int index, string fault)
    {
        string layer = frame.Precision[index].Layer;
        return fault == "layer-label" ? "Fine" : layer;
    }

    private static bool SlowDueReissuedFaulted(WorldFrameReadout frame, string fault)
    {
        if (fault == "miss-due")
        {
            return false;
        }

        WorldEntityReadout slow = Entity(frame, "slow");
        return frame.Diagnostics.ProcessedDueCount == 3 && slow.HasPlan && slow.HasCertificate &&
            slow.Certificate.IssuedTick == 200 && slow.Certificate.ExpiresTick == 400 &&
            slow.HasAppointment && slow.AppointmentDueTick == 400;
    }
    private static (string Observer, string Version, string Entity, string Old, string New)[] CallbackTuplesFaulted(WorldFrameReadout frame, string fault)
    {
        List<(string Observer, string Version, string Entity, string Old, string New)> list = new();
        if (fault != "borrow-tamper")
        {
            for (int i = 0; i < frame.Callbacks.Length; i++)
            {
                WorldCallbackRecord record = frame.Callbacks[i];
                for (int c = 0; c < record.Changes.Length; c++)
                {
                    WorldZoneChangeReadout change = record.Changes[c];
                    list.Add((record.ObserverKey, record.Version.ToString(System.Globalization.CultureInfo.InvariantCulture), change.Entity, change.OldZone, change.NewZone));
                }
            }
        }

        if (fault == "callback-reentry-pollute")
        {
            list.Add(("obsA", "4", "ghost", "Hidden", "Visible"));
        }

        return list.ToArray();
    }
}

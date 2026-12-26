using System;
using System.Collections.Generic;
using System.Globalization;
using WorldSpatial.V1.Contracts;
using WorldSpatial.V1.Deadline;
using WorldSpatial.V1.Integration.World;

namespace A21SelfTest;

/// <summary>A21 作者整帧自测入口：固定四 campaign FishMMO 校验、跨域/回调/边界场景与测试侧可撤负控；不替代三席独立验收。</summary>
internal static partial class Program
{
    private static int checks;

    private static int Main(string[] args)
    {
        try
        {
            if (args.Length == 2 && args[0] == "--fault")
            {
                return RunSingleFault(args[1]);
            }

            if (args.Length != 0)
            {
                Console.Error.WriteLine("usage: SelfTest [--fault <fault>]");
                return 2;
            }

            RunAll();
            Console.WriteLine("A21 author self-test PASS checks=" + checks.ToString(CultureInfo.InvariantCulture));
            return 0;
        }
        catch (Exception exception)
        {
            Console.Error.WriteLine("A21 SELF-TEST FAIL: " + exception.Message);
            return 1;
        }
    }

    private static void Expect(bool condition, string label)
    {
        checks++;
        if (!condition)
        {
            throw new InvalidOperationException("FAIL " + label);
        }
    }

    private static void ExpectNear(double actual, double expected, string label, double tolerance = 1e-9)
    {
        checks++;
        if (double.IsNaN(actual) || Math.Abs(actual - expected) > tolerance)
        {
            throw new InvalidOperationException("FAIL " + label + " expected=" + expected.ToString("R", CultureInfo.InvariantCulture) + " actual=" + actual.ToString("R", CultureInfo.InvariantCulture));
        }
    }

    private static WorldFrameReadout Frame(WorldFrameDriver driver, long tick)
    {
        for (int i = 0; i < driver.Frames.Count; i++)
        {
            if (driver.Frames[i].Tick == tick)
            {
                return driver.Frames[i];
            }
        }

        throw new InvalidOperationException("missing frame tick " + tick.ToString(CultureInfo.InvariantCulture));
    }

    /// <summary>检查连续采样帧的 FishMMO 身份、位置写入顺序与单次发布。</summary>
    private static void ExpectFishContinuity(WorldFrameReadout before, WorldFrameReadout after, string tag, params string[] targets)
    {
        Expect(after.Kind == "same-fish-continuity" && after.Operations.Length == targets.Length, tag + "sampleCount");
        Expect(before.Diagnostics.ProviderKind == nameof(DeadlineProviderKind.FishMMO) &&
            after.Diagnostics.ProviderKind == nameof(DeadlineProviderKind.FishMMO) &&
            before.Diagnostics.ProviderId == DeadlineProviders.FishMMOProviderId &&
            after.Diagnostics.ProviderId == DeadlineProviders.FishMMOProviderId, tag + "sameFish");
        for (int i = 0; i < targets.Length; i++)
        {
            WorldOpReadout op = after.Operations[i];
            Expect(op.Kind == "SetPosition" && op.Target == targets[i] && op.Status == "Queued", tag + "sample." + targets[i]);
        }

        Expect(after.VersionBefore == before.VersionAfter && after.VersionAfter == before.VersionAfter + 1, tag + "onePublish");
    }

    /// <summary>检查采样前后的有效证书、预约修订号与固定到期边界。</summary>
    private static void ExpectKeptAppointment(WorldFrameReadout before, WorldFrameReadout after, string key, long due, string tag)
    {
        WorldEntityReadout previous = Entity(before, key);
        WorldEntityReadout current = Entity(after, key);
        Expect(previous.HasCertificate && current.HasCertificate && previous.Certificate == current.Certificate &&
            current.Certificate.ExpiresTick == due, tag + "certificate." + key);
        Expect(previous.HasAppointment && current.HasAppointment && previous.AppointmentRevision == current.AppointmentRevision &&
            previous.AppointmentMotionRevision == current.AppointmentMotionRevision &&
            previous.AppointmentDueTick == due && current.AppointmentDueTick == due, tag + "appointment." + key);
    }

    private static WorldEntityReadout Entity(WorldFrameReadout frame, string key)
    {
        if (!frame.TryGetEntity(key, out WorldEntityReadout entity))
        {
            throw new InvalidOperationException("missing entity readout " + key);
        }

        return entity;
    }

    private static WorldObserverReadout Observer(WorldFrameReadout frame, string key)
    {
        if (!frame.TryGetObserver(key, out WorldObserverReadout observer))
        {
            throw new InvalidOperationException("missing observer readout " + key);
        }

        return observer;
    }

    private static string ZoneOf(WorldFrameReadout frame, string observerKey, string entityKey)
    {
        WorldObserverReadout observer = Observer(frame, observerKey);
        string prefix = entityKey + "=";
        for (int i = 0; i < observer.Zones.Length; i++)
        {
            if (observer.Zones[i].StartsWith(prefix, StringComparison.Ordinal))
            {
                return observer.Zones[i].Substring(prefix.Length);
            }
        }

        throw new InvalidOperationException("missing zone");
    }

    private static string ReducedZoneOf(WorldFrameReadout frame, string observerKey, string entityKey)
    {
        WorldObserverReadout observer = Observer(frame, observerKey);
        string prefix = entityKey + "=";
        for (int i = 0; i < observer.ReducedZones.Length; i++)
        {
            if (observer.ReducedZones[i].StartsWith(prefix, StringComparison.Ordinal))
            {
                return observer.ReducedZones[i].Substring(prefix.Length);
            }
        }

        throw new InvalidOperationException("missing reduced zone");
    }

    private static bool Contains(string[] values, string wanted)
    {
        for (int i = 0; i < values.Length; i++)
        {
            if (values[i] == wanted)
            {
                return true;
            }
        }

        return false;
    }

    private static string[] BucketOf(WorldFrameReadout frame, string cell)
    {
        if (!frame.TryGetBucket(cell, out WorldBucketReadout bucket))
        {
            throw new InvalidOperationException("missing bucket " + cell);
        }

        return bucket.Members;
    }

    private static bool HasCallback(WorldFrameReadout frame, string observerKey, long version, string entityKey, string oldZone, string newZone)
    {
        for (int i = 0; i < frame.Callbacks.Length; i++)
        {
            WorldCallbackRecord record = frame.Callbacks[i];
            if (record.ObserverKey != observerKey || record.Version != version)
            {
                continue;
            }

            for (int c = 0; c < record.Changes.Length; c++)
            {
                WorldZoneChangeReadout change = record.Changes[c];
                if (change.Entity == entityKey && change.OldZone == oldZone && change.NewZone == newZone)
                {
                    return true;
                }
            }
        }

        return false;
    }

    private static WorldOpReadout Op(WorldFrameReadout frame, string kind)
    {
        for (int i = 0; i < frame.Operations.Length; i++)
        {
            if (frame.Operations[i].Kind == kind)
            {
                return frame.Operations[i];
            }
        }

        throw new InvalidOperationException("missing op " + kind);
    }

    private static int CountCallbackRecords(WorldFrameReadout frame, string observerKey, long version)
    {
        int count = 0;
        for (int i = 0; i < frame.Callbacks.Length; i++)
        {
            if (frame.Callbacks[i].ObserverKey == observerKey && frame.Callbacks[i].Version == version)
            {
                count++;
            }
        }

        return count;
    }
}

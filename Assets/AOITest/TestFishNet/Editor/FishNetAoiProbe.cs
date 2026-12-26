using System;
using System.Collections.Generic;
using FishNet.Component.Observing;
using FishNet.Connection;
using FishNet.Object;
using UnityEditor;
using UnityEngine;

/// <summary>
/// 验证 FishNet 原始距离可见性规则的编辑器测试入口。
/// </summary>
internal static class FishNetAoiProbe
{
    private static readonly List<GameObject> createdObjects = new List<GameObject>();
    internal static Transform NewTransform()
    {
        var obj = new GameObject("AOITest FishNet fixture");
        obj.hideFlags = HideFlags.HideAndDontSave;
        createdObjects.Add(obj);
        return obj.transform;
    }

    private static void Check(bool value, string message)
    {
        if (!value)
        {
            throw new InvalidOperationException(message);
        }
    }

    [MenuItem("AOITest/Network diagnostics/FishNet exact source")]
    public static void Run()
    {
        try
        {
            var condition = new DistanceCondition
            {
                NetworkObject = new NetworkObject()
            };
            condition.SetMaximumDistance(100);
            var local = new NetworkConnection();
            var watch = new NetworkObject();
            local.Objects.Add(watch);
            bool Seen(float x, bool previous)
            {
                watch.transform.position = Vector3.right * x;
                return condition.ConditionMet(local, previous, out _);
            }

            Check(Seen(100, false), "100m entry must be inclusive");
            Check(!Seen(105, false) && Seen(105, true), "105m must depend on prior membership");
            Check(Seen(110, true) && !Seen(110.01f, true), "110m keep/exit boundary");
            bool active = false;
            foreach (float x in new[]
            {
                99f,
                101f,
                99f,
                101f,
                99f,
                101f
            }

            )
            {
                active = Seen(x, active);
                Check(active, "jitter inside hysteresis");
            }

            Check(!Seen(1000, true), "camera-position proxy moved beyond radius");
            Check(Seen(0, false), "primary reset");
            var far = new DistanceCondition
            {
                NetworkObject = new NetworkObject()
            };
            far.NetworkObject.transform.position = Vector3.right * 1000f;
            far.SetMaximumDistance(100);
            var preview = new NetworkConnection();
            var remote = new NetworkObject();
            remote.transform.position = Vector3.right * 1000f;
            preview.Objects.Add(remote);
            Check(!far.ConditionMet(local, false, out _) && far.ConditionMet(preview, false, out _), "separate observer state");
            local.Objects.Add(remote);
            Check(far.ConditionMet(local, false, out _), "same connection combines owned objects; not an independent preview");
            Debug.Log("FishNet original DistanceCondition diagnostics passed. Network shell only; no camera renderer or 40k broadphase.");
        }
        finally
        {
            foreach (var obj in createdObjects)
            {
                UnityEngine.Object.DestroyImmediate(obj);
            }

            createdObjects.Clear();
        }
    }
}

using System;
using System.Collections.Generic;
using Mirage;
using UnityEditor;
using UnityEngine;

/// <summary>
/// 验证 Mirage 原始可见性规则的编辑器测试入口。
/// </summary>
internal static class MirageAoiProbe
{
    private static readonly List<GameObject> createdObjects = new List<GameObject>();
    internal static Transform NewTransform()
    {
        var obj = new GameObject("AOITest Mirage fixture");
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

    [MenuItem("AOITest/Network diagnostics/Mirage exact source")]
    public static void Run()
    {
        try
        {
            var condition = new NetworkProximityChecker
            {
                VisibilityRange = 100
            };
            var main = new TestPlayer();
            bool expected = true;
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
                main.Identity.transform.position = Vector3.right * x;
                Check(condition.OnCheckObserver(main) == expected, "single-threshold jitter");
                expected = !expected;
            }

            main.Identity.transform.position = Vector3.right * 100f;
            Check(!condition.OnCheckObserver(main), "exact threshold must be excluded");
            main.Identity.transform.position = Vector3.zero;
            Check(condition.OnCheckObserver(main), "primary near must be included");
            var remote = new TestPlayer();
            remote.Identity.transform.position = Vector3.right * 1000f;
            var far = new NetworkProximityChecker
            {
                VisibilityRange = 100
            };
            far.Identity.transform.position = remote.Identity.transform.position;
            far.Server.AuthenticatedPlayers.AddRange(new INetworkPlayer[] { main, remote, null, new TestPlayer { HasCharacter = false } });
            var observers = new HashSet<INetworkPlayer>();
            far.OnRebuildObservers(observers, false);
            Check(observers.SetEquals(new[] { remote }), "remote observer set must independently reject empty and characterless entries");
            far.ForceHidden = true;
            observers.Clear();
            far.OnRebuildObservers(observers, false);
            Check(observers.Count == 0 && !far.OnCheckObserver(remote), "ForceHidden must gate both entries");
            Debug.Log("Mirage original observer diagnostics passed. Network shell only; no camera renderer or 40k broadphase.");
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

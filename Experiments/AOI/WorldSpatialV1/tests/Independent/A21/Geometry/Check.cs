using System;
using System.Collections.Generic;

namespace A21GeometryIndependent;

/// <summary>独立验收断言与计数：失败抛出携带标签的首错，供正常档与可撤负控识别。</summary>
internal static class Check
{
    public static int Checks { get; private set; }

    public static void Ok(bool condition, string label)
    {
        Checks++;
        if (!condition)
        {
            throw new InvalidOperationException("A21 Geometry INDEPENDENT failed: " + label);
        }
    }

    public static void Equal(long actual, long expected, string label)
    {
        Ok(actual == expected, label + " expected=" + expected + " actual=" + actual);
    }

    public static void Equal(string actual, string expected, string label)
    {
        Ok(string.Equals(actual, expected, StringComparison.Ordinal), label + " expected=" + expected + " actual=" + actual);
    }

    public static void Equal(bool actual, bool expected, string label)
    {
        Ok(actual == expected, label + " expected=" + expected + " actual=" + actual);
    }

    public static void Near(double actual, double expected, string label)
    {
        Ok(Math.Abs(actual - expected) <= 1e-9, label + " expected=" + expected + " actual=" + actual);
    }

    public static void SetEqual(IEnumerable<string> actual, IEnumerable<string> expected, string label)
    {
        HashSet<string> left = new HashSet<string>(actual, StringComparer.Ordinal);
        HashSet<string> right = new HashSet<string>(expected, StringComparer.Ordinal);
        Ok(left.SetEquals(right), label + " expected={" + string.Join(",", right) + "} actual={" + string.Join(",", left) + "}");
    }
}

using System;
using System.Collections.Generic;

namespace WorldSpatial.V1.Benchmarks.Cloud.Recompute;

/// <summary>固定公式的样本统计结果：升序原始分布、均值、最近秩 P95/P99、最大、总体方差与标准差。</summary>
public sealed class StatSummary
{
    public StatSummary(
        int count,
        double min,
        double mean,
        double p95,
        double p99,
        double max,
        double variance,
        double stdDev,
        double[] sortedValues)
    {
        Count = count;
        Min = min;
        Mean = mean;
        P95 = p95;
        P99 = p99;
        Max = max;
        Variance = variance;
        StdDev = stdDev;
        SortedValues = sortedValues;
    }

    public int Count { get; }
    public double Min { get; }
    public double Mean { get; }
    public double P95 { get; }
    public double P99 { get; }
    public double Max { get; }
    public double Variance { get; }
    public double StdDev { get; }
    public double[] SortedValues { get; }
}

/// <summary>独立复算统计：不依赖运行器统计代码，固定升序排序、最近秩分位与总体方差定义。</summary>
public static class RecomputeStatistics
{
    public const string FormulaVersion = "A22-Recompute-v1";
    public const string MeanFormula = "sum(x)/n";
    public const string PercentileFormula = "nearest-rank ceil(p*n)-1 on ascending order";
    public const string VarianceFormula = "population sum((x-mean)^2)/n";

    public static StatSummary Compute(IReadOnlyList<double> values)
    {
        if (values == null || values.Count == 0)
        {
            throw new ArgumentException("statistics require at least one sample", nameof(values));
        }

        double[] sorted = new double[values.Count];
        double sum = 0;
        for (int i = 0; i < values.Count; i++)
        {
            double value = values[i];
            if (double.IsNaN(value) || double.IsInfinity(value) || value < 0)
            {
                throw new ArgumentOutOfRangeException(nameof(values), "samples must be finite and nonnegative");
            }

            sorted[i] = value;
            sum += value;
        }

        Array.Sort(sorted);
        double mean = sum / sorted.Length;
        double sumSquares = 0;
        for (int i = 0; i < sorted.Length; i++)
        {
            double diff = sorted[i] - mean;
            sumSquares += diff * diff;
        }

        double variance = sumSquares / sorted.Length;
        return new StatSummary(
            sorted.Length,
            sorted[0],
            mean,
            NearestRank(sorted, 0.95),
            NearestRank(sorted, 0.99),
            sorted[sorted.Length - 1],
            variance,
            Math.Sqrt(variance),
            sorted);
    }

    public static double NearestRank(double[] sortedValues, double percentile)
    {
        int rank = (int)Math.Ceiling(percentile * sortedValues.Length);
        int index = rank - 1;
        if (index < 0)
        {
            index = 0;
        }

        if (index >= sortedValues.Length)
        {
            index = sortedValues.Length - 1;
        }

        return sortedValues[index];
    }
}

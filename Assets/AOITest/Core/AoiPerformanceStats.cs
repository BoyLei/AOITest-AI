using System;
using System.Globalization;
using System.Text;

namespace AOITest
{
    /// <summary>
    /// 记录独立性能指标的全量累计值、最高及最低样本和有限窗口百分位。
    /// 采样路径不分配托管内存，格式化结果仅在读取报告时生成。
    /// </summary>
    internal sealed class AoiPerformanceStats
    {
        private readonly string name;
        private readonly double[] samples;
        private readonly double[] orderedSamples;
        private readonly ExtremeSample[] top;
        private readonly ExtremeSample[] bottom;
        private int nextSample;
        private double min;
        private double max;
        private double mean;
        private bool orderDirty;

        /// <summary>
        /// 记录极值及对应测试帧，便于区分不同测试时刻。
        /// </summary>
        private readonly struct ExtremeSample
        {
            public readonly double Value;
            public readonly int Frame;

            public ExtremeSample(double value, int frame)
            {
                Value = value;
                Frame = frame;
            }
        }

        public string Name => name;
        public long Count { get; private set; }
        public long RejectedCount { get; private set; }
        public int SampleCount { get; private set; }
        public int SampleCapacity => samples.Length;
        public long OverwrittenCount => Count - SampleCount;
        public int ExtremeCount => (int)Math.Min(Count, top.Length);
        public double Min => Count == 0 ? double.NaN : min;
        public double Max => Count == 0 ? double.NaN : max;
        public double Mean => Count == 0 ? double.NaN : mean;

        /// <summary>
        /// 分配固定的采样窗口、排序缓冲及全历史极值数组。满容量后仅百分位窗口覆盖最旧样本。
        /// </summary>
        public AoiPerformanceStats(string name, int sampleCapacity, int extremes = 5)
        {
            if (string.IsNullOrWhiteSpace(name))
            {
                throw new ArgumentException("Metric name is required.", nameof(name));
            }

            if (sampleCapacity <= 0)
            {
                throw new ArgumentOutOfRangeException(nameof(sampleCapacity));
            }

            if (extremes <= 0)
            {
                throw new ArgumentOutOfRangeException(nameof(extremes));
            }

            this.name = name;
            samples = new double[sampleCapacity];
            orderedSamples = new double[sampleCapacity];
            top = new ExtremeSample[extremes];
            bottom = new ExtremeSample[extremes];
        }

        /// <summary>
        /// 记录一次有效样本。NaN 和无穷值不进入任何统计，返回 false 并累加拒收数量。
        /// </summary>
        public bool Add(double value, int frame)
        {
            if (double.IsNaN(value) || double.IsInfinity(value))
            {
                RejectedCount++;
                return false;
            }

            int previousExtremeCount = ExtremeCount;
            Count++;
            if (Count == 1)
            {
                min = value;
                max = value;
                mean = value;
            }
            else
            {
                min = Math.Min(min, value);
                max = Math.Max(max, value);
                // 分别按比重累加，避免具有相反符号的大样本在求差时溢出。
                mean = mean * ((Count - 1d) / Count) + value / Count;
            }

            samples[nextSample] = value;
            nextSample++;
            if (nextSample == samples.Length)
            {
                nextSample = 0;
            }

            if (SampleCount < samples.Length)
            {
                SampleCount++;
            }

            var sample = new ExtremeSample(value, frame);
            InsertExtreme(top, previousExtremeCount, sample, true);
            InsertExtreme(bottom, previousExtremeCount, sample, false);
            orderDirty = true;
            return true;
        }

        private static void InsertExtreme(ExtremeSample[] buffer, int count, ExtremeSample sample, bool descending)
        {
            int index = 0;
            while (index < count)
            {
                double existing = buffer[index].Value;
                if (descending ? sample.Value > existing : sample.Value < existing)
                {
                    break;
                }

                index++;
            }

            if (index >= buffer.Length)
            {
                return;
            }

            // 同值维持采样顺序。数组满容量时移除排序末尾的旧值。
            int last = Math.Min(count, buffer.Length - 1);
            for (int i = last; i > index; i--)
            {
                buffer[i] = buffer[i - 1];
            }

            buffer[index] = sample;
        }

        /// <summary>
        /// 重设统计并复用预分配内存。调用后旧样本不会出现在本轮统计。
        /// </summary>
        public void Reset()
        {
            Count = 0;
            RejectedCount = 0;
            SampleCount = 0;
            nextSample = 0;
            min = 0;
            max = 0;
            mean = 0;
            orderDirty = false;
        }

        /// <summary>
        /// 返回最近有效样本窗口的近邻秩百分位；fraction 范围为 [0, 1]。
        /// 空窗口返回 NaN，0 表示窗口最小值，1 表示最大值。
        /// </summary>
        public double Percentile(double fraction)
        {
            if (double.IsNaN(fraction) || fraction < 0 || fraction > 1)
            {
                throw new ArgumentOutOfRangeException(nameof(fraction));
            }

            if (SampleCount == 0)
            {
                return double.NaN;
            }

            if (orderDirty)
            {
                Array.Copy(samples, orderedSamples, SampleCount);
                Array.Sort(orderedSamples, 0, SampleCount);
                orderDirty = false;
            }

            int index = Math.Max(0, (int)Math.Ceiling(fraction * SampleCount) - 1);
            return orderedSamples[index];
        }

        /// <summary>
        /// 输出累计次数、全历史均值和极值，以及最近采样窗口的百分位。
        /// </summary>
        public string Summary()
        {
            return string.Format(CultureInfo.InvariantCulture,
                "{0}: count={1} mean={2:G9} min={3:G9} max={4:G9} p50={5:G9} p95={6:G9} p99={7:G9} window={8}/{9} overwritten={10} rejected={11}",
                name, Count, Mean, Min, Max, Percentile(.50), Percentile(.95), Percentile(.99),
                SampleCount, SampleCapacity, OverwrittenCount, RejectedCount);
        }

        public string TopSummary() => FormatExtremes(top);
        public string BottomSummary() => FormatExtremes(bottom);

        private string FormatExtremes(ExtremeSample[] buffer)
        {
            if (ExtremeCount == 0)
            {
                return "n/a";
            }

            var result = new StringBuilder(ExtremeCount * 24);
            for (int i = 0; i < ExtremeCount; i++)
            {
                if (i != 0)
                {
                    result.Append(", ");
                }

                result.Append(buffer[i].Value.ToString("G9", CultureInfo.InvariantCulture));
                result.Append("@frame=");
                result.Append(buffer[i].Frame.ToString(CultureInfo.InvariantCulture));
            }

            return result.ToString();
        }
    }
}

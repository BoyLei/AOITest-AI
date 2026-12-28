using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

namespace WorldSpatial.V1.Benchmarks.Cloud;

/// <summary>
/// 本机 Mac 负载/环境采样器：场景/运行边界记录 loadavg、活跃进程摘要与可观测热信息，运行期间低开销后台轮询 load；
/// 采样开销单独累计，不进入任何世界测量块，也不终止或抢占其他进程；不输出个人绝对路径。
/// </summary>
public sealed class BenchmarkEnvironmentSampler : IDisposable
{
    private readonly object gate = new();
    private readonly string scenarioId;
    private readonly int intervalMs;
    private readonly StreamWriter writer;
    private readonly Thread thread;
    private readonly ManualResetEventSlim stopEvent = new(false);
    private string currentRunId = "";
    private string currentArm = "";
    private bool currentWarmup;
    private int currentRound = -1;
    private bool started;
    private bool stopped;
    private double totalSamplingOverheadMs;

    public BenchmarkEnvironmentSampler(string scenarioId, string filePath, int intervalMs)
    {
        if (string.IsNullOrEmpty(scenarioId))
        {
            throw new ArgumentException("scenario id required", nameof(scenarioId));
        }

        if (intervalMs <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(intervalMs));
        }

        this.scenarioId = scenarioId;
        this.intervalMs = intervalMs;
        string? directory = Path.GetDirectoryName(filePath);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        writer = new StreamWriter(new FileStream(filePath, FileMode.Create, FileAccess.Write, FileShare.Read), new UTF8Encoding(false));
        thread = new Thread(Loop)
        {
            IsBackground = true,
            Name = "A22-EnvironmentSampler"
        };
    }

    public double TotalSamplingOverheadMs
    {
        get
        {
            lock (gate)
            {
                return totalSamplingOverheadMs;
            }
        }
    }

    public void Start()
    {
        if (started)
        {
            return;
        }

        started = true;
        Sample("scenario-before", true);
        thread.Start();
    }

    public void BeforeRun(string runId, string arm, bool warmup, int round)
    {
        lock (gate)
        {
            currentRunId = runId;
            currentArm = arm;
            currentWarmup = warmup;
            currentRound = round;
        }

        Sample("run-before", true);
    }

    public void AfterRun(string runId, string arm, bool warmup, int round)
    {
        Sample("run-after", true);
        lock (gate)
        {
            currentRunId = "";
            currentArm = "";
            currentWarmup = false;
            currentRound = -1;
        }
    }

    public void Stop()
    {
        if (stopped)
        {
            return;
        }

        stopped = true;
        stopEvent.Set();
        if (thread.IsAlive)
        {
            thread.Join();
        }

        Sample("scenario-after", true);
        lock (gate)
        {
            writer.Flush();
        }
    }

    public void Dispose()
    {
        Stop();
        stopEvent.Dispose();
        writer.Dispose();
    }

    private void Loop()
    {
        while (!stopEvent.Wait(intervalMs))
        {
            string runId;
            string arm;
            bool warmup;
            int round;
            lock (gate)
            {
                if (stopped)
                {
                    break;
                }

                runId = currentRunId;
                arm = currentArm;
                warmup = currentWarmup;
                round = currentRound;
            }

            string phase = runId.Length > 0 ? "during-run" : "during-scenario";
            Sample(phase, false, runId, arm, warmup, round);
        }
    }

    private void Sample(string phase, bool fullSnapshot)
    {
        string runId;
        string arm;
        bool warmup;
        int round;
        lock (gate)
        {
            runId = currentRunId;
            arm = currentArm;
            warmup = currentWarmup;
            round = currentRound;
        }

        Sample(phase, fullSnapshot, runId, arm, warmup, round);
    }

    private void Sample(string phase, bool fullSnapshot, string runId, string arm, bool warmup, int round)
    {
        long start = Stopwatch.GetTimestamp();
        double[] loads = { -1, -1, -1 };
        try
        {
            if (!double.IsFinite(loads[0]))
            {
                loads = ReadLoad();
            }
        }
        catch
        {
            loads = new[] { -1.0, -1.0, -1.0 };
        }

        int processCount = -1;
        List<string> topProcesses = new();
        string thermalNote = "";
        if (fullSnapshot)
        {
            CaptureProcesses(out processCount, topProcesses);
            thermalNote = CaptureThermal();
        }

        double partialMs = ElapsedMs(start);
        StringBuilder b = new();
        b.Append("{\"scenarioId\":");
        A22Canon.AppendQuoted(b, scenarioId);
        b.Append(",\"runId\":");
        A22Canon.AppendQuoted(b, runId);
        b.Append(",\"arm\":");
        A22Canon.AppendQuoted(b, arm);
        b.Append(",\"warmup\":").Append(warmup ? "true" : "false");
        b.Append(",\"round\":").Append(round.ToString(CultureInfo.InvariantCulture));
        b.Append(",\"phase\":");
        A22Canon.AppendQuoted(b, phase);
        b.Append(",\"environmentClass\":");
        A22Canon.AppendQuoted(b, BenchmarkFullP01.EnvironmentClass);
        b.Append(",\"timestampUtc\":");
        A22Canon.AppendQuoted(b, DateTime.UtcNow.ToString("o", CultureInfo.InvariantCulture));
        b.Append(",\"load1\":").Append(A22Canon.D(loads[0]));
        b.Append(",\"load5\":").Append(A22Canon.D(loads[1]));
        b.Append(",\"load15\":").Append(A22Canon.D(loads[2]));
        b.Append(",\"activeProcessCount\":").Append(processCount.ToString(CultureInfo.InvariantCulture));
        b.Append(",\"topProcesses\":[");
        for (int i = 0; i < topProcesses.Count; i++)
        {
            if (i > 0)
            {
                b.Append(',');
            }

            A22Canon.AppendQuoted(b, topProcesses[i]);
        }

        b.Append("],\"thermalNote\":");
        A22Canon.AppendQuoted(b, thermalNote);
        b.Append(",\"samplingOverheadMs\":").Append(A22Canon.D(partialMs));
        b.Append('}');
        string line = b.ToString();
        lock (gate)
        {
            writer.WriteLine(line);
            writer.Flush();
            double totalMs = ElapsedMs(start);
            totalSamplingOverheadMs += totalMs;
        }
    }

    private static double ElapsedMs(long start)
    {
        return (Stopwatch.GetTimestamp() - start) * 1000.0 / Stopwatch.Frequency;
    }

    private static double[] ReadLoad()
    {
        double[] values = { -1, -1, -1 };
        try
        {
            if ((OperatingSystem.IsMacOS() || OperatingSystem.IsLinux()) && GetLoadAvg(values, 3) == 3)
            {
                return values;
            }
        }
        catch
        {
            // 非 libc 平台返回 -1，不伪造负载。
        }

        return new[] { -1.0, -1.0, -1.0 };
    }

    private static void CaptureProcesses(out int processCount, List<string> topProcesses)
    {
        processCount = -1;
        topProcesses.Clear();
        try
        {
            Process[] processes = Process.GetProcesses();
            processCount = Math.Max(0, processes.Length - 1);
            int selfPid = Environment.ProcessId;
            List<ProcessEntry> top = new();
            for (int i = 0; i < processes.Length; i++)
            {
                Process process = processes[i];
                try
                {
                    if (process.Id == selfPid)
                    {
                        continue;
                    }

                    string name = Sanitize(process.ProcessName);
                    long megabytes = 0;
                    try
                    {
                        megabytes = process.WorkingSet64 / (1024 * 1024);
                    }
                    catch
                    {
                        megabytes = 0;
                    }

                    top.Add(new ProcessEntry(name, megabytes));
                }
                catch
                {
                    // 进程可能在采样期间退出，跳过。
                }
                finally
                {
                    process.Dispose();
                }
            }

            top.Sort((left, right) => right.Megabytes.CompareTo(left.Megabytes));
            for (int i = 0; i < Math.Min(3, top.Count); i++)
            {
                topProcesses.Add(top[i].Name + ":" + top[i].Megabytes.ToString(CultureInfo.InvariantCulture) + "MB");
            }
        }
        catch
        {
            processCount = -1;
            topProcesses.Clear();
        }
    }

    private static string CaptureThermal()
    {
        if (!OperatingSystem.IsMacOS())
        {
            return "";
        }

        try
        {
            ProcessStartInfo info = new("pmset", "-g therm")
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true
            };
            using Process? process = Process.Start(info);
            if (process == null)
            {
                return "";
            }

            string output = process.StandardOutput.ReadToEnd();
            string error = process.StandardError.ReadToEnd();
            if (!process.WaitForExit(500))
            {
                try
                {
                    process.Kill();
                }
                catch
                {
                    // 超时结束自身启动的采样子进程失败时继续返回已捕获文本。
                }
            }

            string combined = output + " " + error;
            StringBuilder builder = new();
            string[] lines = combined.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
            for (int i = 0; i < lines.Length && builder.Length < 240; i++)
            {
                string line = Sanitize(lines[i]);
                if (line.Length == 0)
                {
                    continue;
                }

                if (builder.Length > 0)
                {
                    builder.Append(" | ");
                }

                builder.Append(line);
            }

            return builder.ToString();
        }
        catch
        {
            return "";
        }
    }

    private static string Sanitize(string text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return "";
        }

        string result = text.Replace("\r", " ").Replace("\n", " ").Trim();
        result = result.Replace("/" + "Users" + "/", "~/");
        result = result.Replace("/" + "home" + "/", "~/");
        result = result.Replace("/" + "tmp" + "/", "~/");
        result = result.Replace("/" + "private" + "/", "~/");
        return result.Length > 160 ? result.Substring(0, 160) : result;
    }

    [DllImport("libc", SetLastError = true, EntryPoint = "getloadavg")]
    private static extern int GetLoadAvg([Out] double[] loadavg, int nelem);

    /// <summary>进程摘要项：仅保留净化后的进程名与工作集兆字节，不含路径或用户标识。</summary>
    private readonly struct ProcessEntry
    {
        public ProcessEntry(string name, long megabytes)
        {
            Name = name;
            Megabytes = megabytes;
        }

        public string Name { get; }

        public long Megabytes { get; }
    }
}

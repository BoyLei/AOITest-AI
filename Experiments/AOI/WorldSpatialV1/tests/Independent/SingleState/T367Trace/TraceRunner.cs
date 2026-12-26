using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using WorldSpatial.V1.Contracts;
using WorldSpatial.V1.Tests.SingleState.Geometry;

namespace Independent.SingleState
{
    /// <summary>原几何用例只加观测。每轨以实际的派发入口断开拍次，并独立保存未分段的全部标记。</summary>
    internal static class TraceRunner
    {
        private static int Main(string[] args)
        {
            CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
#if CANDIDATE
            const string Arm = "C-direct";
            const int Session = 20400;
#else
            const string Arm = "A";
            const int Session = 20100;
#endif
            if (args.Length != 2 || args[0] != Arm && args[0] != "inputs")
            {
                throw new ArgumentException("invalid isolated arm");
            }
            string directory = args[1];
            var data = new FrozenData(directory);
            if (args[0] == "inputs")
            {
                return 0;
            }
            using var raw = Open(directory, "raw");
            using var normalized = Open(directory, "normalized");
            using var differences = Open(directory, "differences");
            using var summary = Open(directory, "summary");
            using var hooks = Open(directory, "hooks");
            using var frames = Open(directory, "frames");
            int index = 0;
            int failed = 0;
            bool invalid = false;
            foreach (FrozenData.Track track in data.Tracks)
            {
                index++;
                var owner = new WorldSession(367000 + index, Session + index);
                var item = new Ledger(track.Id, owner, index);
                item.Begin(track.Frames[0].Tick, "Construct", 0);
                var sequence = new List<string>();
                FaultProbe.OnHit = sequence.Add;
                try
                {
                    if (FaultProbe.Mutation != null)
                    {
                        throw new InvalidOperationException("unexpected mutation");
                    }
                    new GeometryTrial(Arm, item, track).Run(data.Answers);
                    int at = 0;
                    foreach (FrozenData.Frame frame in track.Frames)
                    {
                        int end = sequence.IndexOf("dispatch.before", at);
                        if (end < at)
                        {
                            throw new InvalidDataException("missing dispatch");
                        }
                        string[] span = sequence.GetRange(at, end + 1 - at).ToArray();
                        frames.WriteLine(Ledger.Encode(new { track.Id, frame.Tick, frame.Operations, Hooks = span }));
                        at = end + 1;
                    }
                    if (sequence.Skip(at).Contains("dispatch.before") || item.CompleteFrames != track.Frames.Length)
                    {
                        throw new InvalidDataException("wrong frame count");
                    }
                }
                catch (Exception error)
                {
                    item.Exception(error);
                }
                finally
                {
                    FaultProbe.OnHit = null;
                }
                hooks.WriteLine(Ledger.Encode(new { track.Id, owner, sequence }));
                foreach (string line in item.Raw)
                {
                    raw.WriteLine(line);
                }
                foreach (string line in item.Normalized)
                {
                    normalized.WriteLine(line);
                }
                foreach (string line in item.Failures)
                {
                    differences.WriteLine(line);
                }
                summary.WriteLine(Ledger.Encode(item.Summary()));
                invalid |= item.Invalid;
                failed += item.Failures.Count > 0 ? 1 : 0;
            }
            Console.WriteLine($"{Arm} tracks={index} failed={failed} invalid={invalid}");
            return invalid ? 2 : failed == 0 ? 0 : 1;
        }

        private static StreamWriter Open(string directory, string stem)
        {
            return new StreamWriter(File.Open(Path.Combine(directory, stem + ".jsonl"), FileMode.CreateNew))
            {
                NewLine = "\n"
            };
        }
    }
}

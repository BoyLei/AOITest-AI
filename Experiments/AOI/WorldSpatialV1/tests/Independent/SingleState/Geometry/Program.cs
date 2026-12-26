using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using WorldSpatial.V1.Contracts;

namespace WorldSpatial.V1.Tests.SingleState.Geometry
{
    /// <summary>独立运行冻结轨迹。业务失败与资料或执行错误分列，保留每条轨的全部读回。</summary>
    internal static class Program
    {
        /// <summary>inputs 只展开资源并核对真值。其他模式使用独立会话，0 为全过，1 为业务失败，2 为执行无效。</summary>
        private static int Main(string[] args)
        {
            CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
            if (args.Length != 2 || !Supported(args[0]))
            {
                Console.Error.WriteLine("Usage: Geometry <A|C-default|C-legacy|C-direct|inputs> <output-directory>");
                return 2;
            }
            try
            {
                string directory = Directory.CreateDirectory(args[1]).FullName;
                string[] files = args[0] == "inputs"
                    ? new[] { "inputs.jsonl", "expected.jsonl" }
                    : new[] { "inputs.jsonl", "expected.jsonl", "raw.jsonl", "normalized.jsonl",
                        "differences.jsonl", "first.jsonl", "summary.json" };
                if (files.Append("SHA256SUMS").Any(name => File.Exists(Path.Combine(directory, name))))
                {
                    throw new IOException("Geometry evidence already exists.");
                }
                var data = new FrozenData(directory);
                int exit = args[0] == "inputs" ? 0 : Run(args[0], directory, data);
                string[] hashes = files.Order(StringComparer.Ordinal)
                    .Select(name => $"{Digest(Path.Combine(directory, name))}  {name}").ToArray();
                WriteLines(directory, "SHA256SUMS", hashes);
                Console.WriteLine(string.Join("\n", hashes));
                return exit;
            }
            catch (Exception error)
            {
                Console.Error.WriteLine(error);
                return 2;
            }
        }

        private static bool Supported(string arm)
        {
#if CANDIDATE
            return arm is "inputs" or "C-default" or "C-legacy" or "C-direct";
#else
            return arm is "inputs" or "A";
#endif
        }

        private static int Run(string arm, string directory, FrozenData data)
        {
            int session = arm switch
            {
                "A" => 1,
                "C-default" => 2,
                "C-legacy" => 3,
                "C-direct" => 4,
                _ => throw new ArgumentException(arm)
            };
            var records = new List<Ledger>();
            foreach (FrozenData.Track track in data.Tracks)
            {
                int index = records.Count + 1;
                var owner = new WorldSession(367000 + index, session * 100 + index);
                var ledger = new Ledger(track.Id, owner, index);
                records.Add(ledger);
                ledger.Begin(track.Frames[0].Tick, "Construct", 0);
                try
                {
                    var trial = new GeometryTrial(arm, ledger, track);
                    trial.Run(data.Answers);
                }
                catch (Exception error)
                {
                    ledger.Exception(error);
                }
                Console.WriteLine(Ledger.Encode(ledger.Summary()));
            }
            WriteLines(directory, "raw.jsonl", records.SelectMany(item => item.Raw));
            WriteLines(directory, "normalized.jsonl", records.SelectMany(item => item.Normalized));
            WriteLines(directory, "differences.jsonl", records.SelectMany(item => item.Failures));
            WriteLines(directory, "first.jsonl", records.Where(item => item.Failures.Count != 0)
                .Select(item => item.Failures[0]));
            int completed = records.Sum(item => item.CompleteFrames);
            int direct = records.Sum(item => item.DirectCalls);
            int failed = records.Count(item => item.Failures.Count != 0);
            bool invalid = completed != 60 || direct != (arm == "C-direct" ? 8 : 0)
                || records.Any(item => item.Invalid);
            int exit = invalid ? 2 : failed == 0 ? 0 : 1;
            var summary = new
            {
                Arm = arm, Frames = completed, DirectCalls = direct, FailedTracks = failed, Exit = exit,
                Tracks = records.Select(item => item.Summary()).ToArray()
            };
            WriteLines(directory, "summary.json", new[] { Ledger.Encode(summary) });
            Console.WriteLine($"arm={arm} frames={completed} direct={direct} failedTracks={failed} exit={exit}");
            return exit;
        }

        private static void WriteLines(string directory, string name, IEnumerable<string> lines)
        {
            using var writer = new StreamWriter(Path.Combine(directory, name), false, new UTF8Encoding(false));
            writer.NewLine = "\n";
            foreach (string line in lines)
            {
                writer.WriteLine(line);
            }
        }

        private static string Digest(string path)
        {
            using FileStream file = File.OpenRead(path);
            return Convert.ToHexStringLower(SHA256.HashData(file));
        }
    }
}

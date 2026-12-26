using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using WorldSpatial.V1.Benchmarks.Cloud;

namespace WorldSpatial.V1.Tests.SingleState.Fixture
{
    /// <summary>先核对三场完整脚本与独立期望，再允许用对应构建重放，不进行计时。</summary>
    internal static class Program
    {
        public static int Main(string[] args)
        {
            CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
            if (args.Length != 2 || !IsSupported(args[0]))
            {
                Console.Error.WriteLine("Fixture <inputs|A|C-default|C-legacy|C-direct> <newOutputDirectory>");
                return 2;
            }

            string arm = args[0];
            string output = Path.Combine(Path.GetFullPath(args[1]), "a22");
            if (Directory.Exists(output) && Directory.EnumerateFileSystemEntries(output).Any())
            {
                Console.Error.WriteLine($"Output must be new or empty: {output}");
                return 2;
            }
            Directory.CreateDirectory(output);
            try
            {
                FrozenInputs.CheckSources();
                var cases = new List<BenchmarkFixture>();
                foreach (BenchmarkFixture fixture in FrozenInputs.Generate())
                {
                    string folder = Directory.CreateDirectory(Path.Combine(output, fixture.Spec.ScenarioId)).FullName;
                    FrozenInputs.WriteScriptAndViews(fixture, folder);
                    ExpectedWorld.WriteExpectations(fixture, folder);
                    cases.Add(fixture);
                }
                string manifest = WriteManifest(output, "inputs.sha256");
                Console.WriteLine($"inputs.sha256 {Digest(manifest)}");
                if (arm != "inputs")
                {
                    string expected = FindFrozenManifest(args[1]);
                    Require(!string.Equals(expected, manifest, StringComparison.OrdinalIgnoreCase)
                        && File.ReadAllBytes(expected).AsSpan().SequenceEqual(File.ReadAllBytes(manifest)),
                        $"Input/expectation mismatch against {expected}");
                    foreach (BenchmarkFixture fixture in cases)
                    {
                        Replay.Run(arm, fixture, Path.Combine(output, fixture.Spec.ScenarioId));
                    }
                }
                string final = WriteManifest(output, "files.sha256");
                Console.WriteLine($"{arm} PASS {Digest(final)}");
                return 0;
            }
            catch (Exception error)
            {
                File.WriteAllText(Path.Combine(output, "first-failure.txt"), error + "\n");
                Console.Error.WriteLine(error);
                return 1;
            }
        }

        private static bool IsSupported(string arm)
        {
#if CANDIDATE
            return arm is "inputs" or "C-default" or "C-legacy" or "C-direct";
#else
            return arm is "inputs" or "A";
#endif
        }

        internal static void Require(bool success, string message)
        {
            if (!success)
            {
                throw new InvalidDataException(message);
            }
        }

        internal static StreamWriter Open(string directory, string name)
        {
            Stream sink = new FileStream(Path.Combine(directory, name), FileMode.CreateNew, FileAccess.Write);
            if (name.EndsWith(".gz", StringComparison.Ordinal))
            {
                sink = new GZipStream(sink, CompressionLevel.Fastest);
            }
            return new StreamWriter(sink, new UTF8Encoding(false), 65536) { NewLine = "\n" };
        }

        internal static string Digest(string file)
        {
            using FileStream stream = File.OpenRead(file);
            return Convert.ToHexStringLower(SHA256.HashData(stream));
        }

        private static string WriteManifest(string output, string name)
        {
            string path = Path.Combine(output, name);
            string[] files = Directory.GetFiles(output, "*", SearchOption.AllDirectories);
            Array.Sort(files, StringComparer.Ordinal);
            using StreamWriter writer = Open(output, name);
            foreach (string file in files)
            {
                string relative = Path.GetRelativePath(output, file).Replace('\\', '/');
                writer.WriteLine($"{Digest(file)}  {relative}");
            }
            return path;
        }

        private static string FindFrozenManifest(string output)
        {
            string? custom = Environment.GetEnvironmentVariable("AOI_FIXTURE_INPUTS");
            if (!string.IsNullOrWhiteSpace(custom))
            {
                return Path.GetFullPath(Path.Combine(custom, "a22", "inputs.sha256"));
            }
            var directory = new DirectoryInfo(output);
            if (directory.Parent?.Name == "Fixture" && directory.Parent?.Parent?.Parent?.Parent?.Name == "run")
            {
                DirectoryInfo profile = directory.Parent!.Parent!;
                DirectoryInfo evidence = profile.Parent!.Parent!.Parent!;
                string root = Path.Combine(evidence.FullName, "inputs", "A", profile.Name, "Fixture");
                string sameTag = Path.Combine(root, directory.Name, "a22", "inputs.sha256");
                if (File.Exists(sameTag))
                {
                    return sameTag;
                }
                string[] frozen = Directory.GetFiles(root, "inputs.sha256", SearchOption.AllDirectories);
                if (frozen.Length != 1)
                {
                    throw new InvalidDataException("Select the reviewed inputs tag with AOI_FIXTURE_INPUTS.");
                }
                return frozen[0];
            }
            return Path.GetFullPath(Path.Combine(output, "..", "inputs", "a22", "inputs.sha256"));
        }
    }
}

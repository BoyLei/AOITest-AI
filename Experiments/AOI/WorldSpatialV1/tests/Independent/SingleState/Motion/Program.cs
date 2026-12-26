using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace WorldSpatial.V1.Tests.Independent.SingleState.Motion
{
    /// <summary>生成可逐项复核的输入、期望和文件指纹，输入模式独立于 AOI 业务入口。</summary>
    internal static class Program
    {
        private const string Approved = "e5d918de4672cc7c63487a7e138721bf82c3fa88d75feef9494571db22e4a40c";
        private static readonly JsonSerializerOptions options = new()
        {
            Converters = { new BitWriter(), new JsonStringEnumConverter() }
        };

        internal static string Json(object? item) => JsonSerializer.Serialize(item, options);

        internal static string Hash(string path)
        {
            using Stream input = File.OpenRead(path);
            return Convert.ToHexStringLower(SHA256.HashData(input));
        }

        /// <summary>已存在的冻结文件只可逐字节验证，不能在后续运行中替换。</summary>
        private static string Freeze(string directory, string name, string contents)
        {
            string path = Path.Combine(directory, name);
            byte[] bytes = Encoding.UTF8.GetBytes(contents);
            if (File.Exists(path))
            {
                if (!File.ReadAllBytes(path).AsSpan().SequenceEqual(bytes))
                {
                    throw new InvalidDataException($"Freeze mismatch: {path}");
                }
            }
            else
            {
                using var output = new FileStream(path, FileMode.CreateNew, FileAccess.Write);
                output.Write(bytes);
            }
            return Hash(path);
        }

        /// <summary>独立运行目录必须指向另存的已审核冻结件，缺件、指向自身或任一摘要不符时禁止进入业务世界。</summary>
        private static void VerifyFrozen(string output, string inputs, string expected, string frozen)
        {
            string? source = Environment.GetEnvironmentVariable("SINGLE_FROZEN");
            if (string.IsNullOrWhiteSpace(source))
            {
                throw new InvalidDataException("SINGLE_FROZEN must point to the reviewed Motion inputs directory");
            }
            string directory = Path.TrimEndingDirectorySeparator(Path.GetFullPath(source));
            if (string.Equals(directory, Path.TrimEndingDirectorySeparator(output), StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidDataException("Use a separate directory for Motion output");
            }
            Verify("inputs.jsonl", inputs);
            Verify("expected.jsonl", expected);
            Verify("freeze.json", frozen);

            void Verify(string file, string actual)
            {
                string reviewed = Hash(Path.Combine(directory, file));
                if (actual != reviewed)
                {
                    throw new InvalidDataException($"{file} reviewed={reviewed} actual={actual}");
                }
            }
        }

        private static int Main(string[] args)
        {
            CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
            CultureInfo.CurrentUICulture = CultureInfo.InvariantCulture;
            if (args.Length != 2 || args[0] is not ("A" or "C-default" or "C-legacy" or "C-direct" or "inputs"))
            {
                Console.Error.WriteLine("Motion <A|C-default|C-legacy|C-direct|inputs> <outputDirectory>");
                return 2;
            }
            string arm = args[0];
#if CANDIDATE
            if (arm == "A")
#else
            if (arm != "A" && arm != "inputs")
#endif
            {
                throw new ArgumentException("Build selection and arm disagree");
            }
            string directory = Directory.CreateDirectory(args[1]).FullName;
            Scenario[] cases = MotionCases.Build();
            Truth[][] truth = cases.Select(Truth.Build).ToArray();
            string inputs = Freeze(directory, "inputs.jsonl", string.Concat(cases.Select(c =>
                Json(new { c.Id, c.Settings, Frames = c.Steps.Select(s => s.Input).ToArray() }) + "\n")));
            string expected = Freeze(directory, "expected.jsonl", string.Concat(cases.Select((c, i) =>
                Json(new { c.Id, Frames = truth[i] }) + "\n")));
            string frozen = Freeze(directory, "freeze.json", Json(new
            {
                T12 = Approved,
                Cases = cases.Length,
                Frames = truth.Sum(t => t.Length),
                Inputs = inputs,
                Expected = expected
            }) + "\n");
            Console.WriteLine($"Motion cases={cases.Length} frames={truth.Sum(t => t.Length)} inputs={inputs} expected={expected} freeze={frozen}");
            int status = 0;
            if (arm != "inputs")
            {
                VerifyFrozen(directory, inputs, expected, frozen);
                status = ProductRun.Execute(arm, directory, cases, truth);
            }
            Assembly driver = typeof(Program).Assembly;
            var loaded = AppDomain.CurrentDomain.GetAssemblies()
                .Where(a => !a.IsDynamic && a.Location.Length > 0)
                .Where(a => a == driver || !a.FullName!.StartsWith("System.", StringComparison.Ordinal))
                .OrderBy(a => a.GetName().Name, StringComparer.Ordinal)
                .Select(a => new
                {
                    a.FullName,
                    a.Location,
                    Mvid = a.ManifestModule.ModuleVersionId,
                    Sha256 = Hash(a.Location)
                }).ToArray();
            Freeze(directory, "loaded.json", Json(new { arm, Runtime = Environment.Version.ToString(), loaded }) + "\n");
            return status;
        }

        /// <summary>双精度值以定长 IEEE 位写出，保留负零和相邻浮点数。</summary>
        private sealed class BitWriter : JsonConverter<double>
        {
            public override double Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
            {
                throw new NotSupportedException();
            }

            public override void Write(Utf8JsonWriter writer, double value, JsonSerializerOptions options)
            {
                writer.WriteStringValue($"0x{BitConverter.DoubleToUInt64Bits(value):X16}");
            }
        }
    }
}

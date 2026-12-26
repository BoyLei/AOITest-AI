using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using WorldSpatial.V1.Integration.StaticIngress;

namespace WorldSpatial.StaticV2.G01.Independent
{
    /// <summary>
    /// 独立外部消费者，验证真实烘焙描述纯值，不创建世界或调度器。
    /// </summary>
    internal static class Program
    {
        private const int ValidVersion = 1;
        private const double ValidWidth = 8;
        private const StaticBakeAxisConvention ValidAxis = StaticBakeAxisConvention.XzMetres;
        private const StaticOriginalGeometryConvention ValidGeometry = StaticOriginalGeometryConvention.WorldMeshOrExactAnalytic;
        private static int assertions;
        private static int failures;
        private static string? firstFailure;
        private static StreamWriter? report;
        private static int Main(string[] args)
        {
            try
            {
                if (args.Length != 8 || args[0] != "--card" || args[1] != "ST-G01" || args[2] != "--provider" || args[3] != "N/A" || args[4] != "--mode" || (args[5] != "positive" && args[5] != "negative") || args[6] != "--report")
                {
                    Console.Error.WriteLine("N-G01.GATE_ARGUMENT");
                    return 2;
                }

                string candidateSha = ReadRequiredHash("C2_G01_PRODUCT_DLL_SHA256");
                string consumerSha = ReadRequiredHash("C2_G01_CONSUMER_DLL_SHA256");
                string actualProduct = HashFile(typeof(StaticBakeManifest).Assembly.Location);
                string actualConsumer = HashFile(typeof(Program).Assembly.Location);
                if (actualProduct != candidateSha || actualConsumer != consumerSha)
                {
                    Console.Error.WriteLine("N-G01.GATE_ASSEMBLY product=" + actualProduct + " consumer=" + actualConsumer);
                    return 2;
                }

                report = new StreamWriter(new FileStream(args[7], FileMode.CreateNew, FileAccess.Write, FileShare.Read));
                Write(new { kind = "binding", card = "ST-G01", mode = args[5], provider = "N/A", actualProviderIds = Array.Empty<string>(), worldCreated = false, productAssembly = typeof(StaticBakeManifest).Assembly.GetName().Name, productDllSha256 = actualProduct, consumerDllSha256 = actualConsumer });
                Check("P-G01.00_REAL_ASSEMBLY", typeof(StaticBakeManifest).Assembly.GetName().Name == "WorldSpatial.StaticIngress" && typeof(StaticBakeManifest).Assembly != typeof(Program).Assembly, "distinct real project assembly");
                if (args[5] == "positive")
                {
                    VerifyPositive();
                }
                else
                {
                    VerifyNegative();
                }

                if (assertions <= 1)
                {
                    Write(new { kind = "summary", status = "REJECT", label = "N-G01.ZERO_PRODUCT_ASSERTIONS", assertions });
                    return 2;
                }

                Write(new { kind = "summary", status = failures == 0 ? "PASS" : "FAIL", assertions, failures, firstFailure });
                Console.WriteLine($"ST-G01 {args[5]} assertions={assertions} failures={failures} first={firstFailure ?? "-"}");
                return failures == 0 ? 0 : 1;
            }
            catch (Exception error)
            {
                Console.Error.WriteLine("N-G01.GATE_EXECUTION " + error.GetType().Name + ": " + error.Message);
                return 2;
            }
            finally
            {
                report?.Dispose();
            }
        }

        private static void VerifyPositive()
        {
            VerifyManifest("P-G01.01_WIDTH_8", Make(), true);
            VerifyManifest("P-G01.01_WIDTH_16", Make(width: 16), true);
            VerifyManifest("P-G01.02_WIDTH_FRACTION", Make(width: 0.125), true);
            VerifyManifest("P-G01.02_WIDTH_MIN_FINITE", Make(width: double.Epsilon), true);
            VerifyManifest("P-G01.02_WIDTH_MAX_FINITE", Make(width: double.MaxValue), true);
            VerifyManifest("P-G01.02_ORIGIN_NEGATIVE_ZERO", Make(x: -0.0, z: -0.0), true);
            StaticBakeManifest value = Make(width: 16);
            Check("P-G01.03_FORMAT", value.FormatVersion == ValidVersion, value.FormatVersion.ToString(CultureInfo.InvariantCulture));
            Check("P-G01.03_WIDTH", value.CellWidth == 16 && Make().CellWidth == 8, "16/8 original values");
            Check("P-G01.03_ORIGIN_X", value.OriginX == 0, "X=0");
            Check("P-G01.03_ORIGIN_Z", value.OriginZ == 0, "Z=0");
            Check("P-G01.03_AXIS", value.AxisConvention == ValidAxis, value.AxisConvention.ToString());
            Check("P-G01.03_ORIGINAL", value.OriginalGeometryConvention == ValidGeometry, value.OriginalGeometryConvention.ToString());
        }

        private static void VerifyNegative()
        {
            foreach ((string label, double width)in new[]
            {
                ("N-G01.01_WIDTH_NAN", double.NaN),
                ("N-G01.01_WIDTH_POS_INF", double.PositiveInfinity),
                ("N-G01.01_WIDTH_NEG_INF", double.NegativeInfinity),
                ("N-G01.01_WIDTH_ZERO", 0.0),
                ("N-G01.01_WIDTH_NEG_ZERO", -0.0),
                ("N-G01.01_WIDTH_NEGATIVE", -1.0)
            }

            )
            {
                VerifyManifest(label, Make(width: width), false);
                Check(label + "_PRESERVED", Make(width: width).CellWidth.Equals(width), Number(width));
            }

            foreach ((string suffix, double origin)in new[]
            {
                ("POS_NONZERO", 0.25),
                ("NEG_NONZERO", -1.0),
                ("NAN", double.NaN),
                ("POS_INF", double.PositiveInfinity),
                ("NEG_INF", double.NegativeInfinity)
            }

            )
            {
                VerifyManifest("N-G01.02_ORIGIN_X_" + suffix, Make(x: origin), false);
                VerifyManifest("N-G01.02_ORIGIN_Z_" + suffix, Make(z: origin), false);
                Check("N-G01.02_ORIGIN_X_" + suffix + "_PRESERVED", Make(x: origin).OriginX.Equals(origin), Number(origin));
                Check("N-G01.02_ORIGIN_Z_" + suffix + "_PRESERVED", Make(z: origin).OriginZ.Equals(origin), Number(origin));
            }

            foreach (int version in new[]
            {
                0,
                -1,
                2,
                int.MaxValue
            }

            )
            {
                VerifyManifest("N-G01.03_VERSION_" + version, Make(version: version), false);
                Check("N-G01.03_VERSION_" + version + "_PRESERVED", Make(version: version).FormatVersion == version, version.ToString(CultureInfo.InvariantCulture));
            }

            foreach (int axis in new[]
            {
                0,
                2,
                -1
            }

            )
            {
                StaticBakeAxisConvention value = (StaticBakeAxisConvention)axis;
                VerifyManifest("N-G01.04_AXIS_" + axis, Make(axis: value), false);
                Check("N-G01.04_AXIS_" + axis + "_PRESERVED", Make(axis: value).AxisConvention == value, value.ToString());
            }

            foreach (int geometry in new[]
            {
                0,
                2,
                -1
            }

            )
            {
                StaticOriginalGeometryConvention value = (StaticOriginalGeometryConvention)geometry;
                VerifyManifest("N-G01.05_ORIGINAL_" + geometry, Make(geometry: value), false);
                Check("N-G01.05_ORIGINAL_" + geometry + "_PRESERVED", Make(geometry: value).OriginalGeometryConvention == value, value.ToString());
            }

            VerifyManifest("N-G01.06_DEFAULT", default, false);
        }

        private static StaticBakeManifest Make(int version = ValidVersion, double width = ValidWidth, double x = 0, double z = 0, StaticBakeAxisConvention axis = ValidAxis, StaticOriginalGeometryConvention geometry = ValidGeometry)
        {
            return new StaticBakeManifest(version, width, x, z, axis, geometry);
        }

        private static void VerifyManifest(string label, StaticBakeManifest value, bool expected)
        {
            bool actual = value.IsValid;
            Check(label, actual == expected, $"version={value.FormatVersion} width={Number(value.CellWidth)} origin=({Number(value.OriginX)},{Number(value.OriginZ)}) " + $"axis={(int)value.AxisConvention} original={(int)value.OriginalGeometryConvention} expected={expected} actual={actual}");
        }

        private static void Check(string label, bool condition, string detail)
        {
            assertions++;
            if (!condition)
            {
                failures++;
                firstFailure ??= label;
            }

            Write(new { kind = "assertion", label, result = condition ? "PASS" : "FAIL", detail });
        }

        private static string Number(double value)
        {
            return value.ToString("R", CultureInfo.InvariantCulture);
        }

        private static void Write(object value)
        {
            report!.WriteLine(JsonSerializer.Serialize(value));
            report.Flush();
        }

        private static string HashFile(string path)
        {
            return Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path))).ToLowerInvariant();
        }

        private static string ReadRequiredHash(string name)
        {
            string? value = Environment.GetEnvironmentVariable(name);
            if (value == null || value.Length != 64 || !value.All(ch => ch is (>= '0' and <= '9') or (>= 'a' and <= 'f')))
            {
                throw new InvalidDataException(name + " missing or invalid");
            }

            return value;
        }
    }
}

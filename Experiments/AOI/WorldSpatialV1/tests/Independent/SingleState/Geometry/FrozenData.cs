using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace WorldSpatial.V1.Tests.SingleState.Geometry
{
    /// <summary>只读、校验并原样导出两份冻结数据。真盒只用输入坐标和局部单位朝向盒计算。</summary>
    internal sealed class FrozenData
    {
        private const string InputsSha = "9b0f0fa2da291cfde19635e181ee57d7f263bded9221bdfe2ee3ed07eece361f";
        private const string ExpectedSha = "830b6c9fe53bddc6db598e95deee1d1f7a7a1448051fd8bc8da9cf804e286123";

        /// <summary>一条独立轨迹的完整可变量。固定的 Y=0、盒高深 1、恒等朝向和视域 V=U 由驱动设置。</summary>
        internal sealed record Track(string Id, string Route, bool Mixed, long EntityId, double CellWidth,
            double Margin, long TicksPerSecond, long PredictionLimitTicks, long VisibleTicks, long PreloadTicks,
            long ExternalTicks, bool PredictionEnabled, double PositionZ, double LocalX, double BoxWidth,
            double ViewLeft, double ViewMinZ, double ViewRight, double ViewMaxZ, double PrecisionMinY,
            double PrecisionMaxY, long PrecisionVersion, Frame[] Frames);

        /// <summary>按原顺序排好的单拍命令。没有相应命令的参数留空，静默拍不补写坐标。</summary>
        internal sealed record Frame(long Tick, string Operations, double? PositionX, double? VelocityX,
            long? Until, long? Revision);

        /// <summary>产品执行前冻结的业务真值，票据修订与每次新世界的首签对应。</summary>
        internal sealed record Answer(string Id, long Tick, double X, double[] Bounds, int[] RequiredCells,
            int VersionDelta, int PoseDelta, int ProcessedDueDelta, bool HasPlan, long? TicketDue,
            long? AppointmentRevision, long? IssuedTick, int ObserverCount, int Visible, int Preload,
            int NetOldEnter, int NetNewEnter, string Precision);

        /// <summary>保留二进制双精度全部位，尤其是贴线样本、偏心和相邻可表示数。</summary>
        private sealed class DoubleBits : JsonConverter<double>
        {
            public override double Read(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options)
            {
                string hex = reader.GetString();
                if (hex == null || hex.Length != 18 || !hex.StartsWith("0x", StringComparison.Ordinal))
                {
                    throw new JsonException("Expected 0x and sixteen hexadecimal digits.");
                }
                return BitConverter.UInt64BitsToDouble(ulong.Parse(hex.AsSpan(2), NumberStyles.HexNumber,
                    CultureInfo.InvariantCulture));
            }

            public override void Write(Utf8JsonWriter writer, double value, JsonSerializerOptions options)
            {
                writer.WriteStringValue($"0x{BitConverter.DoubleToUInt64Bits(value):X16}");
            }
        }

        internal static JsonSerializerOptions Json { get; } = new()
        {
            Converters =
            {
                new DoubleBits(),
                new JsonStringEnumConverter()
            },
            UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow
        };

        internal Track[] Tracks { get; }
        internal IReadOnlyDictionary<(string Id, long Tick), Answer> Answers { get; }

        /// <summary>在任何世界构造前核 SHA 和逐拍独立真值。数据不符即拒绝所有运行模式。</summary>
        internal FrozenData(string directory)
        {
            Tracks = Materialize<Track>(directory, "inputs.jsonl", InputsSha);
            Answers = Materialize<Answer>(directory, "expected.jsonl", ExpectedSha)
                .ToDictionary(item => (item.Id, item.Tick));
            if (Tracks.Length != 16 || Answers.Count != 60)
            {
                throw new InvalidDataException("Incomplete G05–G07 corpus.");
            }
            foreach (Track track in Tracks)
            {
                double x = track.Frames[0].PositionX.Value;
                foreach (Frame frame in track.Frames)
                {
                    x = frame.PositionX ?? x;
                    Answer answer = Answers[(track.Id, frame.Tick)];
                    double center = x + track.LocalX;
                    double half = track.BoxWidth * 0.5;
                    double[] bounds =
                    {
                        center - half, -0.5, track.PositionZ - 0.5,
                        center + half, 0.5, track.PositionZ + 0.5
                    };
                    int first = (int)Math.Floor(bounds[0] / track.CellWidth);
                    int last = (int)Math.Floor(bounds[3] / track.CellWidth);
                    bool intersects = bounds[3] >= track.ViewLeft && bounds[0] <= track.ViewRight
                        && bounds[4] >= track.PrecisionMinY && bounds[1] <= track.PrecisionMaxY
                        && bounds[5] >= track.ViewMinZ && bounds[2] <= track.ViewMaxZ;
                    if (x != answer.X || !bounds.SequenceEqual(answer.Bounds)
                        || !Enumerable.Range(first, last - first + 1).SequenceEqual(answer.RequiredCells)
                        || intersects != (answer.Visible == 1) || intersects != (frame.Tick >= 367)
                        || (intersects && bounds[3] != (track.LocalX == 0 ? 8 : 8.0625)))
                    {
                        throw new InvalidDataException($"{track.Id} T{frame.Tick} independent closed-box check");
                    }
                }
            }
        }

        private static T[] Materialize<T>(string directory, string name, string sha)
        {
            using Stream stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(name)
                ?? throw new InvalidDataException(name);
            using var bytes = new MemoryStream();
            stream.CopyTo(bytes);
            byte[] data = bytes.ToArray();
            if (Convert.ToHexStringLower(SHA256.HashData(data)) != sha)
            {
                throw new InvalidDataException($"SHA256 mismatch for {name}");
            }
            File.WriteAllBytes(Path.Combine(directory, name), data);
            return Encoding.UTF8.GetString(data).Split('\n', StringSplitOptions.RemoveEmptyEntries)
                .Select(line => JsonSerializer.Deserialize<T>(line, Json)).ToArray();
        }
    }
}

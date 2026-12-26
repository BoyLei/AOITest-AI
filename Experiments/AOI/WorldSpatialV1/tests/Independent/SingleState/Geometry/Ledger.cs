using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using WorldSpatial.V1.Contracts;

namespace WorldSpatial.V1.Tests.SingleState.Geometry
{
    /// <summary>逐轨分别保存原始身份、跨臂逻辑映射、每个业务差异和原件复现结果。</summary>
    internal sealed class Ledger
    {
        private readonly string ownerJson;
        private readonly string logicalOwner;
        private long version;
        private long tick;
        private string phase;

        internal string Id { get; }
        internal WorldSession Owner { get; }
        internal List<string> Raw { get; } = new();
        internal List<string> Normalized { get; } = new();
        internal List<string> Failures { get; } = new();
        internal string Replay { get; set; }
        internal int CompleteFrames { get; set; }
        internal int DirectCalls { get; set; }
        internal bool Invalid { get; private set; }

        internal Ledger(string id, WorldSession owner, int index)
        {
            Id = id;
            Owner = owner;
            ownerJson = Encode(owner);
            logicalOwner = Encode(new WorldSession(index, 1));
        }

        internal void Begin(long now, string stage, long publishedVersion)
        {
            tick = now;
            phase = stage;
            version = publishedVersion;
        }

        /// <summary>规范轨只消除当前世界会话令牌差异。保留槽、代、票字段、原事件顺序和意外异世界身份。</summary>
        internal void Record(object value, bool comparable = true)
        {
            string raw = Encode(new { Id, Tick = tick, Phase = phase, Version = version, Value = value });
            Raw.Add(raw);
            if (comparable)
            {
                Normalized.Add(raw.Replace(ownerJson, logicalOwner, StringComparison.Ordinal));
            }
        }

        internal void Equal<T>(string rule, T expected, T actual)
        {
            if (!EqualityComparer<T>.Default.Equals(expected, actual))
            {
                Failures.Add(Encode(new
                {
                    Id, Tick = tick, Phase = phase, Version = version, Rule = rule, Expected = expected, Actual = actual
                }));
            }
        }

        internal void Exception(Exception error)
        {
            Invalid = true;
            string line = Encode(new
            {
                Id, Tick = tick, Phase = phase, Version = version, ExceptionType = error.GetType().FullName,
                Exception = error.ToString()
            });
            Raw.Add(line);
            Failures.Add(line);
        }

        internal static string Encode(object value)
        {
            return JsonSerializer.Serialize(value, FrozenData.Json);
        }

        internal object Summary()
        {
            return new
            {
                Id, Owner, CompleteFrames, DirectCalls, Replay,
                Result = Invalid ? "INVALID" : Failures.Count == 0 ? "PASS" : "FAIL",
                Differences = Failures.Count, First = Failures.FirstOrDefault()
            };
        }
    }
}

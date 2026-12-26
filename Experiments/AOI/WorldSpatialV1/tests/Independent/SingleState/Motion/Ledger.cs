using System;
using System.IO;
using System.Runtime.CompilerServices;
using System.Text;

namespace WorldSpatial.V1.Tests.Independent.SingleState.Motion
{
    /// <summary>保留原始逐项读回、相位与首差。归一文件只替换已保存的本地会话，保留槽、代和事件顺序。</summary>
    internal sealed class Ledger : IDisposable
    {
        private readonly StreamWriter raw;
        private readonly StreamWriter normalized;
        private readonly StreamWriter failures;
        private string localOwner = string.Empty;
        private string id = string.Empty;
        private int ordinal;
        private int failed;
        private int first;
        private int controls;
        private long tick;
        private string phase = "setup";

        internal Ledger(string directory)
        {
            raw = Open(directory, "actual.jsonl");
            normalized = Open(directory, "normalized.jsonl");
            failures = Open(directory, "failures.jsonl");
        }

        internal void Start(string caseId, long startTick, object owner)
        {
            id = caseId;
            localOwner = Program.Json(owner);
            ordinal = 0;
            first = 0;
            At(startTick, "setup");
            Observe("Owner", owner);
        }

        internal void At(long at, string stage)
        {
            tick = at;
            phase = stage;
        }

        internal void Observe(string field, object? value)
        {
            Write(field, value, null, true);
        }

        /// <summary>比较规范字段，数组按给定顺序逐项比对，不用摘要代替真值。</summary>
        internal bool Check(string field, object? expected, object? actual)
        {
            bool ok = Equal(expected, actual);
            Write(field, actual, expected, ok);
            return ok;
        }

        /// <summary>在隔离结果副本上施加单一错误，同一个比较器必须先接受实值再拒绝破坏值。</summary>
        internal void Control(string field, object? expected, object? actual, object? mutant)
        {
            bool baseline = Equal(expected, actual);
            bool rejected = !Equal(expected, mutant);
            controls++;
            Write("negative." + field, new { baseline, rejected, actual, mutant }, expected, baseline && rejected);
        }

        internal void Error(Exception ex)
        {
            Write("exception", new
            {
                Type = ex.GetType().FullName,
                Object = RuntimeHelpers.GetHashCode(ex),
                ex.Message,
                Stack = ex.ToString()
            }, "No exception", false);
        }

        private static bool Equal(object? left, object? right) => Program.Json(left) == Program.Json(right);

        private void Write(string field, object? actual, object? expected, bool ok)
        {
            ordinal++;
            string line = Program.Json(new { id, tick, phase, ordinal, field, actual, ok });
            raw.WriteLine(line);
            if (phase != "submit")
            {
                string common = Program.Json(new { id, tick, phase, field, actual, ok });
                normalized.WriteLine(common.Replace(localOwner, "\"local-session\"", StringComparison.Ordinal));
            }
            if (!ok)
            {
                if (first == 0)
                {
                    first = ordinal;
                }
                failed++;
                failures.WriteLine(Program.Json(new { id, tick, phase, ordinal, first, field, expected, actual }));
            }
        }

        private static StreamWriter Open(string directory, string name)
        {
            return new StreamWriter(new FileStream(Path.Combine(directory, name), FileMode.CreateNew, FileAccess.Write),
                new UTF8Encoding(false))
            {
                NewLine = "\n"
            };
        }

        internal int Complete(string directory)
        {
            Dispose();
            string summary = Program.Json(new
            {
                Failed = failed,
                NegativeControls = controls,
                Actual = Program.Hash(Path.Combine(directory, "actual.jsonl")),
                Normalized = Program.Hash(Path.Combine(directory, "normalized.jsonl")),
                Failures = Program.Hash(Path.Combine(directory, "failures.jsonl"))
            });
            using StreamWriter result = Open(directory, "result.json");
            result.WriteLine(summary);
            Console.WriteLine(summary);
            return failed == 0 ? 0 : 1;
        }

        public void Dispose()
        {
            raw.Dispose();
            normalized.Dispose();
            failures.Dispose();
        }
    }
}

using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace WorldSpatial.V1.Independent.A20
{
    /// <summary>记录独立验收断言与脱敏证据，不以异常中断后续用例，保留首个关键错误。</summary>
    internal sealed class CheckLog
    {
        private readonly List<string> traceLines = new List<string>();

        public int PassedCount { get; private set; }

        public int FailedCount { get; private set; }

        public string FirstError { get; private set; } = string.Empty;

        public void Assert(bool condition, string caseId, string checkId, string detail)
        {
            string status = condition ? "PASS" : "FAIL";
            if (condition)
            {
                PassedCount++;
            }
            else
            {
                FailedCount++;
                if (FirstError.Length == 0)
                {
                    FirstError = caseId + "/" + checkId + ": " + detail;
                }
            }

            string line = "{\"case\":\"" + Escape(caseId) + "\",\"check\":\"" + Escape(checkId) +
                "\",\"status\":\"" + status + "\",\"detail\":\"" + Escape(detail) + "\"}";
            traceLines.Add(line);
            if (!condition)
            {
                Console.WriteLine("FAIL " + caseId + "/" + checkId + " " + detail);
            }
        }

        public void AssertThrows<TException>(Action action, string caseId, string checkId)
            where TException : Exception
        {
            bool caught = false;
            string observed = "no exception";
            try
            {
                action();
            }
            catch (TException exception)
            {
                caught = true;
                observed = exception.GetType().Name;
            }
            catch (Exception exception)
            {
                observed = "unexpected " + exception.GetType().Name;
            }

            Assert(caught, caseId, checkId, "expected=" + typeof(TException).Name + ";actual=" + observed);
        }

        public void Note(string caseId, string metric, string detail)
        {
            traceLines.Add("{\"case\":\"" + Escape(caseId) + "\",\"metric\":\"" + Escape(metric) +
                "\",\"detail\":\"" + Escape(detail) + "\"}");
        }

        public void ExpectSequence(ReadOnlySpan<int> actual, int[] expected, string caseId, string checkId)
        {
            if (actual.Length != expected.Length)
            {
                Assert(false, caseId, checkId, "length expected=" + expected.Length + ";actual=" + actual.Length);
                return;
            }

            for (int i = 0; i < expected.Length; i++)
            {
                if (actual[i] != expected[i])
                {
                    Assert(false, caseId, checkId, "index=" + i + " expected=" + expected[i] + ";actual=" + actual[i]);
                    return;
                }
            }

            Assert(true, caseId, checkId, "length=" + expected.Length + ";values match independent oracle");
        }

        public void ExpectSequence(ReadOnlySpan<string> actual, string[] expected, string caseId, string checkId)
        {
            if (actual.Length != expected.Length)
            {
                Assert(false, caseId, checkId, "length expected=" + expected.Length + ";actual=" + actual.Length);
                return;
            }

            for (int i = 0; i < expected.Length; i++)
            {
                if (!string.Equals(actual[i], expected[i], StringComparison.Ordinal))
                {
                    Assert(false, caseId, checkId, "index=" + i + " expected=" + expected[i] + ";actual=" + actual[i]);
                    return;
                }
            }

            Assert(true, caseId, checkId, "length=" + expected.Length + ";values match independent oracle");
        }

        public void WriteEvidence(string evidenceDirectory, string receiptJson)
        {
            Directory.CreateDirectory(evidenceDirectory);
            string tracePath = Path.Combine(evidenceDirectory, "trace.jsonl");
            string receiptPath = Path.Combine(evidenceDirectory, "receipt.json");
            var encoding = new UTF8Encoding(false);
            File.WriteAllText(tracePath, string.Join("\n", traceLines) + "\n", encoding);
            File.WriteAllText(receiptPath, receiptJson, encoding);
        }

        private static string Escape(string value)
        {
            return value.Replace("\\", "\\\\").Replace("\"", "\\\"").Replace("\r", "\\r").Replace("\n", "\\n");
        }
    }
}

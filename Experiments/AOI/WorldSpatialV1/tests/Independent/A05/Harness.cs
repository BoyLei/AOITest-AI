using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace WorldSpatial.V1.Independent.A05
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

            traceLines.Add("{\"case\":\"" + Escape(caseId) + "\",\"check\":\"" + Escape(checkId) +
                "\",\"status\":\"" + status + "\",\"detail\":\"" + Escape(detail) + "\"}");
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

        public void WriteEvidence(string evidenceDirectory, string receiptJson)
        {
            Directory.CreateDirectory(evidenceDirectory);
            var encoding = new UTF8Encoding(false);
            File.WriteAllText(Path.Combine(evidenceDirectory, "trace.jsonl"),
                string.Join("\n", traceLines) + "\n", encoding);
            File.WriteAllText(Path.Combine(evidenceDirectory, "receipt.json"), receiptJson, encoding);
        }

        private static string Escape(string value)
        {
            return value.Replace("\\", "\\\\").Replace("\"", "\\\"").Replace("\r", "\\r").Replace("\n", "\\n");
        }
    }
}

// The only substituted upstream dependency is Unity's error reporter. All timing,
// slot movement, sorting, cancellation, cached linked-list nodes and bit math are upstream.
namespace FH { internal static class Log { public static void Assert(bool ok, string message = null, params object[] args) { if (!ok) throw new System.InvalidOperationException("upstream assertion: "+message); } } }

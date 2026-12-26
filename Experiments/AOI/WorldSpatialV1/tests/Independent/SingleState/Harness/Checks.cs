using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using WorldSpatial.V1.Contracts;
using WorldSpatial.V1.Deadline;
using WorldSpatial.V1.Integration.Deadline;
using WorldSpatial.V1.Integration.PublicFacade;
using WorldSpatial.V1.Membership.LayerRouter;
using WorldSpatial.V1.MovementInput;
using WorldSpatial.V1.Ports;
using WorldSpatial.V1.Publication;
using WorldSpatial.V1.StaticIndex;

namespace Independent.SingleState
{
    /// <summary>逐个独立世界核对公开受理、生命周期、真实通知与故障停用，保留首差和实际观测。</summary>
    internal static partial class Checks
    {
        private static readonly ShapeConfig Unit = new(ShapeKind.Box, default, new Position(1, 1, 1), 0, 0);
        private static readonly ViewSpec View = new(new ViewRect(0, 0, 7.999, 7.999), new ViewRect(8, 0, 15.999, 7.999));
        private static readonly MotionPlan Plan = new(new Position(.125, 0, 0), 1000, 1, MotionTrust.GuaranteedLinear);
        private static readonly Position[] Seed = { X(2), X(7.25), new Position(-8, 0, -8) };
        private static readonly List<object> Facts = new();
        private static readonly HashSet<string> Names = new();
        private static string arm;
        private static string group;
        private static string directory;
        private static StreamWriter ledger;
        private static bool direct;
        private static bool single;
        private static long nextSession;
        private static readonly Dictionary<string, string> Frozen = new();
        private static string sourceHash;
        private static int failures;
        private static int executed;
        private const BindingFlags Members = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance;

        private static int Main(string[] args)
        {
            arm = args[0];
            group = args.Length == 3 ? args[2] : "";
            direct = arm == "C-direct";
            single = direct || arm == "C-legacy";
            nextSession = arm switch
            {
                "A" => 10000,
                "C-default" => 20000,
                "C-legacy" => 30000,
                "C-direct" => 40000,
                "inputs" => 50000,
                _ => throw new ArgumentException(arm)
            };
            nextSession += long.Parse(Environment.GetEnvironmentVariable("SINGLE_SESSION_BASE"));
#if SINGLE_PROBE
            nextSession += 100000;
#endif
            directory = Directory.CreateDirectory(args[1]).FullName;
            sourceHash = Environment.GetEnvironmentVariable("SINGLE_CHECK_SOURCE") ?? throw new InvalidOperationException("source lock required");
            if (arm != "inputs")
            {
                string locked = Environment.GetEnvironmentVariable("SINGLE_CHECK_CASES") ?? throw new InvalidOperationException("case lock required");
                foreach (string line in File.ReadLines(locked))
                {
                    using JsonDocument row = JsonDocument.Parse(line);
                    Frozen.Add(row.RootElement.GetProperty("id").GetString(), line);
                }
            }
            string name = arm == "inputs" ? "cases.jsonl" : "results.jsonl";
            using var output = new StreamWriter(File.Open(Path.Combine(directory, name), FileMode.CreateNew));
            ledger = output;
            RunApi();
            RunDispatch();
            RunFaults();
            if (group.Length == 0 && arm != "inputs" && (direct || arm == "A") && Frozen.Count != 0)
            {
                throw new InvalidDataException($"missing cases: {string.Join(",", Frozen.Keys)}");
            }
            Console.WriteLine($"{arm} selected={executed} failed={failures} source={sourceHash}");
            return failures > 0 || executed == 0 ? 1 : 0;
        }

        private static void Scenario(string id, string input, string expected, Action body,
            [System.Runtime.CompilerServices.CallerFilePath] string file = "",
            [System.Runtime.CompilerServices.CallerLineNumber] int line = 0)
        {
            if (!Names.Add(id))
            {
                throw new InvalidOperationException("duplicate case " + id);
            }
            if (group.Length != 0 && !id.StartsWith(group, StringComparison.Ordinal))
            {
                return;
            }
            executed++;
            string record = JsonSerializer.Serialize(new { id, input, expected, Seed, View, Unit, Plan, sourceHash,
                source = Path.GetFileName(file), line, body = body.Method.Name });
            if (arm == "inputs")
            {
                ledger.WriteLine(record);
                return;
            }
            if (!Frozen.Remove(id, out string specification) || record != specification)
            {
                throw new InvalidDataException("unfrozen test body or input " + id);
            }
            Facts.Clear();
            string error = null;
            try
            {
                body();
                if (Facts.OfType<CheckRecord>().Any(x => !x.Ok))
                {
                    throw new InvalidOperationException("a callback swallowed a failed assertion");
                }
            }
            catch (Exception exception)
            {
                failures++;
                error = exception.ToString();
                Console.WriteLine("FAIL " + id + " " + error.Split('\n')[0]);
            }
            finally
            {
                ResetInjections();
            }
            ledger.WriteLine(JsonSerializer.Serialize(new { id, arm, input, expected, error, actual = Facts, passed = error == null }));
            ledger.Flush();
        }

        /// <summary>所有断言离开业务回调后再查一次，防止断言异常被订阅者隔离。</summary>
        private sealed record CheckRecord(string Check, bool Ok, string Expected = null, string Actual = null);

        private static void Verify(bool ok, string check)
        {
            Facts.Add(new CheckRecord(check, ok));
            if (!ok)
            {
                throw new InvalidOperationException(check);
            }
        }

        private static void Equal<T>(T actual, T expected, string check)
        {
            bool ok = EqualityComparer<T>.Default.Equals(actual, expected);
            Facts.Add(new CheckRecord(check, ok, expected?.ToString(), actual?.ToString()));
            if (!ok)
            {
                throw new InvalidOperationException($"{check} expected {expected}, got {actual}");
            }
        }

        private static Exception Failure(Action action)
        {
            try
            {
                action();
            }
            catch (TargetInvocationException ex) when (ex.InnerException != null)
            {
                return ex.InnerException;
            }
            catch (Exception ex)
            {
                return ex;
            }
            return null;
        }

        private static void Throws<T>(Action action, string operation) where T : Exception
        {
            Equal(Failure(action)?.GetType(), typeof(T), operation);
        }

        private static object Field(object source, string name)
        {
            FieldInfo info = source.GetType().GetField(name, Members) ?? throw new MissingFieldException(name);
            return info.GetValue(source);
        }

        private static void Put(object source, string name, object value)
        {
            FieldInfo info = source.GetType().GetField(name, Members) ?? throw new MissingFieldException(name);
            info.SetValue(source, value);
        }

        private static object Host(PublicAoiWorld world) => Field(world, "host");
        private static MovementInputStore Store(PublicAoiWorld world) => (MovementInputStore)Field(Host(world), "movement");
        private static Position X(double x) => new(x, 0, 4);
        private static CellKey Cell(int x) => new(IndexLayer.Coarse, x, 0);

        private static PublicAoiWorld NewWorld(bool forceDefault = false)
        {
            WorldSession owner = new(7401, ++nextSession);
            Facts.Add(new { owner, single, direct, forceDefault });
#if CANDIDATE
            if (single && !forceDefault)
            {
                return PublicAoiWorld.CreateDirectPositionsWorld(owner, DeadlineProviderKind.FishMMO);
            }
#endif
            return new PublicAoiWorld(owner, DeadlineProviderKind.FishMMO);
        }

        private static PublicAoiWorld Ready(out EntityHandle[] handles)
        {
            PublicAoiWorld w = NewWorld();
            handles = Seed.Select((v, i) => w.Create(10 + i, v, Unit)).ToArray();
            Verify(handles.All(h => h != default), "create identities");
            Equal(w.Tick(0), TickStatus.Published, "initial tick");
            return w;
        }

        private static HostEntitySnapshot Read(PublicAoiWorld w, EntityHandle h)
        {
            Verify(w.TryGetPublishedEntity(h, out HostEntitySnapshot result), "TryGetPublishedEntity");
            bool hasTicket = w.TryGetAppointment(h, out var ticket);
            bool hasRoute = w.TryGetDynamicRoute(h, out var route);
            Facts.Add(new { w.NowTick, w.PublishedVersion, result, hasTicket, ticket, hasRoute, route });
            return result;
        }

        private static void Unchanged(PublicAoiWorld w, EntityHandle[] h, long tick, long version)
        {
            Equal(w.NowTick, tick, "clock");
            Equal(w.PublishedVersion, version, "world version");
            for (int i = 0; i < h.Length; i++)
            {
                HostEntitySnapshot s = Read(w, h[i]);
                Equal(new Position(s.X, s.Y, s.Z), Seed[i], "no prefix writes");
                Equal(s.PoseVersion, 1L, "initial pose");
            }
            Equal(w.Diagnostics.CallbackBatchCount, 0L, "no dispatch");
        }

        private static void Move(PublicAoiWorld w, long tick, EntityHandle[] handles, Position[] positions)
        {
#if CANDIDATE
            if (direct)
            {
                Result(w.AdvancePositions(tick, handles, positions), "Published");
                return;
            }
#endif
            for (int i = 0; i < handles.Length; i++)
            {
                Equal(w.SetPosition(handles[i], positions[i]), WriteStatus.Queued, "SetPosition");
            }
            Equal(w.Tick(tick), TickStatus.Published, "compat tick");
        }

#if CANDIDATE
        private static void Result(DirectPositionResult result, string status, int index = -1, WriteStatus? reason = null)
        {
            Facts.Add(new { result.Status, result.Index, result.Reason });
            Equal(result.Status.ToString(), status, "direct status");
            Equal(result.Index, index, "direct index");
            Equal(result.Reason, reason, "direct reason");
        }
#endif
    }
}

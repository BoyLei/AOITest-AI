using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Security.Cryptography;
using WorldSpatial.V1.Benchmarks.Cloud;
using WorldSpatial.V1.Contracts;
using static WorldSpatial.V1.Tests.SingleState.Fixture.Program;

namespace WorldSpatial.V1.Tests.SingleState.Fixture
{
    /// <summary>直接链接冻结生成器，按 T1.2 另验每拍视域和完整脚本文本。此阶段不构造产品世界。</summary>
    internal static class FrozenInputs
    {
        internal const int EntityCount = 17689;
        internal const int BirthCount = 64;
        internal const int SurvivorCount = EntityCount - BirthCount;
        internal const int Total = EntityCount + BirthCount;

        internal static void CheckSources()
        {
            CheckSource("BenchmarkFixture.cs", "d2b1aa41724c8a93e033e938638d9909caa874a23ba269830857e7f4b64da38b");
            CheckSource("A22Canon.cs", "3fb708ea35170e7853bbc2e6cebc70c9c98e25a9ed366012555476722ee88f1e");
        }

        private static void CheckSource(string name, string expected)
        {
            using Stream source = Assembly.GetExecutingAssembly().GetManifestResourceStream(name)
                ?? throw new FileNotFoundException(name);
            string actual = Convert.ToHexStringLower(SHA256.HashData(source));
            Require(actual == expected, $"{name} expected {expected}, actual {actual}");
        }

        internal static IEnumerable<BenchmarkFixture> Generate()
        {
            yield return Build("p01-move10-obs3-dense-dispersed",
                "2b46d51588707df63eace3e168491aef3fd24bd0435df0f1d76c76556284b56c",
                "f0c14748eb773756b1cf943cc7ca9958c72cb0d942548c7a39b67c3755806211");
            yield return Build("p01-move100-obs0-dense-simultaneous",
                "1f5db847a1cd139edc618430ca35fafd72c3bf2d9d6887eb65d97eb3c9d20cc1",
                "44ff3bc2508626d8d7def8a960526817ab4dbef09f3225e058c2f3df5d56127b");
            yield return Build("p01-move100-obs3-dense-dispersed",
                "ec47404f37f73bee1df8f06d5b85d14c33ef06fa5dec88e56b9f4efcf8f9681d",
                "ea330469b3525011ab541608d45e386741a69bcb760a14f2fa580625911a56f6");
        }

        private static BenchmarkFixture Build(string scenario, string expectedFixture, string expectedScript)
        {
            BenchmarkFixtureSpec spec = BenchmarkFixtureCatalog.Get(scenario);
            Require(spec.Seed == 20261224 && spec.EntityCount == EntityCount && spec.DeathBirthCount == BirthCount
                && spec.Density == ViewDensity.Dense, $"Unexpected spec {spec.CanonicalText()}");
            BenchmarkFixture fixture = BenchmarkFixture.Build(spec);
            Require(fixture.FixtureHash == expectedFixture && fixture.ScriptSha256 == expectedScript
                && fixture.Side == 133 && fixture.Frames.Length == 11
                && fixture.InitialViews.Length == spec.ObserverCount && fixture.UpdatedViews.Length == spec.ObserverCount,
                $"{scenario} expected {expectedFixture}/{expectedScript}, actual {fixture.FixtureHash}/{fixture.ScriptSha256}");
            return fixture;
        }

        /// <summary>脚本 SHA 未覆盖视域。此处直接取已审格端点，不调用源生成器的视域公式。</summary>
        internal static ViewSpec View(int observer, long tick)
        {
            return (observer, tick >= 100) switch
            {
                (0, false) => new ViewSpec(Rect(0, 0, 65, 65), Rect(0, 0, 73, 73)),
                (1, false) => new ViewSpec(Rect(67, 67, 132, 132), Rect(59, 59, 132, 132)),
                (2, false) => new ViewSpec(Rect(67, 0, 132, 65), Rect(59, 0, 132, 73)),
                (0, true) => new ViewSpec(Rect(8, 8, 73, 73), Rect(0, 0, 81, 81)),
                (1, true) => new ViewSpec(Rect(59, 59, 124, 124), Rect(51, 51, 132, 132)),
                (2, true) => new ViewSpec(Rect(59, 8, 124, 73), Rect(51, 0, 132, 81)),
                _ => throw new ArgumentOutOfRangeException(nameof(observer))
            };
        }

        private static ViewRect Rect(int left, int top, int right, int bottom)
        {
            return new ViewRect(left * 8, top * 8, (right + 1) * 8 - 8e-6, (bottom + 1) * 8 - 8e-6);
        }

        private static string Bits(ViewRect rect)
        {
            return $"{BitConverter.DoubleToInt64Bits(rect.MinX):x16},{BitConverter.DoubleToInt64Bits(rect.MinZ):x16}," +
                $"{BitConverter.DoubleToInt64Bits(rect.MaxX):x16},{BitConverter.DoubleToInt64Bits(rect.MaxZ):x16}";
        }

        internal static void WriteScriptAndViews(BenchmarkFixture fixture, string folder)
        {
            const string Script = "script.txt";
            using (StreamWriter script = Open(folder, Script))
            using (StreamWriter views = Open(folder, "views.tsv"))
            {
                script.WriteLine($"A22-Script-v1|{fixture.Spec.CanonicalText()}");
                views.WriteLine("tick\tobservers\tindex\tvisible\tpreload\tvisibleBits\tpreloadBits");
                foreach (BenchmarkFramePlan frame in fixture.Frames)
                {
                    long tick = frame.Tick;
                    script.WriteLine($"frame|{frame.FrameIndex}|{tick}|{frame.Segment}|{frame.ExpectedDue}|{frame.Operations.Length}");
                    foreach (BenchmarkScriptOp op in frame.Operations)
                    {
                        string details = op.Kind switch
                        {
                            ScriptOpKind.CreateEntity => $"|{op.EntityId}|{A22Canon.Pos(op.Position)}|{A22Canon.Shape(op.Shape)}",
                            ScriptOpKind.SetPosition => $"|{A22Canon.Pos(op.Position)}",
                            ScriptOpKind.SetMotion => $"|{A22Canon.Plan(op.Plan)}",
                            ScriptOpKind.RemoveEntity or ScriptOpKind.RegisterObserver or ScriptOpKind.UpdateObserver => "",
                            _ => throw new InvalidDataException($"Unknown operation {op.Kind}")
                        };
                        script.WriteLine($"op|{op.Kind}|{op.Index}{details}");
                    }
                    ViewSpec[] actual = tick < 100 ? fixture.InitialViews : fixture.UpdatedViews;
                    if (actual.Length == 0)
                    {
                        views.WriteLine($"{tick}\t0\t-\t-\t-\t-\t-");
                    }
                    for (int o = 0; o < actual.Length; o++)
                    {
                        ViewSpec view = actual[o];
                        ViewSpec expected = View(o, tick);
                        views.WriteLine($"{tick}\t{actual.Length}\t{o}\t{A22Canon.Rect(view.Visible)}\t{A22Canon.Rect(view.Preload)}\t{Bits(view.Visible)}\t{Bits(view.Preload)}");
                        Require(view == expected && Bits(view.Visible) == Bits(expected.Visible)
                            && Bits(view.Preload) == Bits(expected.Preload),
                            $"T{tick} observer {o} expected {expected}, actual {view}");
                    }
                }
            }

            string actualSha = Digest(Path.Combine(folder, Script));
            Require(actualSha == fixture.ScriptSha256, $"Script expected {fixture.ScriptSha256}, actual {actualSha}");
            Console.WriteLine($"{fixture.Spec.ScenarioId} script={actualSha} views={Digest(Path.Combine(folder, "views.tsv"))}");
        }
    }
}

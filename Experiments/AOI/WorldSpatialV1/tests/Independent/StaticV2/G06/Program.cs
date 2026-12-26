using System;
using WorldSpatial.V1.Contracts;
using WorldSpatial.V1.Deadline;
using WorldSpatial.V1.Integration.Deadline;
using WorldSpatial.V1.Integration.StaticIngress;
using WorldSpatial.V1.Ports;

namespace WorldSpatial.StaticV2.G06.Independent
{
    /// <summary>真实宿主受控工厂外部消费者，验证冻结配置与实际世界位置登记一致。</summary>
    internal static class Program
    {
        private static int assertions;

        private static int Main()
        {
            try
            {
                var owner8 = new WorldSession(711, 17);
                var owner16 = new WorldSession(711, 19);
                var options8 = new DeadlineHostOptions { CellWidth = 8, StartTick = 93, TicksPerSecond = 1000, SafetyMargin = 0.25 };
                var options16 = new DeadlineHostOptions { CellWidth = 16, StartTick = 185, TicksPerSecond = 2000, SafetyMargin = 0.375 };
                var context8 = StaticHostContext.Create(owner8, options8);
                var context16 = StaticHostContext.Create(owner16, options16);
                using var world8 = context8.World;
                using var world16 = context16.World;
                Check(!ReferenceEquals(world8, world16), "P-G06.WORLD_DISTINCT", "same WorldId different SessionId");
                Check(ReferenceEquals(world8, context8.World) && ReferenceEquals(world16, context16.World), "P-G06.WORLD_STABLE", "stable references");
                Check(context8.Owner == owner8 && world8.Owner == owner8, "P-G06.OWNER8", world8.Owner.ToString());
                Check(context16.Owner == owner16 && world16.Owner == owner16, "P-G06.OWNER16", world16.Owner.ToString());
                Check(context8.CellWidth == 8 && context16.CellWidth == 16, "P-G06.FROZEN_WIDTH", "8,16");
                Check(world8.ProviderKind == DeadlineProviderKind.FishMMO && world16.ProviderKind == DeadlineProviderKind.FishMMO, "P-G06.REAL_PROVIDER_KIND", "FishMMO");
                Check(world8.ProviderId == "fishmmo-timerwheel-1155a0dee2f9" && world16.ProviderId == world8.ProviderId, "P-G06.REAL_PROVIDER_ID", world8.ProviderId);
                Check(world8.NowTick == 93 && world16.NowTick == 185, "P-G06.START_TICK", "93,185");
                Check(world8.TicksPerSecond == 1000 && world16.TicksPerSecond == 2000, "P-G06.TICKS_PER_SECOND", "1000,2000");

                // 手算两个坐标的闭合安全盒 (半径.25+余量) 均不贴边，格索引只由真实构造宽决定。
                var shape = new ShapeConfig(ShapeKind.Sphere, default, default, 0.25, 0);
                var at1 = new Position(20, 0, -12);
                var at2 = new Position(-20, 0, 12);
                EntityHandle e81 = world8.Create(2201, at1, shape);
                EntityHandle e82 = world8.Create(2202, at2, shape);
                EntityHandle e161 = world16.Create(2201, at1, shape);
                EntityHandle e162 = world16.Create(2202, at2, shape);
                Check(e81 != default && e82 != default && e81.Owner == owner8 && e82.Owner == owner8, "P-G06.HANDLE_OWNER8", e81.Owner.ToString());
                Check(e161 != default && e162 != default && e161.Owner == owner16 && e162.Owner == owner16, "P-G06.HANDLE_OWNER16", e161.Owner.ToString());
                Check(!world8.TryGetPublishedEntity(e81, out _) && !world16.TryGetPublishedEntity(e161, out _), "P-G06.BEFORE_TICK", "not exposed");
                Check(world8.Tick(94) == TickStatus.Published && world16.Tick(186) == TickStatus.Published, "P-G06.REAL_TICK", "94,186");
                Check(world8.TryGetPublishedEntity(e81, out HostEntitySnapshot a81), "P-G06.ACTUAL8_1", "published");
                Check(world8.TryGetPublishedEntity(e82, out HostEntitySnapshot a82), "P-G06.ACTUAL8_2", "published");
                Check(world16.TryGetPublishedEntity(e161, out HostEntitySnapshot a161), "P-G06.ACTUAL16_1", "published");
                Check(world16.TryGetPublishedEntity(e162, out HostEntitySnapshot a162), "P-G06.ACTUAL16_2", "published");
                CheckCell(a81.RegisteredCells, new CellKey(IndexLayer.Coarse, 2, -2), "P-G06.ACTUAL_WIDTH8_1");
                CheckCell(a82.RegisteredCells, new CellKey(IndexLayer.Coarse, -3, 1), "P-G06.ACTUAL_WIDTH8_2");
                CheckCell(a161.RegisteredCells, new CellKey(IndexLayer.Coarse, 1, -1), "P-G06.ACTUAL_WIDTH16_1");
                CheckCell(a162.RegisteredCells, new CellKey(IndexLayer.Coarse, -2, 0), "P-G06.ACTUAL_WIDTH16_2");
                Check(!world8.TryGetPublishedEntity(e161, out _) && !world16.TryGetPublishedEntity(e81, out _), "N-G06.FOREIGN_SESSION_HANDLE", "no cross-session read");
                Check(context8.Owner == owner8 && context8.CellWidth == 8 && context16.Owner == owner16 && context16.CellWidth == 16, "P-G06.BINDING_AFTER_TICK", "immutable");

                Reject<ArgumentNullException>(() => StaticHostContext.Create(owner8, null!), "N-G06.NULL_OPTIONS", "hostOptions");
                Reject<ArgumentOutOfRangeException>(() => StaticHostContext.Create(owner8, new DeadlineHostOptions { CellWidth = 0 }), "N-G06.ZERO_WIDTH", "hostOptions");
                Reject<ArgumentOutOfRangeException>(() => StaticHostContext.Create(owner8, new DeadlineHostOptions { CellWidth = -1 }), "N-G06.NEG_WIDTH", "hostOptions");
                Reject<ArgumentOutOfRangeException>(() => StaticHostContext.Create(owner8, new DeadlineHostOptions { CellWidth = double.NaN }), "N-G06.NAN_WIDTH", "hostOptions");
                Reject<ArgumentOutOfRangeException>(() => StaticHostContext.Create(owner8, new DeadlineHostOptions { CellWidth = double.PositiveInfinity }), "N-G06.INF_WIDTH", "hostOptions");
                Reject<ArgumentOutOfRangeException>(() => StaticHostContext.Create(owner8, new DeadlineHostOptions { CellWidth = double.NegativeInfinity }), "N-G06.NEG_INF_WIDTH", "hostOptions");
                Reject<ArgumentOutOfRangeException>(() => StaticHostContext.Create(new WorldSession(0, 17), options8), "N-G06.WORLD_ZERO", null);
                Reject<ArgumentOutOfRangeException>(() => StaticHostContext.Create(new WorldSession(711, 0), options8), "N-G06.SESSION_ZERO", null);
                Reject<ArgumentOutOfRangeException>(() => StaticHostContext.Create(owner8, new DeadlineHostOptions { Capacity = 0 }), "N-G06.CAPACITY_ZERO", null);
                Console.WriteLine("G06 PASS assertions=" + assertions + " actualProvider=fishmmo-timerwheel-1155a0dee2f9");
                return assertions > 0 ? 0 : 2;
            }
            catch (Exception error)
            {
                Console.Error.WriteLine("G06 FAIL " + error.GetType().Name + " " + error.Message);
                return 1;
            }
        }

        private static void CheckCell(CellKey[] observed, CellKey expected, string label)
        {
            Check(observed.Length == 1 && observed[0] == expected, label, "expected=" + expected + " actual=" + string.Join(",", observed));
        }

        private static void Reject<T>(Action create, string label, string? parameter) where T : ArgumentException
        {
            try
            {
                create();
            }
            catch (T error)
            {
                Check(error.GetType() == typeof(T) && (parameter == null || parameter == error.ParamName), label, error.GetType().Name + " param=" + error.ParamName);
                return;
            }
            Check(false, label, "accepted invalid input");
        }

        private static void Check(bool condition, string label, string actual)
        {
            assertions++;
            if (!condition)
            {
                throw new InvalidOperationException(label + " " + actual);
            }
            Console.WriteLine("ASSERT " + label + " " + actual);
        }
    }
}

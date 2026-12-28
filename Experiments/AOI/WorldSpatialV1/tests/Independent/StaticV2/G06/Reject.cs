using WorldSpatial.V1.Contracts;
using WorldSpatial.V1.Integration.Deadline;
using WorldSpatial.V1.Integration.PublicFacade;
using WorldSpatial.V1.Integration.StaticIngress;

namespace WorldSpatial.StaticV2.G06.Independent
{
    /// <summary>公开消费者不能绑既有世界或篡改冻结字段；每次只开启一个非法编译操作。</summary>
    internal static class Reject
    {
        private static void Main()
        {
            var options = new DeadlineHostOptions { CellWidth = 8 };
            var owner = new WorldSession(71, 73);
            var context = StaticHostContext.Create(owner, options);
            using var world = context.World;
#if BAD_CTOR
            _ = new StaticHostContext(world, 16); // N-G06.COMPILE.ATTACH_EXISTING
#elif BAD_FACTORY
            _ = StaticHostContext.Create(world, 16); // N-G06.COMPILE.FAKE_FACTORY
#elif BAD_WORLD
            context.World = world; // N-G06.COMPILE.SET_WORLD
#elif BAD_OWNER
            context.Owner = new WorldSession(72, 73); // N-G06.COMPILE.SET_OWNER
#elif BAD_WIDTH
            context.CellWidth = 16; // N-G06.COMPILE.SET_WIDTH
#elif BAD_OPTIONS
            options.CellWidth = 16; // N-G06.COMPILE.SET_OPTIONS
#elif BAD_PRIVATE
            _ = new StaticHostContext(owner, options); // N-G06.COMPILE.PRIVATE_CTOR
#else
            PublicAoiWorld known = context.World;
            _ = known.Owner;
            _ = context.CellWidth;
            _ = context.Owner;
#endif
        }
    }
}

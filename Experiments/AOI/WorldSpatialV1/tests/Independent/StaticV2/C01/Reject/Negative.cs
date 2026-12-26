using System;
using WorldSpatial.V1.Contracts;
using WorldSpatial.V1.StaticIndex;

namespace WorldSpatial.StaticV2.Independent.C01.Reject;

/// <summary>每次只开启一个不应编译的跨身份操作，并在明确行验证真实编译器诊断。</summary>
internal static class Program
{
    public static void Main()
    {
        StaticKey key = new StaticKey(new WorldSession(1, 1), 0, 0, 1);
#if C01_IMPLICIT
        EntityHandle dynamicEntity = key; // N-C01.COMPILE.IMPLICIT
        _ = dynamicEntity;
#elif C01_EXPLICIT
        EntityHandle dynamicEntity = (EntityHandle)key; // N-C01.COMPILE.EXPLICIT
        _ = dynamicEntity;
#elif C01_REMOVE
        RejectRemove(null!, key);
#elif C01_QUERY
        RejectQuery(null!, key);
#else
        _ = key;
#endif
    }
#if C01_REMOVE
    private static void RejectRemove(IAoiWorld world, StaticKey key)
    {
        world.Remove(key); // N-C01.COMPILE.REMOVE
    }
#endif
#if C01_QUERY
    private static void RejectQuery(IAoiWorld world, StaticKey key)
    {
        world.GetState(default, key); // N-C01.COMPILE.QUERY
    }
#endif
}

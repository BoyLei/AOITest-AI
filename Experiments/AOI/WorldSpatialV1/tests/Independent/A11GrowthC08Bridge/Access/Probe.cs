using WorldSpatial.V1.Contracts;
using WorldSpatial.V1.Deadline.EntityDue;

namespace WorldSpatial.A11Growth.C08Bridge.Access;

/// <summary>以同一真实A12 DLL验证两种受信程序集和普通外部API编译边界。</summary>
public static class Probe
{
#if INTERNAL_CALL
    public static void Reserve(EntityDueBook book, int count)
    {
        book.ReserveForHost(count);
    }
#else
    public static DueUpdateResult Arm(EntityDueBook book, EntityHandle entity)
    {
        return book.Arm(entity, 1, book.NowTick + 10);
    }
#endif
}

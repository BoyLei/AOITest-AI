using System.Collections.Generic;
using FishMMO.Core;

namespace WorldSpatial.V1.Deadline.EntityDue;

internal interface IDeadlineWheel
{
    bool Schedule(int handle, uint dueTick);
    bool Cancel(int handle);
    int Advance(uint tick, List<int> fired);
    void EnsureCapacity(int capacity);
    bool IsScheduled(int handle);
    bool TryGetDue(int handle, out uint dueTick);
    void Clear(uint tick);
}

internal sealed class FishDeadlineWheel : IDeadlineWheel
{
    private readonly TimerWheel wheel;

    internal FishDeadlineWheel(int slots, int capacity, uint startTick)
        => wheel = new TimerWheel(slots, capacity, startTick);

    public bool Schedule(int handle, uint dueTick) => wheel.Schedule(handle, dueTick);
    public bool Cancel(int handle) => wheel.Cancel(handle);
    public int Advance(uint tick, List<int> fired) => wheel.Advance(tick, fired);
    public void EnsureCapacity(int capacity) => wheel.EnsureCapacity(capacity);
    public bool IsScheduled(int handle) => wheel.IsScheduled(handle);
    public bool TryGetDue(int handle, out uint dueTick) => wheel.TryGetDue(handle, out dueTick);
    public void Clear(uint tick) => wheel.Clear(tick);
}

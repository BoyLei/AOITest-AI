using System;
using System.Collections.Generic;
using FH;
internal sealed class FancyArm : IWheelArm {
    const long Limit = long.MaxValue / 2 - (1L << 24);
    readonly TimerWheelGroup<int> wheel;
    readonly int[] handles;
    readonly List<TimerWheelItem<int>> temp;
    long tick;
    public FancyArm(int capacity){
        handles=new int[capacity]; temp=new List<TimerWheelItem<int>>(capacity);
        wheel=TimerWheelGroup.Create<int>(0,1,new int[]{64,64,64,64});
    }
    public void Arm(int owner,long due){
        if (due <= tick || due>Limit || due-tick >= (1L << 23)) throw new ArgumentOutOfRangeException(nameof(due),"future-only; finite 4-level horizon");
        Cancel(owner);
        // Upstream finest slot uses strict < now, upper cascades use <= now.
        // Odd stored stamp and even wall-free sample leave no equality ambiguity.
        handles[owner]=wheel.AddTimer(2*due-1,owner);
        if (handles[owner]==0) throw new InvalidOperationException("zero is an invalid upstream handle; counter rollover not supported safely");
    }
    public bool Cancel(int owner){
        int h=handles[owner];
        if(h==0) return false;
        bool r=wheel.CancelTimer(h); if(!r) throw new InvalidOperationException("unexpected dead handle");
        handles[owner]=0;return true;
    }
    public void Advance(long now,List<int> fired){
        if(now<tick||now>Limit)throw new ArgumentOutOfRangeException(nameof(now));
        tick=now;temp.Clear();wheel.Tick(now*2,temp);
        for(int i=0;i<temp.Count;i++){var r=temp[i]; if(handles[r.UserData]!=r.Id)throw new InvalidOperationException("stale upstream item"); handles[r.UserData]=0; fired.Add(r.UserData);}
    }
}

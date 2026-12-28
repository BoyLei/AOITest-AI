using System;
using System.Collections.Generic;
internal interface IWheelArm { void Arm(int owner,long due); bool Cancel(int owner); void Advance(long now,List<int> fired); }
internal sealed class FishArm : IWheelArm {
 readonly FishMMO.Core.TimerWheel wheel;
 public FishArm(int n){wheel=new FishMMO.Core.TimerWheel(256,n,0);}
 public void Arm(int o,long d){if(!wheel.Schedule(o,(uint)d)) throw new Exception();}
 public bool Cancel(int o)=>wheel.Cancel(o);
 public void Advance(long t,List<int> f)=>wheel.Advance((uint)t,f);
}
internal sealed class MarkArm : IWheelArm {
 readonly TimerWheel.TimerWheel<int> w; readonly long[] handles;
 public MarkArm(int n){handles=new long[n];w=new TimerWheel.TimerWheel<int>(0,0,256,n);}
 public void Arm(int o,long d){if(handles[o]!=0)w.Cancel(handles[o]);handles[o]=w.Schedule(d,o);}
 public bool Cancel(int o){long h=handles[o];handles[o]=0;return h!=0 && w.Cancel(h);}
 struct Sink:TimerWheel.ITimerSink<int>{public List<int> F;public long[] H;public void OnExpired(long id,in int o){H[o]=0;F.Add(o);}}
 public void Advance(long t,List<int> f){var s=new Sink{F=f,H=handles};w.Poll(t,ref s);}
}
internal sealed class CelerityArm : IWheelArm {
 readonly Celerity.Collections.TimerWheel<int> w;readonly Celerity.Collections.TimerHandle[] h;
 public CelerityArm(int n){w=new Celerity.Collections.TimerWheel<int>(256,4,n);h=new Celerity.Collections.TimerHandle[n];}
 public void Arm(int o,long d){if(h[o]!=default)w.Cancel(h[o]);h[o]=w.ScheduleAt(d,o);}
 public bool Cancel(int o){var a=h[o];h[o]=default;return w.Cancel(a);}
 public void Advance(long t,List<int> f){int start=f.Count;w.Advance(t,f);for(int i=start;i<f.Count;i++)h[f[i]]=default;}
}
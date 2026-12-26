using System;
using UnityEngine;
// Owning presentation controller, not an extrapolation from subsequent trace rows.
// Executes one command per entity at each 200ms boundary; specified velocity remains binding until
// expiry/cancel, and only commands submitted on THAT frame can be consumed. No back-reference to oracle.
internal struct TestCommand
{
 public long Id,Start; public Bounds B0; public Vector3 V;
 public Bounds Eval(long frame)
 {
  if(frame<Start||frame>Start+12)throw new InvalidOperationException("out of validity");
  Bounds b=B0; b.center=B0.center+(V*((frame-Start)/60f));return b;
 }
 public TestCommand(long id,long start,Bounds b,Vector3 v){Id=id;Start=start;B0=b;V=v;}
}
internal sealed class CausalController
{
 readonly int seed; int nextFrame=0; public TestCommand[] Active; public readonly Bounds[] Actual;
 public CausalController(int n,int seed){this.seed=seed;Actual=new Bounds[n];Active=new TestCommand[n];int side=(int)Math.Ceiling(Math.Sqrt(n));
 for(int i=0;i<n;i++){float r=i%257==0?5f:.25f;Actual[i]=new Bounds(new Vector3((i%side)*1.5f+.75f,0,(i/side)*1.5f+.75f),new Vector3(2*r,1,2*r));}}
 static uint H(uint a){a^=a>>16;a*=0x7feb352du;a^=a>>15;a*=0x846ca68bu;return a^(a>>16);}
 public void Settle(int f)
 {if(f!=nextFrame++)throw new InvalidOperationException("noncausal clock");if(f==0)return;
  for(int i=0;i<Active.Length;i++)Actual[i]=Active[i].Eval(f);}
 public bool Submit(int frame,int i)
 {if(frame+1!=nextFrame)throw new InvalidOperationException("cannot read future input");if(frame%12!=0)return false;
  uint a=H(unchecked((uint)(i+911*seed+17)));int life=2+(int)(a%15);int window=frame/12;uint h=H(a+(uint)((window/life)*99877));
  float speed=.75f+(h%401)*.01f;int d=(int)((h>>19)%8);float vx=d==0||d==4||d==6?speed:d==1||d==5||d==7?-speed:0f;
  float vz=d==2||d==4||d==5?speed:d==3||d==6||d==7?-speed:0f;if(vx!=0&&vz!=0){vx*=.70710677f;vz*=.70710677f;}
  Active[i]=new TestCommand(window+1,frame,Actual[i],new Vector3(vx,0,vz));return true;}
}

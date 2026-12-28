using System.Diagnostics;
using System.Collections.Generic;
using System.Globalization;
class Program {
 static IWheelArm New(string a,int n)=>a switch {"fish"=>new FishArm(n),"mark"=>new MarkArm(n),"celerity"=>new CelerityArm(n),
#if FANCY
 "fancy"=>new FancyArm(n),
#endif
 _=>throw new ArgumentException(a)};
 static void Eq(bool b,string s){if(!b)throw new Exception(s);}
 static void Functional(string a) {
 const int n=208;var q=New(a,n);var f=new List<int>(n);List<int> order=new();int[] due=new int[n];int now=0;var rng=new Random(45877);int seen=0,ops=0;
 void Schedule(int i,int d){q.Arm(i,d);due[i]=d;ops++;}
 void Cancel(int i){Eq(q.Cancel(i)==(due[i]!=0),"cancel "+i);due[i]=0;ops++;}
 void Go(int t){now=t;f.Clear();q.Advance(t,f);order.Clear();for(int j=0;j<n;j++)if(due[j]!=0&&due[j]<=now){order.Add(j);due[j]=0;}f.Sort();Eq(f.SequenceEqual(order),"wrong due tick "+t);seen+=f.Count;ops++;}
 foreach(int d in new[]{1,12,255,256,257,511,512,513,2049,8200})Schedule(ops,d);
 for(int i=10;i<n;i++)Schedule(i,12);Cancel(10);Cancel(10);Schedule(11,1280);Schedule(12,13);
 foreach(var t in new[]{0,1,11,12,13,254,255,256,257,511,512,513,1279,1280,2048,2049,8200,8200})Go(t);
 for(int k=0;k<25000;k++){int i=rng.Next(n),r=rng.Next(10);if(r<5)Schedule(i,now+1+rng.Next(3600));else if(r<8)Cancel(i);else Go(now+rng.Next(85));}Go(now+4000);
 Console.WriteLine($"PASS {a} operations={ops} actual-expired={seen} seed=45877");
 }
 static void Bench(string a,int n,int seed,int profile){
 // Same fully materialized input for all arms, no synthetic knowledge in callbacks.
 int ticks=1024;int[] d=new int[n],d2=new int[n],expect=new int[n],got=new int[n];int expected=0;uint state=(uint)seed+1;
 for(int i=0;i<n;i++){state=unchecked(state*1664525u+1013904223u); d[i]=profile==0?12:1+(int)((state>>8)%ticks);d2[i]=profile==0?12:1+(int)((state>>5)%ticks); expect[i]=i%4==0?0:i%4==1?d2[i]:d[i];if(expect[i]!=0)expected++;}
 var f=new List<int>(n);var times=new double[ticks];var nonempty=new double[ticks];
 // warm per candidate JIT + actual result buffers up to same peak, even for tombstones.
 RunSmall(a);long mem=GC.GetAllocatedBytesForCurrentThread();var w=New(a,n);long ctor=GC.GetAllocatedBytesForCurrentThread()-mem;
 for(int i=0;i<n;i++)w.Arm(i,1);w.Advance(1,f);Eq(f.Count==n,"warm");f.Clear();const int start=1;
 long coldWarm=GC.GetAllocatedBytesForCurrentThread()-mem-ctor; GC.Collect();GC.WaitForPendingFinalizers();GC.Collect();int g0=GC.CollectionCount(0);long b0=GC.GetAllocatedBytesForCurrentThread(),tm=Stopwatch.GetTimestamp();
 for(int i=0;i<n;i++)w.Arm(i,start+d[i]);long ts=Stopwatch.GetTimestamp(),b1=GC.GetAllocatedBytesForCurrentThread();
 for(int i=0;i<n;i+=4){Eq(w.Cancel(i),"expected cancel");if(i+1<n)w.Arm(i+1,start+d2[i+1]);}long te=Stopwatch.GetTimestamp(),b2=GC.GetAllocatedBytesForCurrentThread();
 long dt=0;int hits=0,active=0;
 for(int t=1;t<=ticks;t++){f.Clear();long st=Stopwatch.GetTimestamp();w.Advance(t+start,f);long el=Stopwatch.GetTimestamp()-st;dt+=el;times[t-1]=el*1000d/Stopwatch.Frequency;if(f.Count>0)nonempty[active++]=times[t-1];
 foreach(int o in f){Eq((uint)o<(uint)n&&got[o]==0&&expect[o]==t,"due oracle");got[o]=t;} hits+=f.Count;}
 long b3=GC.GetAllocatedBytesForCurrentThread();Eq(hits==expected,"missing");for(int i=0;i<n;i++)Eq(got[i]==expect[i],"owner oracle");
 double max=times.Max(),sum=dt*1000d/Stopwatch.Frequency;Array.Sort(times);Array.Sort(nonempty,0,active);
 static double ms(long t)=>t*1000d/Stopwatch.Frequency;
 Console.WriteLine(string.Join(",",new object[]{a,n,seed,profile==0?"burst":"spread",hits,ms(ts-tm),ms(te-ts),sum,times[(int)Math.Ceiling(.95*ticks)-1],nonempty[(int)Math.Ceiling(.95*active)-1],max,ctor,b1-b0,b2-b1,b3-b2,GC.CollectionCount(0)-g0,coldWarm}.Select(x=>Convert.ToString(x,CultureInfo.InvariantCulture))));
 }
 static void RunSmall(string a){var q=New(a,256);var l=new List<int>(256);for(int i=0;i<256;i++)q.Arm(i,1+i%12);for(int i=0;i<256;i+=4){q.Cancel(i);q.Arm(i+1,10);}for(int i=1;i<=12;i++){l.Clear();q.Advance(i,l);} }
 static int Main(string[] args){CultureInfo.CurrentCulture=CultureInfo.InvariantCulture;try{if(args[0]=="test")Functional(args[1]);else if(args[0]=="bench")Bench(args[1],int.Parse(args[2]),int.Parse(args[3]),int.Parse(args[4]));else throw new ArgumentException();return 0;}catch(Exception e){Console.Error.WriteLine(e);return 1;}}
}
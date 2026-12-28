using System;
using System.Diagnostics;
using System.Linq;
using Q=AOITest.Research.Scheduling.LogicalDeadlineWheel;
class Timing {
 internal static void Run(int n,int seed,bool burst){
 uint st=(uint)seed+1;int[] t=new int[n],u=new int[n],exp=new int[n];int total=0;
 for(int i=0;i<n;i++){st=unchecked(st*1664525u+1013904223u);t[i]=burst?12:1+(int)((st>>8)%1024);u[i]=burst?12:1+(int)((st>>5)%1024);exp[i]=i%4==0?0:i%4==1?u[i]:t[i];if(exp[i]>0)total++;}
 var hs=new Q.Ticket[n];var b=new Q.DueItem[256];long alloc=GC.GetAllocatedBytesForCurrentThread();var q=new Q(n);long ctor=GC.GetAllocatedBytesForCurrentThread()-alloc;
 for(int i=0;i<n;i++)q.TrySchedule(i,1,1,out hs[i]);q.AdvanceTo(1);bool m;do{q.DrainDue(b,0,b.Length,out m);}while(m);
 long[] frames=new long[1024],active=new long[1024];int count=0,fired=0;long tickfreq=Stopwatch.Frequency;
 alloc=GC.GetAllocatedBytesForCurrentThread();long a=Stopwatch.GetTimestamp();
 for(int i=0;i<n;i++){if(!q.TrySchedule(i,1,1+t[i],out hs[i]))throw new Exception("set");}
 long c=Stopwatch.GetTimestamp();
 for(int i=0;i<n;i+=4){if(!q.TryCancel(hs[i]))throw new Exception("cancel");if(i+1<n&&!q.TryReschedule(hs[i+1],1+u[i+1],out hs[i+1]))throw new Exception("change");}
 long d=Stopwatch.GetTimestamp();
 for(int k=1;k<=1024;k++){long start=Stopwatch.GetTimestamp();q.AdvanceTo(1+k);long elapsed=Stopwatch.GetTimestamp()-start;int had=0;
 do{start=Stopwatch.GetTimestamp();int z=q.DrainDue(b,0,b.Length,out m);elapsed+=Stopwatch.GetTimestamp()-start;had+=z;for(int j=0;j<z;j++){int owner=b[j].Ticket.Slot;if(exp[owner]!=k)throw new Exception("oracle");exp[owner]=0;}}while(m);frames[k-1]=elapsed;fired+=had;if(had!=0)active[count++]=elapsed;}
 long hot=GC.GetAllocatedBytesForCurrentThread()-alloc;if(fired!=total||hot!=0)throw new Exception("fired/alloc "+fired+"/"+hot);
 long sum=frames.Sum();Array.Sort(active,0,count);Console.WriteLine(string.Join(",",new object[]{n,seed,burst?"burst":"spread",fired,(c-a)*1000d/tickfreq,(d-c)*1000d/tickfreq,sum*1000d/tickfreq,active[(int)Math.Ceiling(count*.95)-1]*1000d/tickfreq,ctor,hot}));}
}
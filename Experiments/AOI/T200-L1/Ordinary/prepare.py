"""Only isolated diagnostic sources; five mutually exclusive interventions, plus coarse read-only profile P."""
from pathlib import Path
import shutil,subprocess,os,difflib
d=Path(__file__).resolve().parent; base=d.parent/'results/build-candidate';src=base/'Prediction'
def patch(path,old,new):
 s=path.read_text();assert s.count(old)==1,(path,old);path.write_text(s.replace(old,new))
preamble='''using System.Diagnostics;
using System.IO;
using System;
internal static class LightProbe {
 static long[] sums = new long[7]; static int[] nums=new int[7];
 public static long Clock()=>Stopwatch.GetTimestamp();
 public static void Put(int k,long a,long b){sums[k]+=b-a;nums[k]++;}
 public static void Reset(){Array.Clear(sums);Array.Clear(nums);}
 public static void Emit(StreamWriter w,int frame){w.Write(frame);for(int j=0;j<sums.Length;j++){w.Write(","+sums[j]+","+nums[j]);}w.WriteLine();}
}
'''
env={**os.environ,'DOTNET_CLI_HOME':str(d/'cli-home'),'DOTNET_CLI_TELEMETRY_OPTOUT':'1','DOTNET_TieredCompilation':'0','DOTNET_EnableDiagnostics':'0','DOTNET_NOLOGO':'1'}
for name in ('C','E','Q','D','S','W','P'):
 root=d/('src-'+name);root.mkdir();shutil.copytree(src,root/'Prediction')
 for n in ('PerfMain.cs','GridStubs.cs','Runner.csproj','NuGet.Config'):shutil.copy(base/n,root/n)
 main=root/'PerfMain.cs';obs=root/'Prediction/AoiGridObserver.cs';pp=root/'Prediction/IncrementalLooseGridCandidate.Presentation.cs'
 if name=='E':
  patch(obs,'!view.center.Equals(exact.center) || !view.size.Equals(exact.size)','!SameComponents(view.center,exact.center) || !SameComponents(view.size,exact.size)')
  patch(obs,'        public void AdvanceBox(', '        private static bool SameComponents(Vector3 a,Vector3 b) => a.x.Equals(b.x) && a.y.Equals(b.y) && a.z.Equals(b.z);\n        public void AdvanceBox(')
 if name=='Q':patch(obs,'if (rectangle && index.TryClassify(frame, entity, view, out bool visible))','if (false && rectangle && index.TryClassify(frame, entity, view, out bool visible))') # force exact within same AdvanceBox 
 if name=='D':patch(main,'g.BeginObserverFrame(true,true)','g.BeginObserverFrame(true,false)') # existing documented fallback
 if name=='S':patch(main,'long v=plan[i].version;ref var h=ref (v==currentIds[i]?ref handles[i]:ref altHandles[i]);Must(v==currentIds[i]||v==oldIds[i],"bound ID");Must(g.QueuePresentationSample(in h,frame)','Must(g.QueuePresentationSample(in handles[i],frame)') # legal only in this fixture, product validation unchanged
 if name=='W':patch(pp,'e.Body.center = p.PendingBody.center;','e.Body = p.Pending();') # center-only sample retained; single publish store choice
 if name=='P':
  (root/'Prediction/LightProbe.cs').write_text(preamble)
  patch(main,'ulong input=Init;','using var phases=new StreamWriter(file+".phases");phases.WriteLine("tick,pre_ticks,pre_n,flushpresent_ticks,flushpresent_n,dirtytail_ticks,dirtytail_n,mark_ticks,mark_n,copy_ticks,copy_n,link_ticks,link_n,empty_ticks,empty_n");ulong input=Init;')
  patch(main,'int samples=0,commands=0;','LightProbe.Reset();int samples=0,commands=0;')
  patch(main,'if(frame>=W){long rss=','if(frame>=W){LightProbe.Emit(phases,frame);long rss=')
  grid=root/'Prediction/IncrementalLooseGridCandidate.cs'
  patch(grid,'            FlushBodyPending();','            long pa=LightProbe.Clock();FlushBodyPending();long pb=LightProbe.Clock();')
  patch(grid,'if(presentationPending!=0 || presentationDirty.Count!=0) FlushPresentation();','if(presentationPending!=0 || presentationDirty.Count!=0) FlushPresentation();long pc=LightProbe.Clock();LightProbe.Put(0,pa,pb);LightProbe.Put(1,pb,pc);')
  # Account only for dirty foreach + tail before final publication fence, full rest bounded by stage clocks.
  patch(grid,'TransactionPredictionReasons |= processedReasons | LastPredictionReasons;', 'LightProbe.Put(2,pc,LightProbe.Clock());TransactionPredictionReasons |= processedReasons | LastPredictionReasons;')
  patch(pp,'{g.RequireObserverWrite();return Live(g)?g.SamplePresentation(entry,f):g.RejectPresentation();}','{bool probe=entry!=null && ((entry.Slot+(int)f)%64==0); long a=probe?LightProbe.Clock():0;g.RequireObserverWrite();bool live=Live(g);if(probe)LightProbe.Put(5,a,LightProbe.Clock());return live?g.SamplePresentation(entry,f):g.RejectPresentation();}')
  patch(pp,'if (p.CenterOnly && SameVector','bool probe=((e.Slot+(int)p.Last)%64==0);long empty=0,st=0;if(probe){empty=LightProbe.Clock();st=LightProbe.Clock();LightProbe.Put(6,empty,st);st=LightProbe.Clock();}\n                if (p.CenterOnly && SameVector')
  patch(pp,'                e.Motion=new PredictionMotion','                if(probe)LightProbe.Put(4,st,LightProbe.Clock());\n                e.Motion=new PredictionMotion')
  patch(pp,'RecordBodyWrite(e);if(observerCaptureBodyDirty)observerJournal.MarkBodyDirty(ObserverKey(e));LastPredictionEvents++;','RecordBodyWrite(e);if(probe)st=LightProbe.Clock();if(observerCaptureBodyDirty)observerJournal.MarkBodyDirty(ObserverKey(e));if(probe)LightProbe.Put(3,st,LightProbe.Clock());LastPredictionEvents++;')
 diff=[]
 for p in sorted(root.rglob('*.cs')):
  orig=base/p.relative_to(root)
  if p.read_bytes()!=(orig.read_bytes()if orig.exists() else b''):diff+=list(difflib.unified_diff(orig.read_text().splitlines(True)if orig.exists() else [],p.read_text().splitlines(True),fromfile='frozen/'+str(p.relative_to(root)),tofile=name+'/'+str(p.relative_to(root))))
 (d/(name+'.diff')).write_text(''.join(diff))
 with (d/(name+'.build.log')).open('w')as f:subprocess.run(['dotnet','build','Runner.csproj','-c','Release','--configfile','NuGet.Config','-p:Candidate=true','-p:UseSharedCompilation=false','--disable-build-servers'],cwd=root,env=env,stdout=f,stderr=subprocess.STDOUT,check=True)

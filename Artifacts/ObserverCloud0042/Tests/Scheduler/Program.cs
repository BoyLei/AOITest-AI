// Cloud-only scheduler boundary test: the actual AoiDemo.ObserverHistory partial is compiled;
// Unity engine/other demo fields and SelectedAoi index are minimal test doubles.
// The real CameraBucketInterest and grid are independently tested by a separate oracle.
using System;
using System.Collections.Generic;
using System.Linq;
namespace UnityEngine
{
    public sealed class SerializeField : Attribute {}
    public sealed class TooltipAttribute : Attribute { public TooltipAttribute(string text){} }
    public static class Time { public static int frameCount; }
}
namespace AOITest
{
    internal sealed class AoiMembershipFrame {}
    internal sealed class AoiGridObserver {}
    internal sealed class EntityCatalog { public long Revision; }
    internal sealed class CameraBucketInterest { public int Ends;public void EndIncrementalEvaluation(){Ends++;} }
    internal sealed class SelectedAoi
    {
        public readonly List<string> Calls=new List<string>();
        public bool HasPendingEvents;
        public bool Open;
        public AoiGridObserver CreateObserverHistory(){ Calls.Add("create"); return new AoiGridObserver(); }
        public void BeginObserverHistory(bool captureBodyDirty){ if(Open) throw new Exception("double begin");Open=true;Calls.Add(captureBodyDirty?"begin-precise":"begin-coarse"); }
        public AoiMembershipFrame SealObserverHistory(){if(!Open||HasPendingEvents)throw new Exception("unflushed seal");Open=false;Calls.Add("seal");return new AoiMembershipFrame();}
        public void AbortObserverHistory(){Open=false;Calls.Add("abort");}
        public bool FlushEvents(){ if(!Open)throw new Exception("flush outside transaction"); bool pending=HasPendingEvents;HasPendingEvents=false;Calls.Add("flush");return pending; }
    }
    public sealed partial class AoiDemo
    {
        private bool preciseFrustum, dirty, committedEventChanges, CameraBucketMode=true;
        private long cameraInterestRevision=17, lastIndexedRevision;
        private int publishedFrame=2;
        private readonly EntityCatalog entities=new EntityCatalog();
        private readonly SelectedAoi aoi=new SelectedAoi();
        private readonly CameraBucketInterest cameraInterest=new CameraBucketInterest();
        private int evaluations;
        private void EvaluateCameraBucketsCore(AoiMembershipFrame frame){if(frame==null||aoi.Open)throw new Exception("unsealed evaluation");evaluations++;publishedFrame=-1;aoi.Calls.Add("evaluate");}
        public void Set(bool requested,bool precise,bool cameraMode=true){useObserverHistory=requested;preciseFrustum=precise;CameraBucketMode=cameraMode;}
        public void UpdateBegin()=>PrepareObserverHistory();
        public void LateCommit()=>CommitObserverHistory();
        public void Stop()=>StopObserverHistory();
        public void Disable()=>OnDisable();
        public int HistoryEnds=>cameraInterest.Ends;
        public void Queue(long revision){aoi.HasPendingEvents=true;entities.Revision=revision;}
        public void FlushNow()=>aoi.FlushEvents();
        public IReadOnlyList<string> Calls=>aoi.Calls;
        public int Evaluations=>evaluations;
        public bool Open=>observerHistoryOpen;
        public bool Aborted=>observerHistoryAborted;
        public bool Dirty=>dirty;
        public bool CommittedEvents=>committedEventChanges;
        public long LastRevision=>lastIndexedRevision;
        public long RevisionCache=>cameraInterestRevision;
        public int Published=>publishedFrame;
    }
    static class Program
    {
        static int n;
        static void Check(bool b,string message){if(!b)throw new Exception(message);n++;Console.WriteLine("PASS "+message);}
        static void Main()
        {
            var d=new AoiDemo();UnityEngine.Time.frameCount=1;
            d.Set(false,false);d.UpdateBegin();Check(d.Calls.Count==0&&!d.ObserverHistoryActive,"003 default: no observer calls");
            d.Set(true,false);d.UpdateBegin();d.UpdateBegin();Check(d.Calls.SequenceEqual(new[]{"create","begin-coarse"}),"004.2 single Begin, coarse skips global BodyDirty");
            d.Queue(1);d.FlushNow();d.Queue(2);d.LateCommit();d.LateCommit();
            Check(d.Calls.SequenceEqual(new[]{"create","begin-coarse","flush","flush","seal","evaluate"}),"two index flushes then one seal/evaluate, duplicate LateCommit ignored");
            Check(d.Evaluations==1&&!d.Open&&d.LastRevision==2&&d.CommittedEvents&&d.Published==-1,"last late event included and publication marked");
            UnityEngine.Time.frameCount=2;d.Set(true,true);d.UpdateBegin();d.LateCommit();
            Check(d.Calls.TakeLast(3).SequenceEqual(new[]{"begin-precise","seal","evaluate"})&&d.Evaluations==2,"precise captures BodyDirty; empty world frame still seals");
            UnityEngine.Time.frameCount=3;d.Set(false,true);d.UpdateBegin();
            Check(!d.ObserverHistoryActive&&!d.Open&&!d.Aborted&&d.Dirty&&d.RevisionCache==-1&&d.Calls.Last()=="abort","toggle back 003 invalidates camera cache without open abort");
            d.Set(true,true);d.UpdateBegin();d.Stop();
            Check(!d.ObserverHistoryActive&&!d.Open&&d.Aborted&&d.Calls.Last()=="abort"&&d.Evaluations==2,"world/strategy switch during open frame aborts without intermediate evaluation");
            UnityEngine.Time.frameCount=4;d.Set(true,false,false);d.UpdateBegin();Check(!d.ObserverHistoryActive,"non-camera/other algorithms do not open history");
            d.Set(true,false,true);d.UpdateBegin();d.LateCommit();Check(d.ObserverHistoryActive&&d.Evaluations==3&&d.Calls.TakeLast(4).SequenceEqual(new[]{"create","begin-coarse","seal","evaluate"}),"re-enter with new observer after abort");
            UnityEngine.Time.frameCount=5;d.UpdateBegin();d.Disable();
            Check(!d.ObserverHistoryActive&&!d.Open&&d.Aborted&&d.HistoryEnds==3&&d.Calls.Last()=="abort","OnDisable releases observer history and cancels unfinished transaction");
            Console.WriteLine("PASS "+n+" actual runtime scheduling-partial boundary assertions; no Unity editor execution");
        }
    }
}

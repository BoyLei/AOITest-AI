using System;
using AOITest;
using UnityEngine;
internal static class SessionFixSmoke
{
    static int checks;
    static Bounds B(float x)=>new Bounds(new Vector3(x,0,0),new Vector3(1,1,1));
    static Vector3 V(float x)=>new Vector3(x,0,0);
    static void C(bool ok,string msg){checks++;if(!ok)throw new Exception(msg);}
    static float Interpolate(float a,float b,float t)=>a+(b-a)*t;
    static void Actual(IncrementalLooseGridCandidate a,float x,bool predicted,long due,string label)
    {
        C(a.TryReadPrediction(0,1,out var real,out var fat,out long actualDue,out _,out bool actualPredicted),label+" read");
        C(real.center.Equals(B(x).center)&&real.size.Equals(B(x).size),label+" real body");
        C(real.min.x>=fat.min.x&&real.max.x<=fat.max.x&&real.min.y>=fat.min.y&&real.max.y<=fat.max.y&&real.min.z>=fat.min.z&&real.max.z<=fat.max.z,label+" contained");
        C(actualPredicted==predicted&&actualDue==due,label+" plan state");
    }
    static long Revision(IncrementalLooseGridCandidate a)
    {
        C(a.TryReadMotionFatRevision(0,1,out var rev),"read actual Fat revision");
        return rev;
    }
    static IncrementalLooseGridCandidate Seed()
    {
        var a=new IncrementalLooseGridCandidate();
        C(a.QueueUpsert(0,1,B(0)),"create"); a.FlushDirty();
        for(int sub=0;sub<3;sub++)
        {
            a.BeginObserverFrame();
            if(sub==0) C(a.RegisterMotionSegment(0,1,B(0),B(.05f),V(1),0,1),"seed segment");
            C(a.QueueCertifiedSample(0,1,1,sub,sub+1,(sub+1)/3f),"seed sample");
            a.FlushDirty();
            if(sub==0) C(a.RegisterTrustedClockAnchor(0,1,0,1,2),"seed anchor");
            a.SealObserverFrame();
            Actual(a,Interpolate(0,.05f,(sub+1)/3f),true,4,"seed");
            C(a.TotalFullPredictionCalculations==1,"ordinary Begin/actual seed samples no renewal");
        }
        return a;
    }
    static void NewSessionRebuild(bool abort)
    {
        var a=Seed();
        long rev=Revision(a), reindex=a.TotalSpatialReindexes, calculations=a.TotalFullPredictionCalculations;
        C(a.TryBindMotionSource(0,1,out var stale),"old handle");
        a.BeginObserverFrame();
        Actual(a,.05f,true,4,"normal Begin retains plan");
        if(abort) a.AbortObserverTracking();
        else
        {
            a.SealObserverFrame();
            a.StopObserverTracking();
        }
        Actual(a,.05f,false,long.MaxValue,abort?"Abort invalidates read":"Stop invalidates read");
        C(Revision(a)==rev&&a.TotalSpatialReindexes==reindex&&a.TotalFullPredictionCalculations==calculations,"session change no spatial or synthetic calculation");
        a.BeginObserverFrame();
        C(!a.QueueCertifiedSample(in stale,1,3,4,1f/3),"old handle rejected");
        C(a.RegisterMotionSegment(0,1,B(.05f),B(.1f),V(1),1,2),"new session real segment");
        Actual(a,.05f,false,long.MaxValue,"metadata alone no new plan");
        C(a.QueueCertifiedSample(0,1,2,3,4,1f/3),"new tick1 real sample");
        a.FlushDirty();
        Actual(a,Interpolate(.05f,.1f,1f/3),true,5,"new tick1 rebuild due5");
        C(a.TotalFullPredictionCalculations==calculations+1,"new session exact one full computation");
        C(Revision(a)==rev&&a.TotalSpatialReindexes==reindex,"same Fat reuse no reindex");
        C(a.RegisterTrustedClockAnchor(0,1,1,2,5),"new session trusted anchor");
        a.SealObserverFrame();
        a.BeginObserverFrame();
        Actual(a,Interpolate(.05f,.1f,1f/3),true,5,"new normal Begin");
        C(a.QueueCertifiedSample(0,1,2,4,5,2f/3),"new session second sample");
        a.FlushDirty(); a.SealObserverFrame();
        Actual(a,Interpolate(.05f,.1f,2f/3),true,5,"new session second published");
        C(a.TotalFullPredictionCalculations==calculations+1&&Revision(a)==rev&&a.TotalSpatialReindexes==reindex,"normal Begin retained new plan and Fat");
        Console.WriteLine("PASS "+(abort?"Abort":"Stop")+" old plan unreadable; tick1 actual rebuild due5; old handle rejected; same Fat revision, no extra reindex");
    }
    static void AcceptedBodyOnlyPending()
    {
        var a=Seed();
        long rev=Revision(a), reindex=a.TotalSpatialReindexes, calculations=a.TotalFullPredictionCalculations;
        long certified=a.TotalCertifiedSkips,writes=a.TotalActualBodyWrites,publishes=a.TotalPublishedFinalBodyCount;
        a.BeginObserverFrame();
        C(a.RegisterMotionSegment(0,1,B(.05f),B(.1f),V(1),1,2),"body-only segment");
        C(a.QueueCertifiedSample(0,1,2,3,4,1f/3),"body-only sample accepted");
        C(a.TotalCertifiedSkips==certified+1&&a.PendingCount>0,"body-only pending");
        C(a.TotalActualBodyWrites==writes,"queued not written");
        a.AbortObserverTracking();
        Actual(a,.05f,false,long.MaxValue,"aborted before pending publish");
        a.BeginObserverFrame();a.FlushDirty();a.SealObserverFrame();
        Actual(a,Interpolate(.05f,.1f,1f/3),false,long.MaxValue,"previously accepted body-only survives Abort, old plan not revived");
        C(a.PendingCount==0&&a.TotalActualBodyWrites==writes+1&&a.TotalPublishedFinalBodyCount==publishes+1,"pending real Body actually published once");
        C(Revision(a)==rev&&a.TotalSpatialReindexes==reindex&&a.TotalFullPredictionCalculations==calculations,"pending fast publish did not rebuild/reindex");
        a.BeginObserverFrame();
        C(a.RegisterMotionSegment(0,1,B(.1f),B(.15f),V(1),2,3),"next fresh authority");
        C(a.QueueCertifiedSample(0,1,3,6,7,1f/3),"next fresh real sample");
        a.FlushDirty();a.SealObserverFrame();
        Actual(a,Interpolate(.1f,.15f,1f/3),true,6,"next actual tick2 rebuild due6");
        C(a.TotalFullPredictionCalculations==calculations+1&&Revision(a)==rev&&a.TotalSpatialReindexes==reindex,"fresh tick rebuild inside same Fat");
        Console.WriteLine("PASS body-only previously accepted pending across Abort published once, no old plan leak; next fresh tick2 due6");
    }
    static void AcceptedSpatialPending()
    {
        var a=Seed();
        long rev=Revision(a),reindex=a.TotalSpatialReindexes,calculations=a.TotalFullPredictionCalculations;
        long writes=a.TotalActualBodyWrites,publishes=a.TotalPublishedFinalBodyCount;
        a.BeginObserverFrame();
        C(a.QueueMotionUpsert(0,1,B(.07f),V(1),1,4,PredictionInvalidation.None,3,2),"direct actual pending");
        C(a.PendingCount>0&&a.TotalActualBodyWrites==writes,"spatial pending");
        a.AbortObserverTracking();
        Actual(a,.05f,false,long.MaxValue,"abort before spatial publish");
        a.BeginObserverFrame();a.FlushDirty();a.SealObserverFrame();
        Actual(a,.07f,true,5,"accepted actual tick1 can build fresh plan after Abort");
        C(a.PendingCount==0&&a.TotalActualBodyWrites==writes+1&&a.TotalPublishedFinalBodyCount==publishes+1,"plain spatial accepted sample survives once");
        C(Revision(a)==rev&&a.TotalSpatialReindexes==reindex&&a.TotalFullPredictionCalculations==calculations+1,"spatial pending rebuild same Fat");
        Console.WriteLine("PASS spatial previously accepted actual pending across Abort published once with fresh due5, no reindex");
    }

    static int Main()
    {
        NewSessionRebuild(true);
        NewSessionRebuild(false);
        AcceptedBodyOnlyPending();
        AcceptedSpatialPending();
        Console.WriteLine($"PASS ALL {checks} SessionFix builder assertions, actual product source; NOT independent acceptance");
        return 0;
    }
}

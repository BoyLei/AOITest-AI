using System;
using System.Collections.Generic;
using AOITest;
using UnityEngine;

// Independent public-API negative control. Static method to be called by a frozen four-arm driver.
// Comparisons for the accepted fresh sample are component-wise bitwise exact at speed 3 units/s.
public static class SameVersionAfterStop {
    static void Require(bool b, string why) { if (!b) throw new Exception(why); }
    static void Same(float a, float b, string label) {
        Require(BitConverter.SingleToInt32Bits(a)==BitConverter.SingleToInt32Bits(b),label+":"+a+" vs "+b);
    }
    static void Inspect(IncrementalLooseGridCandidate w, Bounds expected) {
        Require(w.TryReadPrediction(11,1,out var box,out _,out _,out _,out _),"public existing body");
        Same(box.center.x,expected.center.x,"center x"); Same(box.center.y,expected.center.y,"center y");
        Same(box.center.z,expected.center.z,"center z"); Same(box.size.x,expected.size.x,"size x");
        Same(box.size.y,expected.size.y,"size y"); Same(box.size.z,expected.size.z,"size z");
    }
    public static void Run(Func<IncrementalLooseGridCandidate> make,int choose=-1) {
        // Exercise each collision independently: an erroneous cancel in path B cannot hide the bad sample from path A.
        for(int mode=0;mode<3;mode++) {
            if (choose>=0 && choose!=mode) continue; var grid=make();
            var body=new Bounds(new Vector3(4,1,4),new Vector3(.5f,1,.5f));
            var vel=new Vector3(3,0,0);
            grid.BeginObserverFrame(); Require(grid.QueueUpsert(11,1,body),"spawn"); grid.FlushDirty();
            Require(grid.TryCommitPresentationPlan(11,1,9,0,body,vel,24,out var old),"old handle");
            grid.SealObserverFrame(); grid.StopObserverTracking();
            grid.BeginObserverFrame(); Require(grid.QueueUpsert(11,1,body),"publish same identity"); grid.FlushDirty();
            Require(grid.TryCommitPresentationPlan(11,1,9,1,body,vel,25,out var fresh),"new session same version");
            if(mode==0) Require(!grid.QueuePresentationSample(old,2),"old sample accepted after new same-version plan");
            if(mode==1) Require(!grid.CancelPresentationPlan(old),"old cancel killed new same-version plan");
            Require(grid.QueuePresentationSample(fresh,2),"fresh must accept sample"); 
            if(mode==2) Require(!grid.CancelPresentationPlan(old),"stale cancel dropped fresh accepted pending sample");
            grid.FlushDirty(); grid.SealObserverFrame();
            var wanted=body; wanted.center=body.center+vel*(1f/60f);Inspect(grid,wanted);
            grid.BeginObserverFrame(); Require(grid.CancelPresentationPlan(fresh),"fresh cancel failed after stale call");
            Require(!grid.QueuePresentationSample(fresh,3),"fresh handle remained live after cancel");
            grid.FlushDirty();grid.SealObserverFrame();Inspect(grid,wanted);
        }
    }
}

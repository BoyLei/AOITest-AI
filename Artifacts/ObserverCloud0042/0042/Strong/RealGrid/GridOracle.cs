using System;
using System.Collections.Generic;
using System.Linq;
using AOITest;
using UnityEngine;

namespace IndependentGridAdapterTests
{
    /// <summary>以原始实体全扫和独立松散格量化验证真实空间索引适配器。</summary>
    internal static class GridOracle
    {
        /// <summary>保留独立模型的当前真实和松散体积及层。</summary>
        private sealed class ModelBody
        {
            public long Generation;
            public Bounds Body;
            public Bounds Fat;
            public int Layer;
        }

        private static int checks;
        private static int frames;
        private static int fallbackFrames;
        private static long bucketScans;
        private static long largeScans;
        private static long largeDirtyTests;
        private static long exactTests;
        private static void Require(bool valid, string message)
        {
            checks++;
            if (!valid)
            {
                throw new InvalidOperationException(message);
            }
        }

        private static Bounds Box(float x,float z,float size,float y=0)
        {
            return new Bounds(new Vector3(x,y,z),new Vector3(size,size,size));
        }

        private static long AxisCount(float min,float max,float a,float b, int width)
        {
            double start = Math.Max(Math.Floor((double)min / width), Math.Floor((double)a / width));
            double end = Math.Min(Math.Floor((double)max / width), Math.Floor((double)b / width));
            return (long)Math.Max(0, end - start + 1);
        }

        private static long RefCount(Bounds fat, Bounds volume, int width)
        {
            return AxisCount(fat.min.x,fat.max.x,volume.min.x,volume.max.x,width) * AxisCount(fat.min.z,fat.max.z,volume.min.z,volume.max.z,width);
        }

        private static bool Contains(Bounds a,Bounds b)
        {
            return a.min.x<=b.min.x && a.min.y<=b.min.y && a.min.z<=b.min.z && a.max.x>=b.max.x && a.max.y>=b.max.y && a.max.z>=b.max.z;
        }

        private static void Upsert(IncrementalLooseGridCandidate index, Dictionary<int,ModelBody> model,int slot,long generation,Bounds body)
        {
            Require(index.QueueUpsert(slot,generation,body), "valid upsert rejected");
            bool same = model.TryGetValue(slot,out var old) && old.Generation == generation;
            Bounds fat = body;
            fat.Expand(2);
            int oldLayer = same ? old.Layer : -1;
            long fine = RefCount(fat,fat,8);
            long coarse = RefCount(fat,fat,32);
            bool shrink = same && (body.size.x < old.Body.size.x || body.size.z < old.Body.size.z);
            bool demote = same && oldLayer>0 && shrink && (fine<=8 || oldLayer==2 && coarse<=32);
            if (same && Contains(old.Fat,body) && !demote)
            {
                old.Body = body;
                return;
            }

            int layer = fine <= (oldLayer>0 ? 8 : 16) ? 0 : coarse <= (oldLayer==2 ? 32 : 64) ? 1 : 2;
            model[slot]=new ModelBody { Generation=generation, Body=body,Fat=fat,Layer=layer };
        }

        private static void Compare(IncrementalLooseGridCandidate index,AoiGridObserver observer,AoiMembershipFrame frame,Dictionary<int,ModelBody> model, HashSet<ObserverEntityKey> known,Bounds inside,Bounds outer,bool hasView,bool precise,bool changed,string context)
        {
            int exactCallbacks=0;
            observer.Advance(frame,inside,outer,hasView,precise,changed,body =>
            {
                exactCallbacks++;
                // Independent managed Body test, not actual camera frustum.
                return body.Intersects(inside);
            });
            Require(exactCallbacks==observer.History.ExactTests,context+" exact callback count");
            if (!precise)
            {
                Require(exactCallbacks==0,context+" coarse exact");
            }

            var oldQueryIn=new List<int>();var oldQueryOut=new List<int>();
            if (hasView)
            {
                index.QueryBucketMembers(inside,oldQueryIn);
                index.QueryBucketMembers(outer,oldQueryOut);
            }

            var inSet=oldQueryIn.ToHashSet();var outSet=oldQueryOut.ToHashSet();
            Require(inSet.Count==oldQueryIn.Count && outSet.Count==oldQueryOut.Count,context+" legacy duplicate");
            foreach(var pair in model)
            {
                var item=pair.Value;
                Require(index.GetLayer(pair.Key)==item.Layer,context+" independent layer model");
                var key=new ObserverEntityKey(pair.Key,item.Generation);
                known.Add(key);
                int width=item.Layer==0 ? 8 : 32;
                int ic=hasView ? (int)RefCount(item.Fat,inside,width) : 0;
                int oc=hasView ? (int)RefCount(item.Fat,outer,width) : 0;
                if (item.Layer==2 || observer.UsedFallback)
                {
                    ic=ic>0 ? 1 : 0;
                    oc=oc>0 ? 1 : 0;
                }

                int zone=ic>0 ? 2 : oc>0 ? 1 : 0;
                Require(inSet.Contains(pair.Key)==(ic>0) && outSet.Contains(pair.Key)==(oc>0),context+" original query differs from oracle");
                Require(observer.History.GetZone(key)==zone && observer.History.InsideCount(key)==ic && observer.History.OuterCount(key)==oc,context+" adapter zone/ref differs");
                Require(observer.History.IsVisible(key)==(ic>0 && (!precise || item.Body.Intersects(inside))),context+" visibility mismatch");
            }

            foreach (var key in known)
            {
                if (!model.TryGetValue(key.Slot,out var item) || item.Generation!=key.Generation)
                {
                    Require(observer.History.GetZone(key)==0 && !observer.History.IsVisible(key),context+" stale generation");
                }
            }

            frames++;
            fallbackFrames+=observer.UsedFallback ? 1 : 0;
            bucketScans+=observer.History.BucketScans;
            largeScans+=observer.LargeScans;
            largeDirtyTests+=observer.LargeDirtyTests;
            exactTests+=observer.History.ExactTests;
        }

        private static void Run(int seed)
        {
            var random=new Random(seed);
            var index=new IncrementalLooseGridCandidate();
            var model=new Dictionary<int,ModelBody>();
            var known=new HashSet<ObserverEntityKey>();
            var generation=new long[128];
            var a=new AoiGridObserver(index);
            var b=new AoiGridObserver(index);
            Bounds view=Box(0,0,24), outer=Box(0,0,40), remote=Box(100,100,24), remoteOuter=Box(100,100,40);
            index.BeginObserverFrame();
            for(int slot=0;slot<128;slot++)
            {
                generation[slot]=1;
                Upsert(index,model,slot,1,Box(random.Next(-120,121),random.Next(-120,121),slot%9==0?350:slot%4==0?28:2));
            }

            index.FlushDirty();
            var first=index.SealObserverFrame();
            Compare(index,a,first,model,known,view,outer,true,true,true,"bootstrap");
            Compare(index,b,first,model,known,remote,remoteOuter,true,false,true,"remote bootstrap");
            bool priorHuge = false;
            for(int i=2;i<=200;i++)
            {
                index.BeginObserverFrame();
                bool idle=i%11==0;
                if (!idle)
                {
                    for(int op=0;op<6;op++)
                    {
                        int slot=random.Next(generation.Length);
                        if(model.TryGetValue(slot,out var old) && random.Next(4)==0)
                        {
                            Require(index.QueueRemove(slot,old.Generation),"death rejected");
                            model.Remove(slot);
                            index.FlushDirty();
                            Require(!index.QueueUpsert(slot,old.Generation,Box(0,0,2)),"old generation resurrected");
                            generation[slot]++;
                            Upsert(index,model,slot,generation[slot],Box(random.Next(-120,121),random.Next(-120,121),2));
                        }
                        else
                        {
                            float size=op%4==0 ? 350 : op%3==0 ? 28 : 2;
                            Upsert(index,model,slot,generation[slot],Box(random.Next(-120,121),random.Next(-120,121),size));
                        }

                        // Each intermediate Flush exercises event net aggregation rather than frame-only final input.
                        index.FlushDirty();
                    }
                }

                var frame=index.SealObserverFrame();
                bool changed=!idle && i%3==0;
                bool huge=!idle && i%19==0;
                if(changed)
                {
                    view=Box(random.Next(-80,81),random.Next(-80,81),24);
                    outer=Box(view.center.x,view.center.z,40);
                }

                bool precise=i%7!=0;
                if(idle)
                {
                    precise=true;
                }

                Compare(index,a,frame,model,known,huge?Box(0,0,100000):view,huge?Box(0,0,200000):outer,true,precise,changed||huge!=priorHuge,"A "+seed+"/"+i);
                priorHuge = huge;
                Compare(index,b,frame,model,known,remote,remoteOuter,i%17!=0,false,false,"B "+seed+"/"+i);
                if(idle && i%17!=0 && (i-1)%17!=0)
                {
                    Require(b.LargeScans==0 && b.LargeDirtyTests==0 && b.History.BucketScans==0 && b.History.ExactTests==0,"static observer performed scans");
                }

                bool rejected=false;
                try
                {
                    a.Advance(first,view,outer,true,true,false,body=>true);
                }
                catch(InvalidOperationException)
                {
                    rejected=true;
                }
                Require(rejected,"old published frame accepted");
            }

            index.StopObserverTracking();
            Require(index.QueueUpsert(1,generation[1],Box(0,0,2)),"legacy after stop rejected");
            index.FlushDirty();
            var baseline=new List<int>();
            index.Query(Box(0,0,4),baseline);
            Require(baseline.Contains(1),"legacy exact after stop failed");
        }

        private static void MultiFlush()
        {
            var index = new IncrementalLooseGridCandidate();
            var model = new Dictionary<int,ModelBody>();
            var known = new HashSet<ObserverEntityKey>();
            var observer = new AoiGridObserver(index);
            var secondObserver = new AoiGridObserver(index);
            var key = new ObserverEntityKey(10,1);
            Bounds view = Box(0,0,30), outer = Box(0,0,48);
            index.BeginObserverFrame();
            Upsert(index,model,10,1,Box(-9,0,2));
            Upsert(index,model,11,1,Box(300,300,400));
            index.FlushDirty();
            var first = index.SealObserverFrame();
            Compare(index,observer,first,model,known,view,outer,true,true,true,"multiflush initial");
            Compare(index,secondObserver,first,model,known,Box(300,300,30),Box(300,300,48),true,true,true,"multiflush remote");
            index.BeginObserverFrame();
            Upsert(index,model,10,1,Box(9,0,2));
            index.FlushDirty();
            Upsert(index,model,10,1,Box(0,0,350));
            index.FlushDirty();
            Require(index.GetLayer(10)==2,"promotion fixture not Large");
            Upsert(index,model,10,1,Box(-9,0,2));
            index.FlushDirty();
            Require(index.GetLayer(10)==0,"shrink demotion fixture not Fine");
            var second = index.SealObserverFrame();
            Compare(index,observer,second,model,known,view,outer,true,true,false,"multiflush same identity and net state");
            Require(observer.History.GetZone(key)==2 && observer.History.IsVisible(key) && observer.History.ZoneChanges.Count==0 && observer.History.VisibilityChanges.Count==0,"same-frame fine/large/fine flashed");
            Compare(index,secondObserver,second,model,known,Box(300,300,30),Box(300,300,48),true,true,false,"remote unaffected");
            index.BeginObserverFrame();
            Require(index.QueueRemove(10,1),"destroy failed");
            model.Remove(10);
            index.FlushDirty();
            Require(!index.QueueUpsert(10,1,Box(0,0,2)),"dead generation accepted");
            Upsert(index,model,10,2,Box(-9,0,2));
            index.FlushDirty();
            var third=index.SealObserverFrame();
            Compare(index,observer,third,model,known,view,outer,true,true,false,"same-slot replacement");
            Require(observer.History.GetZone(key)==0 && observer.History.IsVisible(new ObserverEntityKey(10,2)),"generation leak");
            Compare(index,secondObserver,third,model,known,Box(300,300,30),Box(300,300,48),true,true,false,"remote preserved");
            index.BeginObserverFrame();
            var fourth = index.SealObserverFrame();
            Compare(index,observer,fourth,model,known,view,outer,false,true,true,"observer closes");
            Compare(index,secondObserver,fourth,model,known,Box(300,300,30),Box(300,300,48),true,true,false,"other observer still visible");
            Require(secondObserver.History.IsVisible(new ObserverEntityKey(11,1)),"observer close affected another");
        }

        private static void SessionAndFailure()
        {
            var index = new IncrementalLooseGridCandidate();
            var model = new Dictionary<int,ModelBody>();
            var known = new HashSet<ObserverEntityKey>();
            var observer = new AoiGridObserver(index);
            var key = new ObserverEntityKey(0,1);
            Bounds view = Box(0,0,24), outer = Box(0,0,40);
            index.BeginObserverFrame();
            Upsert(index,model,0,1,Box(0,0,2));
            index.FlushDirty();
            var first = index.SealObserverFrame();
            Compare(index,observer,first,model,known,view,outer,true,true,true,"session bootstrap");
            index.BeginObserverFrame();
            Upsert(index,model,0,1,Box(4,0,2));
            index.FlushDirty();
            var second=index.SealObserverFrame();
            bool rejected=false;
            try
            {
                observer.Advance(second,Box(0,0,-1),outer,true,true,true,body=>true);
            }
            catch(ArgumentException)
            {
                rejected=true;
            }

            Require(rejected && observer.History.Version==1 && observer.History.IsVisible(key),"invalid preparation corrupted published state");
            Compare(index,observer,second,model,known,view,outer,true,true,true,"same frame retry after preparation failure");
            index.StopObserverTracking();
            index.BeginObserverFrame();
            var restarted=index.SealObserverFrame();
            rejected=false;
            try
            {
                observer.Advance(restarted,view,outer,true,true,true,body=>true);
            }
            catch(InvalidOperationException)
            {
                rejected=true;
            }

            Require(rejected,"old observer reused after Stop");
            var fresh=new AoiGridObserver(index);
            Compare(index,fresh,restarted,model,known,view,outer,true,true,true,"fresh observer after stop");
            index.Build(new[]{Box(0,0,2)},new[]{true});
            index.BeginObserverFrame();
            var built=index.SealObserverFrame();
            rejected=false;
            try
            {
                fresh.Advance(built,view,outer,true,true,true,body=>true);
            }
            catch(InvalidOperationException)
            {
                rejected=true;
            }

            Require(rejected,"old observer reused after index Build");
            var afterBuild=new AoiGridObserver(index);
            afterBuild.Advance(built,view,outer,true,false,true,null);
            Require(afterBuild.History.GetZone(new ObserverEntityKey(0,1))==2,"fresh observer after Build failed");
        }

        private static void PoolAndCapture()
        {
            var index = new IncrementalLooseGridCandidate();
            var model = new Dictionary<int,ModelBody>();
            var known = new HashSet<ObserverEntityKey>();
            var observer = new AoiGridObserver(index);
            var other = new AoiGridObserver(index);
            Bounds view = Box(0,0,24), outer = Box(0,0,40);
            index.BeginObserverFrame();
            Upsert(index,model,0,1,Box(0,0,2));
            Upsert(index,model,1,1,Box(300,300,400));
            index.FlushDirty();
            var first = index.SealObserverFrame();
            Require(first.HasCompleteDeltas && first.IsValid,"first complete frame");
            Compare(index,observer,first,model,known,view,outer,true,true,true,"pool first");
            Compare(index,other,first,model,known,Box(300,300,24),Box(300,300,40),true,true,true,"same frame second observer");
            index.BeginObserverFrame(false);
            Require(!first.IsValid,"pooled old frame still valid");
            var unusedHistory = new AoiObserverHistory();
            bool rejected = false;
            try
            {
                unusedHistory.Advance(first,Array.Empty<ObserverCellKey>(),Array.Empty<ObserverCellKey>(),cell=>Array.Empty<ObserverEntityKey>(),Array.Empty<ObserverEntityKey>(),Array.Empty<ObserverEntityKey>(),false,false,null);
            }
            catch(InvalidOperationException)
            {
                rejected=true;
            }

            Require(rejected,"direct history consumed invalid pooled frame");
            // No mutation yet; then several world flushes occur without journal capture.
            Upsert(index,model,0,1,Box(40,40,2));
            index.FlushDirty();
            Upsert(index,model,0,1,Box(0,0,350));
            index.FlushDirty();
            Require(index.QueueRemove(1,1),"capture-disabled death");
            model.Remove(1);
            index.FlushDirty();
            var second = index.SealObserverFrame();
            Require(!second.HasCompleteDeltas && second.IsValid,"capture false not marked incomplete");
            Compare(index,observer,second,model,known,view,outer,true,true,false,"capture disabled rebuild");
            Compare(index,other,second,model,known,Box(300,300,24),Box(300,300,40),true,true,false,"capture disabled second observer");
            Require(observer.History.Rebuilt && other.History.Rebuilt && observer.LargeScans>0 && other.LargeScans>0,"incomplete journal did not rebuild/scan Large");
            Require(other.History.GetZone(new ObserverEntityKey(1,1))==0,"capture-disabled stale death");
            index.BeginObserverFrame(true);
            Require(!second.IsValid,"second pooled frame still valid");
            Upsert(index,model,0,1,Box(0,0,2));
            index.FlushDirty();
            var third=index.SealObserverFrame();
            Require(third.HasCompleteDeltas,"capture true not restored");
            Compare(index,observer,third,model,known,view,outer,true,true,false,"capture restored incremental");
            Compare(index,other,third,model,known,Box(300,300,24),Box(300,300,40),true,true,false,"restored second observer");
            Require(!observer.History.Rebuilt && !other.History.Rebuilt,"capture true unnecessarily rebuilding");
            index.BeginObserverFrame();
            var fourth=index.SealObserverFrame();
            Compare(index,observer,fourth,model,known,view,outer,true,true,false,"idle resumed");
            Require(observer.History.BucketScans==0 && observer.History.ExactTests==0 && observer.LargeScans==0,"capture transition left stale work");
            // Other intentionally misses fourth; fifth rebuild must publish current truth.
            index.BeginObserverFrame();
            Upsert(index,model,0,2,Box(300,300,2));
            index.FlushDirty();
            var fifth=index.SealObserverFrame();
            Require(!fourth.IsValid,"skipped frame remained readable");
            Compare(index,observer,fifth,model,known,view,outer,true,true,false,"latest observer");
            Compare(index,other,fifth,model,known,Box(300,300,24),Box(300,300,40),true,true,false,"skipped observer rebuild");
            Require(other.History.Rebuilt && !observer.History.Rebuilt,"per-observer skip handling confused");
            Require(other.History.IsVisible(new ObserverEntityKey(0,2)) && !observer.History.IsVisible(new ObserverEntityKey(0,1)),"pooled generation leaked");
            index.StopObserverTracking();
            Require(!fifth.IsValid,"stop left pooled frame valid");
            // Public standalone journal owns independent storage; later journals cannot invalidate it.
            var independent1=new AoiMembershipJournal(0);
            var standalone1=independent1.Seal(1);
            var independent2=new AoiMembershipJournal(1);
            independent2.MarkBodyDirty(new ObserverEntityKey(5,1));
            independent2.Seal(2);
            Require(standalone1.IsValid && standalone1.HasCompleteDeltas && standalone1.BodyDirtyCount==0,"standalone journal shares pooled storage");
        }

        private static void CaptureBodyAndSameCells()
        {
            var index = new IncrementalLooseGridCandidate();
            var model = new Dictionary<int,ModelBody>();
            var known = new HashSet<ObserverEntityKey>();
            var precise = new AoiGridObserver(index);
            var coarse = new AoiGridObserver(index);
            var key = new ObserverEntityKey(0,1);
            Bounds view = Box(0,0,24), outer = Box(0,0,40);
            index.BeginObserverFrame();
            Upsert(index,model,0,1,Box(12.8f,0,.2f));
            Upsert(index,model,1,1,Box(0,0,2));
            index.FlushDirty();
            var first=index.SealObserverFrame();
            Require(first.HasCompleteBodyDirty && first.HasCompleteDeltas,"initial complete flags");
            Compare(index,precise,first,model,known,view,outer,true,true,true,"same-cell initial precise");
            Compare(index,coarse,first,model,known,view,outer,true,false,true,"same-cell initial coarse");
            Require(precise.History.GetZone(key)==2 && !precise.History.IsVisible(key) && coarse.History.IsVisible(key),"fixture must straddle true Body boundary");
            index.BeginObserverFrame(true,false);
            Upsert(index,model,0,1,Box(11.9f,0,.2f));
            index.FlushDirty();
            Require(index.LastReindexedCount==0 && index.LastBucketAdds==0 && index.LastBucketRemoves==0,"fixture moved outside Fat");
            var second=index.SealObserverFrame();
            Require(second.HasCompleteDeltas && !second.HasCompleteBodyDirty,"second flag incomplete BodyDirty only");
            Compare(index,precise,second,model,known,view,outer,true,true,false,"same bounds missing dirty precise recheck");
            Compare(index,coarse,second,model,known,view,outer,true,false,false,"same bounds missing dirty coarse no exact");
            Require(precise.History.IsVisible(key) && precise.History.ExactTests==2 && !precise.History.Rebuilt && coarse.History.ExactTests==0,"BodyDirty omission must only force precise full tests");
            Require(precise.History.BucketScans==0 && coarse.History.BucketScans==0,"same quantized volume reread buckets");
            index.BeginObserverFrame(true,true);
            var third=index.SealObserverFrame();
            Compare(index,precise,third,model,known,view,outer,true,true,false,"restore BodyDirty exact idle");
            Require(precise.History.ExactTests==0 && precise.History.BucketScans==0,"complete BodyDirty not restored to incremental");
            Compare(index,coarse,third,model,known,view,outer,true,false,false,"restore coarse idle");
            index.BeginObserverFrame(true,true);
            var fourth=index.SealObserverFrame();
            // Camera transform changes without quantized extent change; exact predicate changes independently.
            precise.Advance(fourth,view,outer,true,true,true,body=>body.center.x<1);
            Require(!precise.History.IsVisible(key) && precise.History.GetZone(key)==2 && precise.History.ExactTests==2 && precise.History.BucketScans==0,"same cells camera-only change missed precise");
            coarse.Advance(fourth,view,outer,true,false,true,body=>throw new InvalidOperationException("coarse must never call predicate"));
            Require(coarse.History.IsVisible(key) && coarse.History.ExactTests==0,"coarse observer changed with precise camera");
            index.BeginObserverFrame();
            var fifth=index.SealObserverFrame();
            bool rejected=false;
            try
            {
                precise.Advance(fifth,view,outer,true,true,true,body=>throw new ApplicationException("fault injected"));
            }
            catch(ApplicationException)
            {
                rejected=true;
            }

            Require(rejected && precise.History.Version==fourth.Version && !precise.History.IsVisible(key) && precise.History.GetZone(key)==2,"same-cell failed precise mutated state");
            precise.Advance(fifth,view,outer,true,true,true,body=>body.center.x<20);
            Require(precise.History.IsVisible(key) && precise.History.Version==fifth.Version && precise.History.ExactTests==2,"same-cell retry did not complete");
            // Retained same-cell normal dirty event rechecks only changed Body after capture restored.
            index.BeginObserverFrame(true,true);
            Upsert(index,model,0,1,Box(12.8f,0,.2f));
            index.FlushDirty();
            var sixth=index.SealObserverFrame();
            Compare(index,precise,sixth,model,known,view,outer,true,true,false,"restored BodyDirty only checks changed body");
            Require(!precise.History.IsVisible(key) && precise.History.ExactTests==1,"normal complete BodyDirty did not return to selective exact");
        }

        private static int Main()
        {
            try
            {
                MultiFlush();
                SessionAndFailure();
                PoolAndCapture();
                CaptureBodyAndSameCells();
                foreach(int seed in new[]{72943,41081,1729})
                {
                    Run(seed);
                }

                Console.WriteLine($"PASS assertions={checks} adapterFrames={frames} fallbackFrames={fallbackFrames} bucketScans={bucketScans} LargeScans={largeScans} LargeDirtyTests={largeDirtyTests} exactTests={exactTests}");
                return 0;
            }
            catch(Exception exception)
            {
                Console.WriteLine("FAIL "+exception);
                return 1;
            }
        }
    }
}

using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using AOITest;
using UnityEngine;

namespace RuntimeIndependentTests
{
    /// <summary>实际CameraBucketInterest两条路径对照与独立状态真值。</summary>
    internal static class RuntimeOracle
    {
        private static int assertions,frames;
        private static void Require(bool valid,string message)
        {
            assertions++;
            if(!valid)
            {
                throw new InvalidOperationException(message);
            }
        }

        private static bool SameSet(IReadOnlyList<int> a,IReadOnlyList<int> b)
        {
            var set=a.ToHashSet();
            return set.Count==a.Count&&b.ToHashSet().Count==b.Count&&set.SetEquals(b);
        }

        private static void Compare(CameraBucketInterest expected,CameraBucketInterest actual,Camera camera,EntityCatalog catalog,int capacity,bool precise,int[] prev,string tag)
        {
            Require(SameSet(expected.Inside,actual.Inside),tag+" Inside");
            Require(SameSet(expected.Preview,actual.Preview),tag+" Preview");
            Require(SameSet(expected.Desired,actual.Desired),tag+" Desired");
            Require(SameSet(expected.Changed,actual.Changed),tag+" Changed");
            if(expected.Inside.Count>capacity)
            {
                Require(expected.Desired.SequenceEqual(actual.Desired),tag+" overcap priority ordering");
                var independentlySorted=expected.Inside.OrderBy(id=>catalog[id].Bounds.SqrDistance(camera.transform.position)).ThenBy(id=>id).Take(capacity);
                Require(actual.Desired.SequenceEqual(independentlySorted),tag+" independent cap sort");
            }

            var changed=actual.Changed.ToHashSet();
            Require(actual.ExactReady==precise,tag+" ExactReady");
            Require(actual.CapacityDenied==Math.Max(0,actual.Inside.Count-capacity),tag+" capacity denied");
            if(!precise)
            {
                Require(actual.LastPlaneTests==0,tag+" coarse ran exact");
            }

            for(int id=0;id<catalog.Count;id++)
            {
                Require(expected.Zone(id)==actual.Zone(id),tag+" Zone "+id);
                Require(expected.IsDesired(id)==actual.IsDesired(id),tag+" desired mark "+id);
                Require(expected.IsVisible(id,precise)==actual.IsVisible(id,precise),tag+" visibility "+id);
                Require(expected.IntersectsFrustum(id)==actual.IntersectsFrustum(id),tag+" exact mark "+id);
                Require(changed.Contains(id)==(prev[id]!=actual.Zone(id)),tag+" not net Changed "+id);
                prev[id]=actual.Zone(id);
            }

            frames++;
        }

        private static void VerifyPrefetch(CameraBucketInterest actual,EntityCatalog catalog,int initialBudget,int cap,string tag)
        {
            int added=actual.Prewarm(initialBudget,cap);
            Require(added>=0&&added<=initialBudget&&actual.PrefetchedCount<=cap,tag+" prefetch budget");
            var cache=(Dictionary<int,long>)typeof(CameraBucketInterest).GetField("prefetched",BindingFlags.NonPublic|BindingFlags.Instance).GetValue(actual);
            foreach(var item in cache)
            {
                Require(catalog.IsAlive(item.Key)&&catalog[item.Key].EntityId==item.Value&&actual.Zone(item.Key)==1,tag+" stale prefetch identity or zone");
            }
        }

        private static void Run(int seed)
        {
            var random=new Random(seed);
            var config=new AoiConfig(60,2,1.2f,.2f,.5f,10,2,30);
            var catalog=new EntityCatalog(config);
            var aoi=new SelectedAoi(catalog,catalog.BuildIndexBounds(),0,true,8);
            var oldPath=new CameraBucketInterest(catalog);
            var nextPath=new CameraBucketInterest(catalog);
            var observer=aoi.CreateObserverHistory();
            var camera=new Camera{orthographicSize=10,aspect=1.3f};
            camera.transform.position=new Vector3(25,30,25);
            int[] previous=new int[catalog.Count];
            for(int i=0;i<320;i++)
            {
                bool incremental=i%27!=0;
                bool priorIncremental=i>0&&(i-1)%27!=0;
                if(!incremental&&priorIncremental)
                {
                    aoi.AbortObserverHistory();
                    EndAndVerify(nextPath,catalog.Count);
                }

                if(incremental&&!priorIncremental)
                {
                    observer=aoi.CreateObserverHistory();
                }

                bool precise=i%7<4;
                if(incremental)
                {
                    aoi.BeginObserverHistory(precise);
                }

                if(i%9!=0)
                {
                    for(int op=0;op<7;op++)
                    {
                        int slot=random.Next(catalog.Count);
                        long identity=catalog[slot].EntityId;
                        if(catalog.IsAlive(slot))
                        {
                            if(op%3==0)
                            {
                                Require(catalog.TryDespawn(slot,identity),"valid death");
                                aoi.FlushEvents();
                                Require(!catalog.TrySetPosition(slot,identity,new Vector3(5,0,5)),"stale setter accepted");
                                if(op%2==0)
                                {
                                    Require(catalog.TryRespawn(slot),"valid respawn");
                                    Require(catalog[slot].EntityId!=identity,"identity reused");
                                }
                            }
                            else
                            {
                                Require(catalog.TrySetPosition(slot,identity,new Vector3(random.Next(-5,70),random.Next(0,3),random.Next(-5,70))),"move rejected");
                                if(op%2==0)
                                {
                                    float radius=op==4?10f:.25f;
                                    Require(catalog.TrySetSize(slot,identity,radius,radius*2+1),"size rejected");
                                }
                            }
                        }
                        else
                        {
                            Require(catalog.TryRespawn(slot),"respawn rejected");
                        }

                        aoi.FlushEvents();
                    }
                }

                if(i%5==0)
                {
                    camera.transform.position=new Vector3(random.Next(0,61),30,random.Next(0,61));
                }

                if(i%3==0)
                {
                    camera.Yaw+=.04f;
                }

                if(i%19==0)
                {
                    camera.orthographicSize=8+random.Next(8);
                }

                int capacity=i%17<8?16:1000;
                float margin=i%11<7?3:6;
                oldPath.Evaluate(camera,aoi,margin,capacity);
                if(precise)
                {
                    oldPath.RefreshExact(camera);
                }

                if(incremental)
                {
                    var frame=aoi.SealObserverHistory();
                    nextPath.EvaluateIncremental(camera,aoi,margin,capacity,observer,frame,precise);
                }
                else
                {
                    nextPath.Evaluate(camera,aoi,margin,capacity);
                    if(precise)
                    {
                        nextPath.RefreshExact(camera);
                    }
                }

                Compare(oldPath,nextPath,camera,catalog,capacity,precise,previous,$"seed={seed}, frame={i}, incremental={incremental}");
                VerifyPrefetch(nextPath,catalog,3,i%5<3?15:4,"prefetch");
            }

            aoi.DetachEvents();
        }

        private static void EndAndVerify(CameraBucketInterest interest,int count)
        {
            var beforeInside=interest.Inside.ToArray();
            var beforePreview=interest.Preview.ToArray();
            var beforeDesired=interest.Desired.ToArray();
            var beforeZones=Enumerable.Range(0,count).Select(interest.Zone).ToArray();
            interest.EndIncrementalEvaluation();
            Require(!interest.ExactReady,"end history left exact ready");
            Require(interest.Inside.SequenceEqual(beforeInside)&&interest.Preview.SequenceEqual(beforePreview)&&interest.Desired.SequenceEqual(beforeDesired),"end history cleared baseline lists");
            for(int slot=0;slot<count;slot++)
            {
                Require(interest.Zone(slot)==beforeZones[slot]&&!interest.IntersectsFrustum(slot),"end history stale exact or lost prior zone");
            }
        }

        private static void YawAndIdentity()
        {
            var catalog = new EntityCatalog(new AoiConfig(60,2,1.2f,.2f,.5f,10,2,30));
            long id = catalog[0].EntityId;
            Require(catalog.TrySetPosition(0,id,new Vector3(30.9f,0,30.9f)),"yaw fixture position");
            Require(catalog.TrySetSize(0,id,.05f,.2f),"yaw fixture bounds");
            var aoi = new SelectedAoi(catalog,catalog.BuildIndexBounds(),0,true,8);
            var previous = new int[catalog.Count];
            var oldPath = new CameraBucketInterest(catalog);
            var newPath = new CameraBucketInterest(catalog);
            var observer = aoi.CreateObserverHistory();
            var camera = new Camera{orthographicSize=3,aspect=1};
            camera.transform.position = new Vector3(28,30,28);
            aoi.BeginObserverHistory(true);
            var first = aoi.SealObserverHistory();
            oldPath.Evaluate(camera,aoi,.2f,1000);
            oldPath.RefreshExact(camera);
            newPath.EvaluateIncremental(camera,aoi,.2f,1000,observer,first,true);
            Compare(oldPath,newPath,camera,catalog,1000,true,previous,"yaw initial");
            Require(newPath.IsVisible(0,true),"yaw fixture initial exact");
            int inside = newPath.Inside.Count;
            camera.Yaw = .15f;
            aoi.BeginObserverHistory(true);
            var second=aoi.SealObserverHistory();
            oldPath.Evaluate(camera,aoi,.2f,1000);
            oldPath.RefreshExact(camera);
            newPath.EvaluateIncremental(camera,aoi,.2f,1000,observer,second,true);
            Compare(oldPath,newPath,camera,catalog,1000,true,previous,"same cells yaw");
            Require(newPath.Inside.Count==inside && newPath.Changed.Count==0 && observer.History.BucketScans==0 && newPath.LastPlaneTests==inside && !newPath.IsVisible(0,true),"yaw inside same cells failed");
            // The same slot is recycled within one sealed frame; current zone must follow actual new identity, not old events order.
            aoi.BeginObserverHistory(true);
            Require(catalog.TryDespawn(0,id),"yaw fixture death");
            aoi.FlushEvents();
            Require(catalog.TryRespawn(0),"yaw fixture respawn");
            Require(catalog[0].EntityId!=id,"yaw fixture stale identity");
            aoi.FlushEvents();
            var third=aoi.SealObserverHistory();
            oldPath.Evaluate(camera,aoi,.2f,1000);
            oldPath.RefreshExact(camera);
            newPath.EvaluateIncremental(camera,aoi,.2f,1000,observer,third,true);
            Compare(oldPath,newPath,camera,catalog,1000,true,previous,"yaw identity replace");
            Require(newPath.Zone(0)==0 && !newPath.IsVisible(0,true),"new slot outside stale visible");
            aoi.AbortObserverHistory();
            EndAndVerify(newPath,catalog.Count);
            newPath.Evaluate(camera,aoi,.2f,1000);
            newPath.RefreshExact(camera);
            oldPath.Evaluate(camera,aoi,.2f,1000);
            oldPath.RefreshExact(camera);
            Compare(oldPath,newPath,camera,catalog,1000,true,previous,"return to baseline");
            Require(newPath.Changed.Count==0,"return to baseline emits fake net delta");
            aoi.DetachEvents();
        }

        private static int Main()
        {
            try
            {
                YawAndIdentity();
                foreach(int seed in new[]{72943,41081,1729})
                {
                    Run(seed);
                }

                Console.WriteLine($"PASS assertions={assertions} runtimeFrames={frames}");
                return 0;
            }
            catch(Exception e)
            {
                Console.WriteLine("FAIL "+e);
                return 1;
            }
        }
    }
}

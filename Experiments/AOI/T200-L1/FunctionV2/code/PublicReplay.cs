using System;
using System.Collections.Generic;
using System.Linq;
using AOITest;
using UnityEngine;
using Grid=AOITest.IncrementalLooseGridCandidate;

// Caller supplies only the frozen public configuration and explicit rectangle operation.
// All expectations come from actual scripted movement, not the implementation's own fat/prediction.
public static class PublicReplay {
    public delegate void BoxCall(AoiGridObserver observer,AoiMembershipFrame frame,Bounds inner,Bounds outer,Bounds exact,bool hasView,bool precise,bool cameraChanged);
    static void Must(bool b,string s){if(!b)throw new Exception(s);}
    static Bounds Body(float x,float y,float z,float sx=.5f,float sy=.5f,float sz=.5f) => new Bounds(new Vector3(x,y,z),new Vector3(sx,sy,sz));
    static bool Hits(Bounds b,Bounds v) { // independent six comparisons; subtract/multiply in the same binary32 domain as stored geometry
        var a=b.center;var c=v.center;var e=b.size*.5f;var f=v.size*.5f;
        return a.x-e.x<=c.x+f.x && a.x+e.x>=c.x-f.x && a.y-e.y<=c.y+f.y && a.y+e.y>=c.y-f.y && a.z-e.z<=c.z+f.z && a.z+e.z>=c.z-f.z;
    }
    static bool Same(float a,float b)=>BitConverter.SingleToInt32Bits(a)==BitConverter.SingleToInt32Bits(b);
    static void Eq(Bounds a,Bounds b,string why){var p=a.center;var q=b.center;var h=a.size;var j=b.size;
        Must(Same(p.x,q.x)&&Same(p.y,q.y)&&Same(p.z,q.z)&&Same(h.x,j.x)&&Same(h.y,j.y)&&Same(h.z,j.z),why);}
    static string Key(ObserverEntityKey k)=>k.Slot+":"+k.Generation;
    static string Bits(Bounds b) => string.Join(",",new[]{b.center.x,b.center.y,b.center.z,b.size.x,b.size.y,b.size.z}.Select(x=>BitConverter.SingleToInt32Bits(x)));
    static bool Sphere(Bounds b){var c=b.center;var e=b.size*.5f;
        float x=Math.Max(0f,Math.Abs(c.x)-e.x),y=Math.Max(0f,Math.Abs(c.y-2f)-e.y),z=Math.Max(0f,Math.Abs(c.z)-e.z);
        return (double)x*x+(double)y*y+(double)z*z<=64;}
    public static void Run(Func<Grid> make,BoxCall rect,Action<string> line) {
        foreach(var seed in new[]{7193,104729}) foreach(var mov in new[]{0,10,100}) foreach(var reverse in new[]{false,true})
            One(make,rect,seed,mov,reverse,line);
        SameVersionAfterStop.Run(make);
    }
    static void One(Func<Grid> make,BoxCall rect,int seed,int mov,bool reverse,Action<string> line) {
        const int count=37,frames=27; var w=make();var rng=new Random(seed);
        var origins=new Bounds[count];var actual=new Bounds[count];var vel=new Vector3[count];var alive=new bool[count];var gen=new long[count];
        var obs=new[]{new AoiGridObserver(w),new AoiGridObserver(w)};var handles=new Grid.PresentationSourceHandle[count];
        var oldRect=new bool[2];var oldView=new Bounds[2];var committed=new bool[count];var start=new int[count]; var seq=0;int pubs=0;var prevV=new bool[2,count];var prevGen=new long[count];
        for(int i=0;i<count;i++){float x=(rng.Next(-120,120))/4f,z=(rng.Next(-120,120))/4f;origins[i]=Body(x,2,z);gen[i]=1;alive[i]=true;
            bool move=mov==100 || (mov==10 && i%10==0);vel[i]=new Vector3(move?(i%2==0?3:-3):0,0,0);}
        origins[0]=Body(7.75f,2,4);origins[1]=Body(8.25f,2,4);origins[2]=Body(4,6,4);origins[3]=Body(-8.25f,2,4);origins[4]=Body(7.9375f,2,4,.125f,.5f,.5f);
        origins[6]=Body(4,2,4);origins[7]=Body(-4,2,-4);origins[8]=Body(0,2,0,66,2,2);origins[9]=Body(0,2,0,270,2,270);
        for(int f=0;f<frames;f++){
            w.BeginObserverFrame(true,true);Array.Copy(gen,prevGen,count);
            for(int i=0;i<count;i++){
                if(f==10 && i==14){Must(w.QueueRemove(i,gen[i]),"remove");alive[i]=false;committed[i]=false;continue;}
                if(f==11 && i==14){gen[i]++;alive[i]=true;origins[i]=Body(-3,2,2);start[i]=f;}
                if(!alive[i])continue;
                bool edit=(f==6&&i==2)||(f==8&&i==8)||(f==16&&i==9)||(f==11&&i==14);
                bool initial=f==0;bool reissue=f==12||f==24;
                if(initial||edit||!committed[i]){
                    if(edit && committed[i]) {Must(w.CancelPresentationPlan(handles[i]),"new shape cancels old plan");committed[i]=false;}
                    if(f==6&&i==2){origins[i]=Body(4,5.5f,4,.5f,3,.5f);start[i]=f;}
                    if(f==8&&i==8){origins[i]=Body(0,2,0,270,2,270);start[i]=f;}
                    if(f==16&&i==9){origins[i]=Body(4,2,4);start[i]=f;}
                    actual[i]=origins[i]; Must(w.QueueMotionUpsert(i,gen[i],actual[i],vel[i],f/3,f+1,PredictionInvalidation.None,f,f/3+1),"upsert");pubs++;
                }else {
                    Must(w.QueuePresentationSample(handles[i],f),"sample "+i+"/"+f);
                    actual[i]=origins[i];actual[i].center=origins[i].center+vel[i]*((f-start[i])/60f);pubs++;
                }
                if(f==4&&i==5) Must(!w.QueuePresentationSample(handles[i],f-1),"late sample accepted");
            }
            w.FlushDirty();
            for(int i=0;i<count;i++) if(alive[i] && (!committed[i]||f==12||f==24)){
                // Under unchanged state a fresh lease starts from this *actual* body. Never reset its coordinates to an old start point.
                if(committed[i]){origins[i]=actual[i];start[i]=f;}
                Must(w.TryCommitPresentationPlan(i,gen[i],f+1,f,actual[i],vel[i],f+24,out handles[i]),"commit:"+f+"/"+i);committed[i]=true;
            }
            var snap=w.SealObserverFrame(); Must(snap.HasCompleteBodyDirty&&snap.HasCompleteDeltas,"body dirty disabled");
            // Untimed correctness pass, never called inside performance region.
            for(int i=0;i<count;i++){
                bool present=w.TryReadPrediction(i,gen[i],out var saved,out _,out _,out _,out _);
                Must(present==alive[i],"alive read");if(!present)continue;
                Eq(actual[i],saved,"authoritative B mismatch f"+f+" i"+i);
                Must(w.TryReadDualBounds(i,gen[i],out var dual),"dual read");Eq(actual[i],dual.Body,"dual B mismatch");
            }
            var broad=Body(0,2,0,160,1000,160);var outer=Body(0,2,0,192,2000,192);
            var payload=new List<string>();
            for(int step=0;step<2;step++){
                int oi=reverse?1-step:step;var o=obs[oi];
                // All exact hits are inside rough candidate. Slot14 is removed/reused mid-trajectory.
                var exact=oi==0?Body(f%5==0?-.125f:0,2,0,16,4,16):Body(0,7,0,16,3,16);
                bool hasView=f!=17, precise=f!=19;
                var inputs=new List<string>();bool custom=(f%6==3);
                bool changed=!oldRect[oi] || !oldView[oi].center.Equals(exact.center) || !oldView[oi].size.Equals(exact.size);oldRect[oi]=!custom&&hasView&&precise;oldView[oi]=exact;
                if(custom)o.Advance(snap,broad,outer,hasView,precise,true,b=>{inputs.Add(Bits(b));return Sphere(b);});
                else rect(o,snap,broad,outer,exact,hasView,precise,changed);
                for(int i=0;i<count;i++){
                    var k=new ObserverEntityKey(i,gen[i]);bool v=o.History.IsVisible(k);
                    bool expected=alive[i]&&hasView&&(!precise || (custom?Sphere(actual[i]):Hits(actual[i],exact)));
                    Must(v==expected,"exact truth f"+f+" i"+i+" o"+oi);
                    if(!alive[i])Must(o.History.GetZone(k)==0,"removed in history");else if(hasView)Must(o.History.GetZone(k)==2,"lost admitted candidate");
                    if(i==14&&f>=11)Must(!o.History.IsVisible(new ObserverEntityKey(i,1)),"old life shared");
                    prevV[oi,i]=v;
                }
                string z=string.Join(";",o.History.ZoneChanges.Select(k=>Key(k.Entity)+"/"+k.Before+"/"+k.After));
                string vdelta=string.Join(";",o.History.VisibilityChanges.Select(k=>Key(k.Entity)+"/"+k.Before+"/"+k.After));
                payload.Add(oi+":"+z+"|"+vdelta+"|"+string.Join(";",inputs));
            }
            var found=new List<int>(); var query=Body(4,2,4,8,4,8);w.Query(query,found);
            var wanted=Enumerable.Range(0,count).Where(i=>alive[i]&&Hits(actual[i],query)).ToArray();
            Must(found.Count==found.Distinct().Count()&&found.OrderBy(i=>i).SequenceEqual(wanted),"public Query against every B");
            line(seed+","+mov+","+reverse+","+f+","+w.ActiveCount+","+w.LastReindexedCount+","+w.LastBucketAdds+","+w.LastBucketRemoves+","+pubs+","+string.Join(":",found.OrderBy(i=>i))+"|"+string.Join("@",payload));seq++;
        }
        Must(seq==27&&pubs>950,"empty or truncated trajectory");
    }
}

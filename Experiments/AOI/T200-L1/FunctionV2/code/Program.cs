using System; using System.IO; using System.Collections.Generic; using System.Linq; using System.Text; using System.Security.Cryptography; using System.Text.Json; using AOITest; using UnityEngine; using Grid=AOITest.IncrementalLooseGridCandidate;

static partial class T {
 public static string Arm,Pack; public static int Units; public static bool G=>Arm=="G"||Arm=="GL";public static bool L=>Arm=="L"||Arm=="GL";
 public static void A(bool v,string s){if(!v)throw new Exception(s);}
 public static Bounds B(float x,float y,float z,float sx=.5f,float sy=.5f,float sz=.5f)=>new Bounds(new Vector3(x,y,z),new Vector3(sx,sy,sz));
 public static bool Hit(Bounds a,Bounds b){var p=a.center;var s=a.size*.5f;var q=b.center;var t=b.size*.5f;return p.x+s.x>=q.x-t.x && q.x+t.x>=p.x-s.x&&p.y+s.y>=q.y-t.y&&q.y+t.y>=p.y-s.y&&p.z+s.z>=q.z-t.z&&q.z+t.z>=p.z-s.z;}
 public static string V(Vector3 v)=>BitConverter.SingleToInt32Bits(v.x)+":"+BitConverter.SingleToInt32Bits(v.y)+":"+BitConverter.SingleToInt32Bits(v.z);
 public static string VB(Bounds b)=>V(b.center)+"/"+V(b.size);
 public static void Eq(Bounds a,Bounds b,string m)=>A(VB(a)==VB(b),m);
 public static string Sha(string s)=>Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(s))).ToLowerInvariant();
 // stdout = semantic result that must be identical to frozen r2; counter values go only to sidecar
 public static void Row(string kind,int seq,string payload){A(payload.Length>0,"empty row");Console.WriteLine(kind+"\t"+seq+"\t"+payload);Units++;}
 static StreamWriter metrics; public static void Work(object data)=>metrics.WriteLine(JsonSerializer.Serialize(data));
 public static Grid Make(){var w=new Grid(predictionStrategy:PredictionStrategy.DirectionalDualBoundsCommittedTime200);
#if VARIANT
 w.Narrow=L;
#endif
 return w;}
 public static void Rect(AoiGridObserver o,AoiMembershipFrame f,Bounds i,Bounds u,Bounds v,bool h,bool p,bool changed){
#if VARIANT
 if(G&&h&&p){o.AdvanceBox(f,i,u,v);return;}
#endif
 o.Advance(f,i,u,h,p,changed,v.Intersects);}
 // Full actual G observed by bucket snapshot, not reconstructed from Fat, and no mutation. Returns the ordered set of real keys that contain slot.
 public static List<ObserverCellKey> ActualG(Grid w,AoiMembershipFrame snap,int slot,long gen,Bounds candidate){
   var result=new List<ObserverCellKey>();int layer=w.GetLayer(slot);if(layer<0||layer>1)return result;
   int width=layer==0?8:32;var lo=candidate.min;var hi=candidate.max;var scratch=new List<ObserverEntityKey>();var k=new ObserverEntityKey(slot,gen);
   for(int z=(int)Math.Floor(lo.z/width)-1;z<=(int)Math.Floor(hi.z/width)+1;z++)
    for(int x=(int)Math.Floor(lo.x/width)-1;x<=(int)Math.Floor(hi.x/width)+1;x++){
      var key=new ObserverCellKey(layer,x,z);w.CopyObserverBucket(snap,key,scratch);A(scratch.Distinct().Count()==scratch.Count,"duplicate bucket identity");if(scratch.Contains(k))result.Add(key);
    }return result;}
 public static string GStr(List<ObserverCellKey> g)=>string.Join(";",g.Select(k=>k.Layer+":"+k.X+":"+k.Z));
 static int Main(string[] args){try{A(args.Length==3,"pack arm metrics-path");Pack=args[0];Arm=args[1];
#if VARIANT
 A(Arm=="N"||Arm=="G"||Arm=="L"||Arm=="GL","wrong arm");
#else
 A(Arm=="R"||Arm=="RED","wrong baseline arm");
#endif
 using(metrics=new StreamWriter(args[2],false)){if(Pack=="geometry")Geo();else if(Pack=="lifecycle")Life();else if(Pack=="fulltrack")Full();else if(Pack.StartsWith("negative")){SameVersionAfterStop.Run(Make,int.Parse(Pack.Substring(8)));Row("session",0,"fresh handles valid");}else throw new Exception("unknown pack");}A(Units>0,"no work");return 0;
 }catch(Exception e){Console.Error.WriteLine(e.ToString());return 3;}}
}


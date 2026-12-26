using System;
using UnityEngine;
namespace AOITest
{
    public sealed partial class IncrementalLooseGridCandidate
    {
        private bool TimeContains(Vector3 lo,Vector3 hi,Vector3 a,Vector3 b)
        { TotalT200IssueContains++;return ContainsFaces(lo,hi,a,b); }

        // Establish a real rectangular certificate once at plan/early-due time. Reindex always
        // rebuilds Members as the complete range rectangle; later Fat writes only grow Fat.
        // Therefore equal area proves every member key equals r without enumerating them.
        private bool GetActualRectangle(Entry e,float width,out CellRange r)
        {
            TotalT200IssueRange++;r=Range(e.Fat,width);
            if(!r.Fits(e.Members.Count))return false;
            long area=((long)r.MaxX-r.MinX+1)*((long)r.MaxZ-r.MinZ+1);
            if(area!=e.Members.Count)return false;
            TotalT200NominalCoveredMembers+=e.Members.Count;
            TotalT200RectangleProofPasses++;
            return true;
        }
        private bool TimeUnion(Entry e,Bounds start,Bounds end,float width,CellRange registered,out Bounds u)
        {
            var a=e.Fat;var al=a.min;var ah=a.max;
            var lo=FaceMin(al,FaceMin(start.min,end.min));var hi=FaceMax(ah,FaceMax(start.max,end.max));
            var c=a.center;var sz=a.size;u=default;
            if(!GrowAxis(lo.x,hi.x,al.x,ah.x,c.x,sz.x,out c.x,out sz.x)||
               !GrowAxis(lo.y,hi.y,al.y,ah.y,c.y,sz.y,out c.y,out sz.y)||
               !GrowAxis(lo.z,hi.z,al.z,ah.z,c.z,sz.z,out c.z,out sz.z))return false;
            u=new Bounds(c,sz);if(!ValidBounds(u)||!TimeContains(u.min,u.max,lo,hi))return false;
            TotalT200IssueRange++;var r=Range(u,width);
            return r.Valid&&r.MinX>=registered.MinX&&r.MaxX<=registered.MaxX&&r.MinZ>=registered.MinZ&&r.MaxZ<=registered.MaxZ;
        }
        // A conservative prefix may end on a negatively approached boundary that is still
        // owned by G. At due use the real body, not a future body or jitter-padded MakeFat.
        // Original member keys are verified and never touched when only A needs to grow.
        private bool TryExtendToDueActual(Entry e)
        {
            if (e.Layer != FineLayer && e.Layer != CoarseLayer || e.FatRevision == long.MaxValue)
                return false;
            float width = e.Layer == FineLayer ? fineCell : coarseCell;
            if (!GetActualRectangle(e, width, out var members) ||
                !TimeUnion(e, e.Body, e.Body, width, members, out var covered))
                return false;
            e.Fat = covered;
            e.FatRevision++;
            TotalT200MetaGrowth++;
            TotalT200DueActualMetaGrowth++;
            RetireSpatialProofs(e);
            return true;
        }

        private static double ToMemberFace(float speed,float blo,float bhi,double lo,double hi)
        {return speed>0?(hi-bhi)/speed:speed<0?(blo-lo)/-(double)speed:double.PositiveInfinity;}
        private static bool BeforeGridEdge(float speed,float lo,float hi,double lower,double upper)
        {return speed>0?hi<upper:speed<0?lo>lower:true;}
        private void PlaceTimeGate(Entry e,PresentationState p,Bounds finalFat,int branch,long seed,long due)
        {
            if(!SameVector(finalFat.center,e.Fat.center)||!SameVector(finalFat.extents,e.Fat.extents))
            {
                if(e.FatRevision==long.MaxValue){TotalT200Fallbacks++;return;}
                e.Fat=finalFat;e.FatRevision++;TotalT200MetaGrowth++;RetireSpatialProofs(e);
            }
            p.Gate=true;p.Branch=branch;p.Seed=seed;p.Due=due;p.ARevision=e.FatRevision;p.CutVersion=e.InvalidationVersion;
            TotalT200SignedFrames+=due-seed;
            if(branch==1)TotalT200InA++;else if(branch==2)TotalT200GrowFull++;else TotalT200Prefix++;
        }
        private void IssuePresentation(Entry e,long f)
        {
            var p=e.Pres;p.Gate=false;p.Seed=p.Due=f;p.Branch=0;TotalT200PlanBuilds++;
            var b=e.Body;var last=PresentationBody(p,f+12);
            p.Lo=FaceMin(b.min,last.min);p.Hi=FaceMax(b.max,last.max); // entire 200ms P even for a partial lease
            if(e.Layer!=FineLayer&&e.Layer!=CoarseLayer||!ValidBounds(last)||!e.Alive||
                e.UnconsumedInvalidations!=PredictionInvalidation.None||!TimeContains(e.Fat.min,e.Fat.max,b.min,b.max))
            {TotalT200Fallbacks++;return;}
            float width=e.Layer==FineLayer?fineCell:coarseCell;
            if(!GetActualRectangle(e,width,out var g)){TotalT200Fallbacks++;return;}
            if(TimeContains(e.Fat.min,e.Fat.max,p.Lo,p.Hi)){PlaceTimeGate(e,p,e.Fat,1,f,f+12);return;}
            if(TimeUnion(e,b,last,width,g,out var full)){PlaceTimeGate(e,p,full,2,f,f+12);return;}
            // A real grid row ends at this coordinate. With floor(max/cell), the positive
            // endpoint already occupies the next cell at equality; negative equality also wakes
            // conservatively, and the actual ordinary containment remains closed.
            double xl=(double)g.MinX*width,xh=((double)g.MaxX+1)*width;
            double zl=(double)g.MinZ*width,zh=((double)g.MaxZ+1)*width;
            double sec=Math.Min(ToMemberFace(p.V.x,b.min.x,b.max.x,xl,xh),ToMemberFace(p.V.z,b.min.z,b.max.z,zl,zh));
            if(double.IsNaN(sec)||sec<=0){TotalT200Fallbacks++;return;}
            int upper=sec>=.2?11:(int)Math.Ceiling(sec*60.0)-1;
            int low=0,high=Math.Min(11,Math.Max(0,upper));var best=e.Fat;
            // Float geometry+stored union is the authoritative test. Analytic contact is
            // an upper bound proposal only. Fixed extents and monotone movement prove the
            // interval from the real seed to the accepted endpoint, even if rounding makes
            // a larger candidate impossible to represent. Conservative shortening is OK.
            while(low<high)
            {
                int m=low+(high-low+1)/2;var y=PresentationBody(p,f+m);
                if(BeforeGridEdge(p.V.x,y.min.x,y.max.x,xl,xh)&&BeforeGridEdge(p.V.z,y.min.z,y.max.z,zl,zh)&&
                    TimeUnion(e,b,y,width,g,out var candidate))
                {low=m;best=candidate;}else high=m-1;
            }
            if(low==0){TotalT200Fallbacks++;return;}
            PlaceTimeGate(e,p,best,3,f,f+low+1);
        }
    }
}

using System;
using System.Collections.Generic;
using UnityEngine;

namespace AOITest
{
    public sealed partial class IncrementalLooseGridCandidate
    {
        // Only this producer can supply a sample eligible for the time shortcut.
        // An arbitrary Bounds carrying the same integer version is NOT a plan sample.
        public readonly struct PresentationSourceHandle
        {
            private readonly IncrementalLooseGridCandidate owner;
            private readonly Entry entry;
            private readonly long generation, session, version;
            private PresentationSourceHandle(IncrementalLooseGridCandidate g,Entry e,long v)
            { owner=g; entry=e; generation=e.Generation; session=g.observerSession; version=v; }
            internal static bool TryCreate(IncrementalLooseGridCandidate g,int slot,long gen,long v,long f,Bounds b,Vector3 velocity,long end,out PresentationSourceHandle h)
            {
                h=default;
                if (!g.CommitPresentation(slot,gen,v,f,b,velocity,end,out var e)) return false;
                h=new PresentationSourceHandle(g,e,v); return true;
            }
            private bool Live(IncrementalLooseGridCandidate g) => ReferenceEquals(g,owner) && entry!=null && entry.Alive &&
                entry.Generation==generation && g.observerSession==session && entry.Pres!=null && entry.Pres.Active &&
                entry.Pres.Version==version && entry.Pres.Session==session && entry.Pres.Generation==generation;
            internal bool Sample(IncrementalLooseGridCandidate g,long f) {g.RequireObserverWrite();return Live(g)?g.SamplePresentation(entry,f):g.RejectPresentation();}
            internal bool Cancel(IncrementalLooseGridCandidate g) {g.RequireObserverWrite();if(!Live(g))return false; g.RetirePresentation(entry);return true;}
        }

        private sealed class PresentationState
        {
            internal bool Active, Gate, Queued;
            internal long Version, Generation, Session, Start, SourceEnd, Last, Seed, Due, ARevision, CutVersion;
            internal Bounds Origin, PendingBody;
            internal Vector3 V, Lo, Hi;
            internal int Branch;
            internal long QueuedToken;
            internal bool ExplicitFrame, QueuedSafe, CenterOnly;
            internal Bounds Pending()
            {
                if (!CenterOnly) return PendingBody;
                var b = Origin;
                b.center = PendingBody.center;
                return b;
            }
        }
        public struct PresentationWindow
        {
            public bool Active, Certified;
            public long PlanVersion, StartFrame, SourceEndFrame, SeedFrame, DueFrame, LastActualFrame, FatRevision;
            public int Branch;
            public Vector3 PredictionMin, PredictionMax;
        }

        private bool Time200 => PredictionMode==PredictionStrategy.DirectionalDualBoundsCommittedTime200;
        private bool presentationInternal;
        private long presentationClock=-1;
        private readonly List<Entry> presentationDirty=new List<Entry>();
        private int presentationPending;
        public long TotalT200PlanBuilds { get; private set; }
        public long TotalT200InA { get; private set; }
        public long TotalT200GrowFull { get; private set; }
        public long TotalT200Prefix { get; private set; }
        public long TotalT200Fallbacks { get; private set; }
        public long TotalT200Skips { get; private set; }
        public long TotalT200Due { get; private set; }
        public long TotalT200Revokes { get; private set; }
        public long TotalT200ActualChecks { get; private set; }
        public long TotalT200IssueContains { get; private set; }
        public long TotalT200IssueRange { get; private set; }
        public long TotalT200MemberChecks { get; private set; }
        // Only real key inspections belong to TotalT200MemberChecks. The current rectangle proof visits none.
        public long TotalT200NominalCoveredMembers { get; private set; }
        public long TotalT200RectangleProofPasses { get; private set; }
        // Legacy diagnostic alias. A proof is not a lookup in a cache or an observation classification.
        public long TotalT200MemberCacheHits => TotalT200RectangleProofPasses;
        public long TotalT200MetaGrowth { get; private set; }
        public long TotalT200DueActualMetaGrowth { get; private set; }
        public long TotalT200SignedFrames { get; private set; }
        public long TotalT200DueFull { get; private set; }
        public long TotalT200DuePrefix { get; private set; }
        public long TotalT200Merged { get; private set; }
        public long TotalT200BodyQueues { get; private set; }
        private bool PresentationOwns(Entry e) => e.Pres!=null && e.Pres.Active &&
            e.Pres.Generation==e.Generation && e.Pres.Session==observerSession;
        private bool RejectPresentation(){ RejectedEvents++; return false; }

        public bool TryCommitPresentationPlan(int slot,long generation,long planVersion,long startFrame,Bounds actualStart,
            Vector3 velocity,long validUntilFrame,out PresentationSourceHandle handle) =>
            PresentationSourceHandle.TryCreate(this,slot,generation,planVersion,startFrame,actualStart,velocity,validUntilFrame,out handle);
        public bool QueuePresentationSample(in PresentationSourceHandle handle,long frame) => handle.Sample(this,frame);
        public bool CancelPresentationPlan(in PresentationSourceHandle handle) => handle.Cancel(this);
        public void AdvancePresentationClock(long frame)
        {
            if(frame<0 || frame<presentationClock) throw new ArgumentOutOfRangeException(nameof(frame));
            presentationClock=frame; // no body, renewal or global scan
        }
        public bool TryReadPresentationWindow(int slot,long generation,out PresentationWindow window)
        {
            window=default;if(!entries.TryGetValue(slot,out var e)||!e.Alive||e.Generation!=generation||e.Pres==null)return false;
            var p=e.Pres; bool active=p.Active && p.Generation==generation && p.Session==observerSession;
            window=new PresentationWindow{Active=active,Certified=active&&p.Gate&&presentationClock<p.Due&&dualClock<=(p.Due-1)/3&&p.ARevision==e.FatRevision,
                PlanVersion=p.Version,StartFrame=p.Start,SourceEndFrame=p.SourceEnd,SeedFrame=p.Seed,DueFrame=p.Due,
                LastActualFrame=e.Motion.HasAuthority?e.Motion.SampleTick:p.Start,Branch=p.Branch,FatRevision=e.FatRevision,PredictionMin=p.Lo,PredictionMax=p.Hi};return true;
        }
        private static Bounds PresentationBody(PresentationState p,long frame)
        {var b=p.Origin;b.center=p.Origin.center+p.V*((frame-p.Start)/60f);return b;}

        private bool CommitPresentation(int slot,long gen,long version,long frame,Bounds b,Vector3 v,long end,out Entry e)
        {
            RequireObserverWrite();e=null;
            if(!(Time200||PredictionMode==PredictionStrategy.DirectionalDualBoundsGrowInPlace) || !observerFrameOpen ||
                frame<0||frame>long.MaxValue-13||end<frame+12||end>=long.MaxValue||frame<presentationClock||frame/3<dualClock||
                version<=0||!ValidBounds(b)||!Finite(v.x)||!Finite(v.y)||!Finite(v.z)||
                (double)v.x*v.x+(double)v.y*v.y+(double)v.z*v.z>MaxTrustedSpeed*MaxTrustedSpeed||
                !entries.TryGetValue(slot,out e)||!e.Alive||e.Generation!=gen||e.SpatialQueued||e.BodyPending||
                e.PublicationToken!=publicationToken||!SameVector(e.Body.center,b.center)||!SameVector(e.Body.extents,b.extents)) return false;
            if(e.MotionSourceEpoch==long.MaxValue)return false;
            if(e.Motion.HasAuthority && (e.Motion.SampleTick!=frame || e.Motion.Tick>frame/3 ||
               e.Motion.AuthorityVersion>frame/3+1 || e.Motion.Version>frame+1))return false;
            var p=e.Pres;if(p==null){e.Pres=p=new PresentationState();}
            if(p.Queued || (p.Generation==gen && p.Session==observerSession && (version<=p.Version || frame<p.Last)))return false;
            // Check the reachable leased span using production float evaluation at its farthest
            // endpoint, not an unseen authority packet. Fixed-size linear motion is monotone.
            var last=b;last.center=b.center+v*((end-frame)/60f);if(!ValidBounds(last))return false;
            // Explicit producer takeover is common to both experiment arms. An old bare
            // sample/handle cannot write or cancel the new owner's already queued sample.
            // Keep old authority/tick monotonic fences for a genuine later re-registration.
            e.MotionSourceEpoch++; e.Segment.Session=-1; e.Segment.HasTimeWindow=false;
            e.Segment.Certified=e.Segment.EndpointProven=e.Segment.SingleR9Sample=false;
            if(lastRegisteredEntry==e)lastRegisteredEntry=null;
            if(p.Gate)TotalT200Revokes++;
            p.Active=true;p.Gate=p.Queued=false;p.Version=version;p.Generation=gen;p.Session=observerSession;
            p.Start=p.Last=frame;p.SourceEnd=end;p.Origin=b;p.V=v;p.Due=p.Seed=frame;p.Branch=0;
            presentationClock=frame;if(Time200)IssuePresentation(e,frame);return true;
        }

        private void RetirePresentation(Entry e)
        {
            var p=e.Pres;if(p==null||(!p.Active&&!p.Queued))return;
            if(p.Gate)TotalT200Revokes++;
            p.Active=p.Gate=false;
            if(p.Queued)
            {
                p.Queued=false;presentationPending--;
                // Coalesce the already accepted real sample using the ordinary queue before
                // an independent input takes over. It must not be lost or published twice.
                EnqueueLegacyPresentation(e,p.Pending(),p.Last,p.V);
            }
        }
        private bool EnqueueLegacyPresentation(Entry e,Bounds b,long f,Vector3 v)
        {
            bool save=presentationInternal;presentationInternal=true;
            try{return QueueMotionUpsertInternal(e.Slot,e.Generation,b,v,f/3,f+1,PredictionInvalidation.None,f,f/3+1,false);}
            finally{presentationInternal=save;}
        }
        private bool SamplePresentation(Entry e,long f)
        {
            var p=e.Pres;
            if(f<0||f<=p.Last||f>p.SourceEnd||f<presentationClock||f/3<dualClock)
            {
                if(p.Gate){p.Gate=false;TotalT200Revokes++;}return RejectPresentation();
            }

            p.Last=f;presentationClock=f;
            if(!Time200 || !p.Gate || p.Queued || e.SpatialQueued || e.BodyPending)
            {
                if(p.Queued){p.Queued=false;presentationPending--;TotalT200Merged++;}
                if(p.Gate){p.Gate=false;TotalT200Revokes++;}
                TotalSampleBoxes++; return EnqueueLegacyPresentation(e,PresentationBody(p,f),f,p.V);
            }
            p.Queued = true;
            p.QueuedSafe = f < p.Due;
            p.CenterOnly = Narrow && p.QueuedSafe;
            if (p.CenterOnly)
                p.PendingBody.center = p.Origin.center + p.V * ((f - p.Start) / 60f);
            else
            {
                p.PendingBody = PresentationBody(p,f);
                TotalSampleBoxes++;
            }
            p.ExplicitFrame=observerFrameOpen;p.QueuedToken=publicationToken;
            presentationPending++;presentationDirty.Add(e);TotalT200BodyQueues++;return true;
        }

        private void FlushPresentation()
        {
            foreach(var e in presentationDirty)
            {
                var p=e.Pres;if(p==null||!p.Queued)continue;
                p.Queued=false;presentationPending--;
                bool same=p.Active && p.Gate && e.Alive && !e.SpatialQueued && !e.BodyPending &&
                    p.Generation==e.Generation && p.Session==observerSession && p.ARevision==e.FatRevision &&
                    p.CutVersion==e.InvalidationVersion && p.Last>=presentationClock && p.Last/3>=dualClock &&
                    p.ExplicitFrame==observerFrameOpen && p.QueuedToken==(observerFrameOpen?publicationToken:publicationToken-1);
                if(!same)
                {
                    if(p.Gate)TotalT200Revokes++;
                    p.Gate=false;EnqueueLegacyPresentation(e,p.Pending(),p.Last,p.V);continue;
                }
                if (p.CenterOnly && SameVector(e.Body.size,p.Origin.size))
                {
                    e.Body.center = p.PendingBody.center;
                    TotalCenterWrites++;
                }
                else e.Body = p.Pending();
                e.Motion=new PredictionMotion(p.Last/3,p.Last+1,p.V,PredictionInvalidation.None,true,p.Last,p.Last/3+1);
                e.LastBodyWasAuthority=true; if(dualClock<e.Motion.Tick)dualClock=e.Motion.Tick;
                RecordBodyWrite(e);if(observerCaptureBodyDirty)observerJournal.MarkBodyDirty(ObserverKey(e));LastPredictionEvents++;
                if(p.QueuedSafe){ TotalT200Skips++;continue; }
                TotalT200Due++;if(p.Branch==3)TotalT200DuePrefix++;else TotalT200DueFull++;
                p.Gate=false;
                // True actual exactly once. Future P never decides which new bins to enter.
                TotalT200ActualChecks++;
                if (!Contains(e.Fat, e.Body) && !TryExtendToDueActual(e))
                {
                    Reindex(e, MakeFat(e.Body));
                    RetireSpatialProofs(e);
                }
                if(p.SourceEnd-p.Last>=12)IssuePresentation(e,p.Last);
            }
            presentationDirty.Clear();
        }

        private void RetireSpatialProofs(Entry e)
        {
            e.Segment.Certified=e.Segment.EndpointProven=e.Segment.SingleR9Sample=false;
            e.HasDeferredCandidate=false; e.Green.Valid=e.Green.PendingFormalGrowth=false;
        }
        private void ResetPresentation()
        {
            presentationDirty.Clear();presentationPending=0;presentationClock=-1;
            TotalT200PlanBuilds=TotalT200InA=TotalT200GrowFull=TotalT200Prefix=TotalT200Fallbacks=
                TotalT200Skips=TotalT200Due=TotalT200Revokes=TotalT200ActualChecks=TotalT200IssueContains=
                TotalT200IssueRange=TotalT200MemberChecks=TotalT200NominalCoveredMembers=TotalT200RectangleProofPasses=TotalT200MetaGrowth=TotalT200DueActualMetaGrowth=TotalT200SignedFrames=
                TotalT200DueFull=TotalT200DuePrefix=TotalT200Merged=TotalT200BodyQueues=0;
        }
    }
}

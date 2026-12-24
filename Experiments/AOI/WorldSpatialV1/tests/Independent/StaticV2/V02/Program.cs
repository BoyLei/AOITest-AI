using System;
using System.Collections.Generic;
using System.Linq;
using WorldSpatial.V1.Contracts;
using WorldSpatial.V1.Ports;
using WorldSpatial.V1.StaticObservers;

namespace V02Independent
{
    /// <summary>由真实世界内部小闭矩形并集描述非矩形区域，输入变更时显式推进修订。</summary>
    internal sealed class PhysicalFootprint : IViewFootprint
    {
        private readonly double width;
        private ViewRect[] parts;
        private long version;
        public int Calls { get; private set; }
        public int VersionReads { get; private set; }
        public bool ThrowVersion { get; set; }
        public bool ThrowClassification { get; set; }

        public PhysicalFootprint(double width, long version, params (int X,int Z)[] cells)
        {
            this.width = width;
            this.version = version;
            parts = MakeParts(cells);
        }

        public long Version
        {
            get
            {
                VersionReads++;
                if (ThrowVersion)
                {
                    throw new InvalidOperationException("V02.version-fault");
                }
                return version;
            }
        }

        public void Revise(params (int X,int Z)[] cells)
        {
            version++;
            parts = MakeParts(cells);
        }

        private ViewRect[] MakeParts((int X,int Z)[] cells) =>
            cells.Select(cell => new ViewRect(cell.X*width+1,cell.Z*width+1,(cell.X+1)*width-1,(cell.Z+1)*width-1)).ToArray();

        public RegionCellRelation ClassifyCell(ViewRect cell)
        {
            Calls++;
            if (ThrowClassification)
            {
                throw new InvalidOperationException("V02.classifier-fault");
            }
            foreach (ViewRect part in parts)
            {
                if (cell.MaxX >= part.MinX && cell.MinX <= part.MaxX &&
                    cell.MaxZ >= part.MinZ && cell.MinZ <= part.MaxZ)
                {
                    return RegionCellRelation.Boundary;
                }
            }
            return RegionCellRelation.Outside;
        }
    }

    /// <summary>非作者真产品消费者，以显式格/独立几何构造期望，不使用产品输出为真值。</summary>
    internal static class Program
    {
        private static int count;
        private static CellKey Key((int X,int Z) cell) => new(IndexLayer.Static,cell.X,cell.Z);
        private static readonly (int X,int Z)[] universe =
            (from z in Enumerable.Range(-2,5) from x in Enumerable.Range(-2,5) select (X:x,Z:z)).ToArray();

        private static void Check(bool condition,string label)
        {
            if (!condition)
            {
                throw new InvalidOperationException(label);
            }
            count++;
            Console.WriteLine($"ASSERT {count:D4} {label}");
        }

        public static int Main(string[] args)
        {
            try
            {
                string mode = args.Length == 0 ? "all" : args[0];
                if (mode == "revision" || mode == "all")
                {
                    RevisionCase();
                }
                if (mode == "noop" || mode == "all")
                {
                    NoopCase();
                }
                if (mode == "all")
                {
                    foreach (double w in new[] {8.0,16.0})
                    {
                        FaultAndNoChange(w);
                        RepeatedTruth(w);
                    }
                }
                Console.WriteLine("PASS assertions=" + count);
                return 0;
            }
            catch (Exception ex)
            {
                Console.WriteLine("FAIL " + ex.Message);
                return 1;
            }
        }

        private static void RevisionCase()
        {
            double w=8;
            ViewRect box=new(1,1,3*w-1,w-1);
            PhysicalFootprint v=new(w,10,(0,0),(1,0));
            StaticSubscriptionBook book=new(w);
            List<StaticViewCellChange> changes=new();
            ViewSpec input=new(box,box,v,null);
            Check(book.TryUpdateView(input,changes),"revision.initial");
            Check(book.ViewRevision==1 && book.GetBand(Key((0,0)))==Zone.Visible && book.GetBand(Key((2,0)))==Zone.Preload,"revision.initial.truth");
            v.Revise((1,0),(2,0));
            Check(book.TryUpdateView(input,changes),"revision.revised.accepted");
            Check(book.ViewRevision==2 && changes.Count==2 &&
                changes.Any(x=>x.Cell==Key((0,0)) && x.Old==Zone.Visible && x.New==Zone.Preload) &&
                changes.Any(x=>x.Cell==Key((2,0)) && x.Old==Zone.Preload && x.New==Zone.Visible) &&
                book.GetBand(Key((0,0)))==Zone.Preload && book.GetBand(Key((2,0)))==Zone.Visible,
                "N-V02.rect-only.delta");
            Check(v.Calls==6,"revision.reclassified.real.cells");
            // Different footprint object with same version and same bounding rectangle; result changes.
            PhysicalFootprint replaced=new(w,11,(0,0));
            Check(book.TryUpdateView(input with { VisibleFootprint=replaced },changes),"revision.replaced.accepted");
            Check(book.ViewRevision==3 && changes.Count==3 && book.GetBand(Key((0,0)))==Zone.Visible &&
                book.GetBand(Key((1,0)))==Zone.Preload && book.GetBand(Key((2,0)))==Zone.Preload,"revision.new.instance.same.version");
        }

        private static void NoopCase()
        {
            PhysicalFootprint v=new(16,1,(-1,0),(0,0));
            PhysicalFootprint u=new(16,2,(-1,0),(0,0),(1,0));
            ViewRect box=new(-15,1,31,15);
            ViewSpec input=new(box,box,v,u);
            StaticSubscriptionBook book=new(16);
            List<StaticViewCellChange> changes=new();
            Check(book.TryUpdateView(input,changes),"noop.initial");
            int vc=v.Calls,uc=u.Calls;
            long revision=book.ViewRevision;
            changes.Add(new StaticViewCellChange(Key((0,0)),Zone.Hidden,Zone.Visible));
            Check(book.TryUpdateView(input,changes),"noop.repeated.accepted");
            Check(v.Calls==vc && u.Calls==uc,"N-V02.noop.classifications");
            Check(book.ViewRevision==revision && changes.Count==0,"noop.revision.and.clean.output");
        }

        private static void FaultAndNoChange(double w)
        {
            string p="w"+w;
            StaticSubscriptionBook book=new(w);
            List<StaticViewCellChange> changes=new(64);
            int cap=changes.Capacity;
            ViewRect same=new(1,1,2*w-1,w-1);
            PhysicalFootprint v=new(w,3,(0,0));
            PhysicalFootprint u=new(w,9,(1,0));
            ViewSpec view=new(same,same,v,u);
            Check(book.TryUpdateView(view,changes),p+".initial");
            Check(book.ViewRevision==1 && changes.Count==2,p+".initial.revision");
            Check(book.GetBand(Key((0,0)))==Zone.Visible && book.GetBand(Key((1,0)))==Zone.Preload,p+".initial.zones");
            v.Revise((0,0));
            Check(book.TryUpdateView(view,changes) && changes.Count==0 && book.ViewRevision==2,p+".new.version.same.cells");
            ViewSpec shifted=view with { Visible=new ViewRect(2,2,2*w-2,w-2) };
            Check(book.TryUpdateView(shifted,changes) && changes.Count==0 && book.ViewRevision==3,p+".rect.shift.same.cells");
            u.Revise((0,0),(1,0));
            Check(book.TryUpdateView(shifted,changes) && changes.Count==0 && book.ViewRevision==4,p+".preload.revision.same.exclusive.cells");
            u.Revise((0,0));
            Check(book.TryUpdateView(shifted,changes) && changes.Count==1 && changes[0].Cell==Key((1,0)) &&
                changes[0].Old==Zone.Preload && changes[0].New==Zone.Hidden && book.ViewRevision==5,p+".preload.revision.actual.remove");
            long stable=book.ViewRevision;
            int callsBefore=v.Calls;
            u.ThrowVersion=true;
            try
            {
                book.TryUpdateView(shifted,changes);
                throw new Exception("missing version fault");
            }
            catch(InvalidOperationException ex) when(ex.Message=="V02.version-fault")
            {
                Check(book.ViewRevision==stable && changes.Count==0 && v.Calls==callsBefore &&
                    book.GetBand(Key((0,0)))==Zone.Visible && book.GetBand(Key((1,0)))==Zone.Hidden,p+".version.fault.old.state");
            }
            u.ThrowVersion=false;
            v.Revise((1,0));
            u.Revise((0,0),(1,0));
            u.ThrowClassification=true;
            try
            {
                book.TryUpdateView(shifted,changes);
                throw new Exception("missing classification fault");
            }
            catch(InvalidOperationException ex) when(ex.Message=="V02.classifier-fault")
            {
                Check(book.ViewRevision==stable && changes.Count==0 && book.GetBand(Key((0,0)))==Zone.Visible &&
                    book.GetBand(Key((1,0)))==Zone.Hidden,p+".second.classification.fault.old.state");
            }
            u.ThrowClassification=false;
            Check(book.TryUpdateView(shifted,changes),p+".retry.accepted");
            Check(book.ViewRevision==stable+1 && changes.Count==2 && book.GetBand(Key((0,0)))==Zone.Preload &&
                book.GetBand(Key((1,0)))==Zone.Visible,p+".retry.exact.delta");
            stable=book.ViewRevision;
            ViewSpec malformed=shifted with { Preload=new ViewRect(5,5,1,1) };
            Check(!book.TryUpdateView(malformed,changes) && changes.Count==0 && book.ViewRevision==stable &&
                book.GetBand(Key((0,0)))==Zone.Preload && book.GetBand(Key((1,0)))==Zone.Visible,p+".invalid.second.old.state");
            Check(book.TryUpdateView(shifted,changes) && changes.Count==0 && book.ViewRevision==stable,p+".same_after_invalid.noop");
            try
            {
                book.TryUpdateView(shifted,null!);
                throw new Exception("missing null changes");
            }
            catch(ArgumentNullException)
            {
                Check(book.ViewRevision==stable,p+".null.arg.no.state");
            }
            Check(changes.Capacity==cap && book.GetBand(new CellKey(IndexLayer.Fine,1,0))==Zone.Hidden,p+".reuse.and.static.layer.only");
        }

        private static void RepeatedTruth(double width)
        {
            StaticSubscriptionBook book=new(width);
            ViewRect bounds=new(-2*width+1,-2*width+1,3*width-1,3*width-1);
            Random r=new(90210);
            List<StaticViewCellChange> changes=new(64);
            Dictionary<CellKey,Zone> old=new();
            var v=new PhysicalFootprint(width,0);
            var u=new PhysicalFootprint(width,0);
            ViewSpec view=new(bounds,bounds,v,u);
            for (int frame=0;frame<30;frame++)
            {
                (int X,int Z)[] actualV=universe.Where(cell=>r.Next(4)==0).ToArray();
                (int X,int Z)[] actualU=universe.Where(cell=>r.Next(3)==0).ToArray();
                v.Revise(actualV);
                u.Revise(actualU);
                Dictionary<CellKey,Zone> truth=new();
                foreach (var cell in actualU)
                {
                    truth[Key(cell)] = Zone.Preload;
                }
                foreach (var cell in actualV)
                {
                    truth[Key(cell)] = Zone.Visible;
                }
                string p=$"trace.{width}.{frame}";
                Check(book.TryUpdateView(view,changes),p+".accept");
                Check(book.ViewRevision==frame+1,p+".revision");
                var expected=new Dictionary<CellKey,(Zone Old,Zone New)>();
                foreach (var cell in universe)
                {
                    CellKey key=Key(cell);
                    Zone before=old.GetValueOrDefault(key,Zone.Hidden);
                    Zone after=truth.GetValueOrDefault(key,Zone.Hidden);
                    Check(book.GetBand(key)==after,p+".band."+cell);
                    if (before != after)
                    {
                        expected.Add(key,(before,after));
                    }
                }
                Check(changes.Count==expected.Count && changes.Select(x=>x.Cell).Distinct().Count()==changes.Count,p+".unique.diff");
                Check(changes.All(x=>expected.TryGetValue(x.Cell,out var z) && z==(x.Old,x.New)),p+".exact.diff");
                Check(book.VisibleCount==truth.Count(x=>x.Value==Zone.Visible) && book.PreloadOnlyCount==truth.Count(x=>x.Value==Zone.Preload),p+".counts");
                int vc=v.Calls, uc=u.Calls;
                Check(book.TryUpdateView(view,changes) && changes.Count==0 && book.ViewRevision==frame+1 &&
                    v.Calls==vc && u.Calls==uc,p+".unchanged.input");
                old=truth;
            }
        }
    }
}

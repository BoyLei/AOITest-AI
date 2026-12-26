using System;
using System.Collections.Generic;
using System.Linq;
using WorldSpatial.V1.Contracts;
using WorldSpatial.V1.Ports;
using WorldSpatial.V1.StaticObservers;

namespace V03Independent
{
    /// <summary>独立用物理小矩形并集表达视域，不使用产品反查作为真值。</summary>
    internal sealed class Footprint : IViewFootprint
    {
        private readonly double width;
        private ViewRect[] parts = Array.Empty<ViewRect>();
        private long version;
        public int Classifications { get; private set; }
        public bool FailVersion { get; set; }
        public bool FailClassification { get; set; }

        public Footprint(double width, IEnumerable<(int X, int Z)> cells)
        {
            this.width = width;
            Revise(cells);
        }

        public long Version
        {
            get
            {
                if (FailVersion)
                {
                    throw new InvalidOperationException("V03 version fault");
                }
                return version;
            }
        }

        public void Revise(IEnumerable<(int X, int Z)> cells)
        {
            version++;
            parts = cells.Select(c => new ViewRect((c.X + 0.2) * width, (c.Z + 0.2) * width,
                (c.X + 0.8) * width, (c.Z + 0.8) * width)).ToArray();
        }

        public RegionCellRelation ClassifyCell(ViewRect cell)
        {
            Classifications++;
            if (FailClassification)
            {
                throw new InvalidOperationException("V03 classification fault");
            }
            return parts.Any(part => part.MinX <= cell.MaxX && cell.MinX <= part.MaxX &&
                part.MinZ <= cell.MaxZ && cell.MinZ <= part.MaxZ) ? RegionCellRelation.Boundary : RegionCellRelation.Outside;
        }
    }

    /// <summary>可由用户侧输入完全独立推导的单观察者预期关注格。</summary>
    internal sealed class ExpectedView
    {
        public Footprint Visible { get; }
        public Footprint Preload { get; }
        public ViewSpec View { get; }
        public HashSet<(int X, int Z)> VisibleCells { get; private set; }
        public HashSet<(int X, int Z)> PreloadCells { get; private set; }

        public ExpectedView(double width, IEnumerable<(int X, int Z)> visible, IEnumerable<(int X, int Z)> preload)
        {
            VisibleCells = new(visible);
            PreloadCells = new(preload);
            Visible = new(width, VisibleCells);
            Preload = new(width, PreloadCells);
            ViewRect rect = new(-3 * width + 1, -2 * width + 1, 3 * width - 1, 3 * width - 1);
            View = new ViewSpec(rect, rect, Visible, Preload);
        }

        public void Revise(IEnumerable<(int X, int Z)> visible, IEnumerable<(int X, int Z)> preload)
        {
            VisibleCells = new(visible);
            PreloadCells = new(preload);
            Visible.Revise(VisibleCells);
            Preload.Revise(PreloadCells);
        }

        public Zone Band((int X, int Z) c) =>
            VisibleCells.Contains(c) ? Zone.Visible : PreloadCells.Contains(c) ? Zone.Preload : Zone.Hidden;
    }

    /// <summary>对实际静态目录及真实 V02 的独立功能 oracle；不创建世界、调度器、成员桶。</summary>
    internal static class Program
    {
        private static readonly WorldSession owner = new(31, 97);
        private static readonly (int X, int Z)[] grid = (from z in Enumerable.Range(-2, 5)
            from x in Enumerable.Range(-3, 6) select (X: x, Z: z)).ToArray();
        private static readonly ObserverHandle sentinel = new(new WorldSession(200, 300), 9, 1);
        private static int count;

        private static void Check(bool condition, string label)
        {
            if (!condition)
            {
                throw new InvalidOperationException(label);
            }
            count++;
            Console.WriteLine($"ASSERT {count:D5} {label}");
        }

        private static CellKey Key((int X, int Z) c) => new(IndexLayer.Static, c.X, c.Z);

        private static HashSet<ObserverHandle> Reverse(StaticObserverCellDirectory directory, (int X, int Z) c, string label)
        {
            List<ObserverHandle> result = new() { sentinel };
            int appended = directory.AppendCellObservers(Key(c), result);
            Check(result.Count == appended + 1 && result[0] == sentinel && result.Skip(1).Distinct().Count() == appended, label + ".append");
            return new HashSet<ObserverHandle>(result.Skip(1));
        }

        private static void Audit(StaticObserverCellDirectory directory, Dictionary<ObserverHandle, ExpectedView> truth, string label)
        {
            Check(directory.ObserverCount == truth.Count, label + ".observer-count");
            int watchedCells = 0;
            int entries = 0;
            foreach ((int X, int Z) c in grid)
            {
                HashSet<ObserverHandle> expected = new();
                foreach (KeyValuePair<ObserverHandle, ExpectedView> item in truth)
                {
                    Zone band = item.Value.Band(c);
                    Check(directory.TryGetBand(item.Key, Key(c), out Zone actual) && actual == band,
                        label + $".band.{item.Key.Slot}.{item.Key.Generation}.{c}");
                    if (band != Zone.Hidden)
                    {
                        expected.Add(item.Key);
                    }
                }
                Check(Reverse(directory, c, label + $".reverse.{c}").SetEquals(expected), label + $".membership.{c}");
                if (expected.Count != 0)
                {
                    watchedCells++;
                    entries += expected.Count;
                }
            }
            Check(directory.ReverseCellCount == watchedCells && directory.ReverseEntryCount == entries, label + ".reverse-counts");
            Check(directory.AppendCellObservers(new CellKey(IndexLayer.Fine, 0, 0), new List<ObserverHandle>()) == 0,
                label + ".fine-ignored");
            Check(directory.AppendCellObservers(Key((40, -40)), new List<ObserverHandle>()) == 0, label + ".far-empty");
        }

        private static ObserverHandle Register(StaticObserverCellDirectory directory, Dictionary<ObserverHandle, ExpectedView> expected,
            ExpectedView view, string label)
        {
            ObserverHandle handle = directory.RegisterObserver(view.View);
            Check(handle.Owner == directory.Owner && handle.Slot >= 0 && handle.Generation > 0 && expected.TryAdd(handle, view), label);
            return handle;
        }

        private static void Invalid(StaticObserverCellDirectory directory, ObserverHandle handle, ExpectedView irrelevant, string label)
        {
            int oldCalls = irrelevant.Visible.Classifications + irrelevant.Preload.Classifications;
            Check(directory.UpdateObserver(handle, irrelevant.View) == WriteStatus.InvalidHandle, label + ".update");
            Check(directory.UnregisterObserver(handle) == WriteStatus.InvalidHandle, label + ".unregister");
            Check(!directory.TryGetBand(handle, Key((0, 0)), out _), label + ".read");
            Check(irrelevant.Visible.Classifications + irrelevant.Preload.Classifications == oldCalls, label + ".not-classified");
        }

        private static void Noop(StaticObserverCellDirectory directory, ObserverHandle handle, ExpectedView view, string label)
        {
            int v = view.Visible.Classifications, u = view.Preload.Classifications;
            Check(directory.UpdateObserver(handle, view.View) == WriteStatus.Queued, label + ".accepted");
            Check(view.Visible.Classifications == v && view.Preload.Classifications == u, label + ".no-classifications");
        }

        private static void SharedAndLifecycle()
        {
            double w = 8;
            StaticObserverCellDirectory directory = new(owner, w);
            Dictionary<ObserverHandle, ExpectedView> known = new();
            ExpectedView va = new(w, new[] {(-3, -2), (0, 0)}, new[] {(1, 1)});
            ExpectedView vb = new(w, new[] {(0, 0), (2, 2)}, new[] {(-3, -2)});
            ExpectedView vc = new(w, new[] {(-1, 2)}, new[] {(0, 0)});
            ObserverHandle a = Register(directory, known, va, "P-V03.shared.register-a");
            ObserverHandle b = Register(directory, known, vb, "P-V03.shared.register-b");
            ObserverHandle c = Register(directory, known, vc, "P-V03.shared.register-c");
            Audit(directory, known, "P-V03.shared.initial");
            Check(Reverse(directory, (0, 0), "P-V03.shared-three").SetEquals(new[] {a,b,c}), "P-V03.shared.three");
            // Same watched set but actual Visible↔Preload reversal in one observer.
            va.Revise(new[] {(1, 1)}, new[] {(-3, -2), (0, 0)});
            Check(directory.UpdateObserver(a, va.View) == WriteStatus.Queued, "P-V03.shared.zone-flip");
            Audit(directory, known, "P-V03.shared.flipped");
            Noop(directory, a, va, "P-V03.shared.noop");
            va.Revise(new[] {(1,1)}, new[] {(-3, -2)}); // A leaves 0,0; B and C must remain.
            Check(directory.UpdateObserver(a, va.View) == WriteStatus.Queued, "P-V03.shared.departure");
            Check(Reverse(directory, (0,0), "P-V03.shared.departure").SetEquals(new[] {b,c}), "N-V03.SHARED_SURVIVORS");
            Audit(directory, known, "P-V03.shared.after-departure");
            Check(directory.UnregisterObserver(c) == WriteStatus.Queued, "P-V03.shared.remove-c");
            known.Remove(c);
            Check(!Reverse(directory, (-1,2), "P-V03.removed-singleton").Contains(c) &&
                Reverse(directory, (0,0), "P-V03.removed-shared").SetEquals(new[] {b}), "N-V03.NO_OLD_REVERSE");
            Audit(directory, known, "P-V03.shared.after-unregister");
            ExpectedView vd = new(w, new[] {(2,-2)}, new[] {(0,0)});
            ObserverHandle d = Register(directory, known, vd, "P-V03.shared.re-register");
            Check(d.Slot == c.Slot && d.Generation > c.Generation && d != c, "P-V03.new-generation");
            Invalid(directory, c, vd, "P-V03.old-generation");
            Invalid(directory, new ObserverHandle(owner, d.Slot, d.Generation+1), vd, "P-V03.future-generation");
            Invalid(directory, new ObserverHandle(new WorldSession(owner.WorldId, owner.SessionId+1),d.Slot,d.Generation),vd,"P-V03.foreign-session");
            Invalid(directory, new ObserverHandle(new WorldSession(owner.WorldId+1, owner.SessionId),d.Slot,d.Generation),vd,"P-V03.foreign-world");
            Invalid(directory, default, vd, "P-V03.default");
            Invalid(directory, new ObserverHandle(owner, -1, 1),vd,"P-V03.negative-slot");
            Invalid(directory, new ObserverHandle(owner, int.MaxValue, 1),vd,"P-V03.missing-slot");
            Audit(directory, known, "P-V03.shared.new-generation");
            // Local net registration/cancellation; outer Tick/version integration is outside V03.
            ExpectedView temporary = new(w, new[] {(-3,2), (0,0)}, new[] {(-2,2)});
            ObserverHandle t = Register(directory, known, temporary, "P-V03.net.register");
            Check(directory.UnregisterObserver(t) == WriteStatus.Queued, "P-V03.net.cancel");
            known.Remove(t);
            Invalid(directory, t, temporary, "P-V03.net.old");
            Audit(directory, known, "P-V03.net.no-residue");
        }

        private static void FaultsAndIsolation(double w)
        {
            string p = "P-V03.faults." + w;
            StaticObserverCellDirectory directory = new(owner,w);
            StaticObserverCellDirectory foreign = new(new WorldSession(owner.WorldId,owner.SessionId+1),w);
            Dictionary<ObserverHandle, ExpectedView> known = new();
            Dictionary<ObserverHandle, ExpectedView> other = new();
            ExpectedView aView = new(w, new[]{(-2,-2), (0,0)}, new[]{(2,1)});
            ExpectedView bView = new(w, new[]{(0,0), (1,1)}, new[]{(2,1)});
            ObserverHandle a = Register(directory,known,aView,p+".register-a");
            ObserverHandle b = Register(directory,known,bView,p+".register-b");
            ObserverHandle outside = Register(foreign,other,new ExpectedView(w,new[]{(0,0)},new[]{(-3,-2)}),p+".foreign");
            Invalid(directory,outside,aView,p+".other-directory");
            Invalid(foreign,a,bView,p+".other-directory-reverse");
            Audit(directory,known,p+".initial");
            Audit(foreign,other,p+".foreign-initial");
            ExpectedView failed = new(w, new[]{(2,2)},new[]{(-2,-2)});
            failed.Preload.FailVersion = true;
            try
            {
                directory.UpdateObserver(a,failed.View);
                Check(false,p+".version-not-reached");
            }
            catch (InvalidOperationException ex) when (ex.Message=="V03 version fault")
            {
                Check(true,p+".version-propagated");
            }
            Audit(directory,known,p+".version-keeps-old");
            failed.Preload.FailVersion = false;
            failed.Preload.FailClassification = true;
            try
            {
                directory.UpdateObserver(a,failed.View);
                Check(false,p+".classification-not-reached");
            }
            catch (InvalidOperationException ex) when (ex.Message=="V03 classification fault")
            {
                Check(failed.Visible.Classifications>0&&failed.Preload.Classifications>0,p+".classification-real-second");
            }
            Audit(directory,known,p+".classification-keeps-old");
            try
            {
                directory.RegisterObserver(failed.View);
                Check(false,p+".register-fault-not-reached");
            }
            catch (InvalidOperationException ex) when (ex.Message=="V03 classification fault")
            {
                Check(true,p+".register-fault-propagated");
            }
            Audit(directory,known,p+".register-failure-no-residue");
            ViewSpec malformed = failed.View with { Preload = new ViewRect(10,10,1,1), PreloadFootprint = null };
            Check(directory.UpdateObserver(a,malformed)==WriteStatus.InvalidInput,p+".invalid-update");
            Check(directory.RegisterObserver(malformed)==default,p+".invalid-register");
            Audit(directory,known,p+".invalid-keeps-old");
            failed.Preload.FailClassification = false;
            Check(directory.UpdateObserver(a,failed.View)==WriteStatus.Queued,p+".retry");
            known[a]=failed;
            Audit(directory,known,p+".retry-actual");
            Noop(directory,b,bView,p+".unchanged-neighbor");
            Check(directory.UnregisterObserver(b)==WriteStatus.Queued,p+".remove-b");
            known.Remove(b);
            ObserverHandle next = Register(directory,known,aView,p+".register-success-after-failures");
            Check(next.Slot==b.Slot&&next.Generation==b.Generation+1,p+".successful-generation");
            Audit(directory,known,p+".last");
            Audit(foreign,other,p+".foreign-unchanged");
        }

        private static void Trace(double width)
        {
            StaticObserverCellDirectory directory = new(owner,width);
            Dictionary<ObserverHandle, ExpectedView> truth = new();
            Random random = new(33021);
            List<ObserverHandle> retired = new();
            for(int tick=0; tick<45; tick++)
            {
                string label = $"P-V03.trace.{width}.{tick}";
                var visible = grid.Where(cell=>random.Next(5)==0).ToArray();
                var preload = grid.Where(cell=>random.Next(4)==0).ToArray();
                int move = random.Next(3);
                if(truth.Count==0 || (truth.Count<4 && move==0))
                {
                    Register(directory,truth,new ExpectedView(width,visible,preload),label+".register");
                }
                else
                {
                    ObserverHandle selected = truth.Keys.OrderBy(h=>h.Slot).ElementAt(random.Next(truth.Count));
                    if(move==1)
                    {
                        Check(directory.UnregisterObserver(selected)==WriteStatus.Queued,label+".unregister");
                        truth.Remove(selected);
                        retired.Add(selected);
                    }
                    else
                    {
                        ExpectedView view = new(width,visible,preload);
                        Check(directory.UpdateObserver(selected,view.View)==WriteStatus.Queued,label+".update");
                        truth[selected]=view;
                        Noop(directory,selected,view,label+".repeat");
                    }
                }
                Audit(directory,truth,label+".oracle");
            }
            ExpectedView dummy = new(width,Array.Empty<(int,int)>(),Array.Empty<(int,int)>());
            for(int i=0;i<retired.Count;i++)
            {
                Invalid(directory,retired[i],dummy,$"P-V03.trace.{width}.retired.{i}");
            }
            Audit(directory,truth,$"P-V03.trace.{width}.final");
        }

        private static void PureV02()
        {
            double w = 8;
            StaticSubscriptionBook book = new(w);
            ExpectedView view = new(w,new[]{(0,0)},new[]{(1,0)});
            List<StaticViewCellChange> changes = new();
            Check(book.TryUpdateView(view.View,changes) && book.ViewRevision==1 && changes.Count==2,"P-V03.v02.seed");
            view.Revise(new[]{(1,0)},new[]{(0,0)});
            Check(book.TryUpdateView(view.View,changes)&&book.ViewRevision==2&&changes.Count==2
                &&book.GetBand(Key((1,0)))==Zone.Visible&&book.GetBand(Key((0,0)))==Zone.Preload,"P-V03.v02.flip");
            int cv=view.Visible.Classifications,cu=view.Preload.Classifications;
            Check(book.TryUpdateView(view.View,changes)&&changes.Count==0&&book.ViewRevision==2
                &&view.Visible.Classifications==cv&&view.Preload.Classifications==cu,"P-V03.v02.noop");
        }

        public static int Main(string[] args)
        {
            try
            {
                string mode=args.Length==0?"all":args[0];
                if(args.Length>1 || (mode!="all" && mode!="lifecycle"))
                {
                    return 2;
                }
                SharedAndLifecycle();
                if(mode=="all")
                {
                    foreach(double w in new [] {8.0,16.0})
                    {
                        FaultsAndIsolation(w);
                        Trace(w);
                    }
                    PureV02();
                }
                Console.WriteLine("V03 PASS assertions="+count+"; worldInstances=0; providers=N/A");
                return 0;
            }
            catch(InvalidOperationException error)
            {
                Console.Error.WriteLine("V03 FAIL "+error.Message);
                return error.Message.StartsWith("N-V03.",StringComparison.Ordinal)?1:5;
            }
        }
    }
}

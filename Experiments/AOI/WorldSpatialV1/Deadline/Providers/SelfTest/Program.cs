using System;
using System.Collections.Generic;
using System.Reflection;
using System.Text;
using AOITest.Research.Deadlines;

namespace WorldSpatial.V1.Deadline.SelfTest
{
    /// <summary>
    /// A11 FishMMO 适配后端黑盒自测：以独立手写期望核对同刻、多轮与跨度、重排、取消、跨世界、停启旧票和积压，失败返回非零。
    /// </summary>
    internal static class Program
    {
        private static int checks;
        private static int groups;

        private static void Ok(bool condition, string label)
        {
            ++checks;
            if (!condition)
            {
                throw new InvalidOperationException("assertion failed: " + label);
            }
        }

        private static void Group(string name, Action run)
        {
            int before = checks;
            run();
            ++groups;
            Console.WriteLine(name + " PASS assertions=" + (checks - before));
        }

        private static int Main()
        {
            try
            {
                Group("provider identity and selection", ProviderSelection);
                Group("same tick / multi-round / rearm / stale ticket", SameTickAndMultiRound);
                Group("rearm / cancel / ready state / generations", RearmCancelAndLifecycle);
                Group("cross world / reset epoch / backlog / restart", CrossWorldResetBacklog);
                Group("long span / uint wrap / far-near tie", LongSpanAndWrap);
                Group("boundaries and negative controls", BoundariesAndNegatives);
                Group("exhaustion retirement", ExhaustionRetirement);
                Group("comparator negative control", ComparatorNegativeControl);
                Console.WriteLine("PASS groups=" + groups + ", assertions=" + checks);
                return 0;
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine("FAIL " + ex.GetType().Name + ": " + ex.Message);
                return 1;
            }
        }

        private static DeadlineOwner O(int slot, long generation = 1)
        {
            return new DeadlineOwner(slot, generation);
        }

        private static void AttemptDrain(IAoiDeadlineScheduler sched, DeadlineDue[] output, int offset, int length)
        {
            bool ignored;
            sched.DrainDue(output, offset, length, out ignored);
        }

        private static string Catch(Action work)
        {
            try
            {
                work();
                return "none";
            }
            catch (Exception ex)
            {
                return ex.GetType().Name;
            }
        }

        private static string FormatDue(DeadlineDue due)
        {
            return due.Owner.Slot + "/" + due.Owner.Generation + "@" + due.DueTick;
        }

        private static string DueItems(DeadlineDue[] buffer, int offset, int count)
        {
            StringBuilder builder = new StringBuilder();
            for (int i = 0; i < count; i++)
            {
                if (i > 0)
                {
                    builder.Append(',');
                }
                builder.Append(FormatDue(buffer[offset + i]));
            }
            return builder.ToString();
        }

        private static bool TranscriptsEqual(string[] left, string[] right)
        {
            if (left.Length != right.Length)
            {
                return false;
            }
            for (int i = 0; i < left.Length; i++)
            {
                if (!string.Equals(left[i], right[i], StringComparison.Ordinal))
                {
                    return false;
                }
            }
            return true;
        }

        private static void CheckScript(string label, Func<DeadlineProviderKind, string[]> script, string[] expected)
        {
            string[] actual = script(DeadlineProviderKind.FishMMO);
            Ok(TranscriptsEqual(expected, actual), label + ": fish != expected; actual=" + string.Join(" | ", actual));
        }

        private static void ProviderSelection()
        {
            Ok(DeadlineProviders.GetProviderId(DeadlineProviderKind.FishMMO) == "fishmmo-timerwheel-1155a0dee2f9", "fish provider id");
            Ok(DeadlineProviders.FishMMOProviderId == "fishmmo-timerwheel-1155a0dee2f9", "fish const");
            Ok(DeadlineProviders.FishMMOUpstreamCommit == "1155a0dee2f99be82fb358628c88f1bb4c280577", "fish upstream commit");
            Ok(DeadlineProviders.FishMMOSourceBlob == "a263d0aab5125448b72984ec1b4de9f0d4251091", "fish source blob");
            Ok(Catch(() => DeadlineProviders.GetProviderId((DeadlineProviderKind)0)) == "ArgumentOutOfRangeException", "retired provider id");
            Ok(Catch(() => DeadlineProviders.GetProviderId((DeadlineProviderKind)99)) == "ArgumentOutOfRangeException", "unknown provider id");
            Ok(Catch(() => DeadlineProviders.Create((DeadlineProviderKind)0, 1)) == "ArgumentOutOfRangeException", "retired provider create");
            Ok(Catch(() => DeadlineProviders.Create((DeadlineProviderKind)99, 1)) == "ArgumentOutOfRangeException", "unknown provider create");
            using (IAoiDeadlineScheduler fish = DeadlineProviders.Create(DeadlineProviderKind.FishMMO, 2))
            using (IAoiDeadlineScheduler direct = DeadlineProviders.CreateFishMMO(2))
            {
                Ok(fish.GetType().Name == "FishMMODeadlineScheduler", "fish type");
                Ok(direct.GetType().Name == "FishMMODeadlineScheduler", "fish direct type");
            }
            Ok(Catch(() => DeadlineProviders.CreateFishMMO(2, 0, 0)) == "ArgumentOutOfRangeException", "fish spokes low");
            Ok(Catch(() => DeadlineProviders.CreateFishMMO(2, 0, 65537)) == "ArgumentOutOfRangeException", "fish spokes high");
            Ok(Catch(() => DeadlineProviders.CreateFishMMO(0)) == "ArgumentOutOfRangeException", "fish capacity");
            Ok(Catch(() => DeadlineProviders.CreateFishMMO(1, -1)) == "ArgumentOutOfRangeException", "fish start");
            Ok(Catch(() => DeadlineProviders.Create(DeadlineProviderKind.FishMMO, 0)) == "ArgumentOutOfRangeException", "selected fish capacity");
            Ok(Catch(() => DeadlineProviders.Create(DeadlineProviderKind.FishMMO, 1, -1)) == "ArgumentOutOfRangeException", "selected fish start");
        }

        private static void SameTickAndMultiRound()
        {
            string[] expected = new string[]
            {
                "schedule O(1,1) due 3 ok=True issued=True",
                "schedule O(2,1) due 3 ok=True issued=True",
                "schedule O(3,1) due 1 ok=True issued=True",
                "reschedule O(1,1) to 3 ok=True changed=True",
                "stale cancel=False",
                "stale reschedule=False default=True",
                "advance 3 ok",
                "same tick advance ok",
                "drain n=1 more=True items=3/1@1",
                "drain partial offset n=1 more=True items=2/1@3",
                "drain final n=1 more=False items=1/1@3 latest=True",
                "advance 7 ok",
                "drain n=0 more=False items=",
                "advance 10 ok",
                "drain n=1 more=False items=4/1@10 latest=True"
            };
            CheckScript("same tick/multi-round", SameTickScript, expected);
        }

        private static string[] SameTickScript(DeadlineProviderKind kind)
        {
            List<string> log = new List<string>();
            using (IAoiDeadlineScheduler sched = DeadlineProviders.Create(kind, 8, 0, 4))
            {
                DeadlineTicket t1;
                DeadlineTicket t2;
                DeadlineTicket t3;
                bool ok1 = sched.TrySchedule(O(1), 3, out t1);
                log.Add("schedule O(1,1) due 3 ok=" + ok1 + " issued=" + t1.IsIssued);
                bool ok2 = sched.TrySchedule(O(2), 3, out t2);
                log.Add("schedule O(2,1) due 3 ok=" + ok2 + " issued=" + t2.IsIssued);
                bool ok3 = sched.TrySchedule(O(3), 1, out t3);
                log.Add("schedule O(3,1) due 1 ok=" + ok3 + " issued=" + t3.IsIssued);
                DeadlineTicket replacement;
                bool rearm = sched.TryReschedule(t1, 3, out replacement);
                log.Add("reschedule O(1,1) to 3 ok=" + rearm + " changed=" + (replacement != t1));
                Ok(ok1 && ok2 && ok3 && rearm && replacement != t1, "arm and rearm");
                log.Add("stale cancel=" + sched.TryCancel(t1));
                DeadlineTicket staleRearm;
                log.Add("stale reschedule=" + sched.TryReschedule(t1, 7, out staleRearm) + " default=" + !staleRearm.IsIssued);
                Ok(!staleRearm.IsIssued, "failed stale rearm returns default");
                sched.AdvanceTo(3);
                log.Add("advance 3 ok");
                sched.AdvanceTo(3);
                log.Add("same tick advance ok");
                DeadlineDue[] buffer = new DeadlineDue[4];
                bool more;
                int n1 = sched.DrainDue(buffer, 0, 1, out more);
                log.Add("drain n=" + n1 + " more=" + more + " items=" + DueItems(buffer, 0, n1));
                Ok(n1 == 1 && more && buffer[0].Owner == O(3) && buffer[0].DueTick == 1, "first due by deadline");
                int n2 = sched.DrainDue(buffer, 2, 1, out more);
                log.Add("drain partial offset n=" + n2 + " more=" + more + " items=" + DueItems(buffer, 2, n2));
                Ok(n2 == 1 && more && buffer[2].Owner == O(2) && buffer[2].DueTick == 3, "second due by admission order");
                int n3 = sched.DrainDue(buffer, 0, 4, out more);
                log.Add("drain final n=" + n3 + " more=" + more + " items=" + DueItems(buffer, 0, n3) + " latest=" + (buffer[0].Ticket == replacement));
                Ok(n3 == 1 && !more && buffer[0].Owner == O(1) && buffer[0].Ticket == replacement, "rearmed receipt delivered");
                sched.AdvanceTo(7);
                log.Add("advance 7 ok");
                int n4 = sched.DrainDue(buffer, 0, 4, out more);
                log.Add("drain n=" + n4 + " more=" + more + " items=" + DueItems(buffer, 0, n4));
                Ok(n4 == 0 && !more, "nothing due at intermediate tick");
                DeadlineTicket t4;
                Ok(sched.TrySchedule(O(4), 10, out t4), "arm multi-round");
                sched.AdvanceTo(10);
                log.Add("advance 10 ok");
                int n5 = sched.DrainDue(buffer, 0, 4, out more);
                log.Add("drain n=" + n5 + " more=" + more + " items=" + DueItems(buffer, 0, n5) + " latest=" + (buffer[0].Ticket == t4));
                Ok(n5 == 1 && !more && buffer[0].Ticket == t4 && buffer[0].DueTick == 10, "multi-round delivery");
            }
            return log.ToArray();
        }

        private static void RearmCancelAndLifecycle()
        {
            string[] expected = new string[]
            {
                "arm O(1,1)@5=True",
                "arm O(2,1)@9=True",
                "cancel armed=True",
                "cancel again=False",
                "reschedule O(2,1) to 4 ok=True changed=True",
                "cancel stale=False",
                "cancel replacement=True",
                "rearm same owner due4=True newTicket=True",
                "arm O(3,1)@6=True",
                "advance 4 ok",
                "drain n=1 more=False items=1/1@4 latest=True",
                "advance 6 ok",
                "cancel ready=True",
                "drain n=0 more=False items=",
                "arm O(4,1)@8=True",
                "arm O(5,1)@8=True",
                "advance 8 ok",
                "reschedule ready to 11 ok=True changed=True",
                "drain n=1 more=False items=5/1@8 latest=True",
                "cancel rescheduled=True",
                "drain n=0 more=False items=",
                "arm old gen O(1,1)@15=True",
                "advance 15 ok",
                "drain n=1 more=False items=1/1@15 latest=True",
                "arm new gen O(1,2)@18=True",
                "old gen cancel=False",
                "old gen reschedule=False default=True",
                "advance 18 ok",
                "drain n=1 more=False items=1/2@18 latest=True",
                "consumed cancel=False",
                "arm O(8,1)@21=True",
                "arm O(8,2)@21=True",
                "cancel older generation=True",
                "advance 21 ok",
                "drain n=1 more=False items=8/2@21 latest=True"
            };
            CheckScript("rearm/cancel/generation", RearmCancelScript, expected);
        }

        private static string[] RearmCancelScript(DeadlineProviderKind kind)
        {
            List<string> log = new List<string>();
            using (IAoiDeadlineScheduler sched = DeadlineProviders.Create(kind, 8, 0, 4))
            {
                DeadlineDue[] buffer = new DeadlineDue[8];
                bool more;
                DeadlineTicket t1;
                bool ok1 = sched.TrySchedule(O(1), 5, out t1);
                log.Add("arm O(1,1)@5=" + ok1);
                DeadlineTicket t2;
                bool ok2 = sched.TrySchedule(O(2), 9, out t2);
                log.Add("arm O(2,1)@9=" + ok2);
                log.Add("cancel armed=" + sched.TryCancel(t1));
                log.Add("cancel again=" + sched.TryCancel(t1));
                DeadlineTicket b2;
                bool okResched = sched.TryReschedule(t2, 4, out b2);
                log.Add("reschedule O(2,1) to 4 ok=" + okResched + " changed=" + (b2 != t2));
                log.Add("cancel stale=" + sched.TryCancel(t2));
                log.Add("cancel replacement=" + sched.TryCancel(b2));
                DeadlineTicket c;
                bool okC = sched.TrySchedule(O(1), 4, out c);
                log.Add("rearm same owner due4=" + okC + " newTicket=" + (c != t1));
                DeadlineTicket d;
                bool okD = sched.TrySchedule(O(3), 6, out d);
                log.Add("arm O(3,1)@6=" + okD);
                Ok(ok1 && ok2 && okResched && okC && okD, "arm/cancel/rearm setup");
                sched.AdvanceTo(4);
                log.Add("advance 4 ok");
                int n1 = sched.DrainDue(buffer, 0, 8, out more);
                log.Add("drain n=" + n1 + " more=" + more + " items=" + DueItems(buffer, 0, n1) + " latest=" + (buffer[0].Ticket == c));
                Ok(n1 == 1 && !more, "only reused slot ticket due at 4");
                sched.AdvanceTo(6);
                log.Add("advance 6 ok");
                log.Add("cancel ready=" + sched.TryCancel(d));
                int n2 = sched.DrainDue(buffer, 0, 8, out more);
                log.Add("drain n=" + n2 + " more=" + more + " items=" + DueItems(buffer, 0, n2));
                DeadlineTicket e;
                bool okE = sched.TrySchedule(O(4), 8, out e);
                log.Add("arm O(4,1)@8=" + okE);
                DeadlineTicket f;
                bool okF = sched.TrySchedule(O(5), 8, out f);
                log.Add("arm O(5,1)@8=" + okF);
                sched.AdvanceTo(8);
                log.Add("advance 8 ok");
                DeadlineTicket e2;
                bool okE2 = sched.TryReschedule(e, 11, out e2);
                log.Add("reschedule ready to 11 ok=" + okE2 + " changed=" + (e2 != e));
                int n3 = sched.DrainDue(buffer, 0, 8, out more);
                log.Add("drain n=" + n3 + " more=" + more + " items=" + DueItems(buffer, 0, n3) + " latest=" + (buffer[0].Ticket == f));
                Ok(n3 == 1 && !more, "rescheduled item leaves current tick");
                log.Add("cancel rescheduled=" + sched.TryCancel(e2));
                int n4 = sched.DrainDue(buffer, 0, 8, out more);
                log.Add("drain n=" + n4 + " more=" + more + " items=" + DueItems(buffer, 0, n4));
                DeadlineTicket oldGen;
                bool okOld = sched.TrySchedule(O(1, 1), 15, out oldGen);
                log.Add("arm old gen O(1,1)@15=" + okOld);
                sched.AdvanceTo(15);
                log.Add("advance 15 ok");
                int n5 = sched.DrainDue(buffer, 0, 8, out more);
                log.Add("drain n=" + n5 + " more=" + more + " items=" + DueItems(buffer, 0, n5) + " latest=" + (buffer[0].Ticket == oldGen));
                DeadlineTicket newGen;
                bool okNew = sched.TrySchedule(O(1, 2), 18, out newGen);
                log.Add("arm new gen O(1,2)@18=" + okNew);
                log.Add("old gen cancel=" + sched.TryCancel(oldGen));
                DeadlineTicket oldRearm;
                log.Add("old gen reschedule=" + sched.TryReschedule(oldGen, 19, out oldRearm) + " default=" + !oldRearm.IsIssued);
                sched.AdvanceTo(18);
                log.Add("advance 18 ok");
                int n6 = sched.DrainDue(buffer, 0, 8, out more);
                log.Add("drain n=" + n6 + " more=" + more + " items=" + DueItems(buffer, 0, n6) + " latest=" + (buffer[0].Ticket == newGen));
                log.Add("consumed cancel=" + sched.TryCancel(newGen));
                DeadlineTicket p;
                bool okP = sched.TrySchedule(O(8, 1), 21, out p);
                log.Add("arm O(8,1)@21=" + okP);
                DeadlineTicket q;
                bool okQ = sched.TrySchedule(O(8, 2), 21, out q);
                log.Add("arm O(8,2)@21=" + okQ);
                log.Add("cancel older generation=" + sched.TryCancel(p));
                sched.AdvanceTo(21);
                log.Add("advance 21 ok");
                int n7 = sched.DrainDue(buffer, 0, 8, out more);
                log.Add("drain n=" + n7 + " more=" + more + " items=" + DueItems(buffer, 0, n7) + " latest=" + (buffer[0].Ticket == q));
                Ok(n7 == 1 && !more && buffer[0].Owner == O(8, 2), "new generation survives older cancel");
            }
            return log.ToArray();
        }

        private static void CrossWorldResetBacklog()
        {
            string[] expected = new string[]
            {
                "world arm both=True",
                "world tickets differ=True",
                "cross cancel=False",
                "cross reschedule=False default=True",
                "duplicate owner=False",
                "world a advance 9 ok",
                "world a drain n=1 more=False items=7/1@9 latest=True",
                "world b advance 9 ok",
                "world b drain n=1 more=False items=7/1@9 latest=True",
                "world b arm after=True",
                "restart reset now=2",
                "old cancel after reset=False",
                "old reschedule after reset=False default=True",
                "schedule due at now=False",
                "schedule after reset=True changed=True",
                "old cancel still=False",
                "restart advance 5 ok",
                "restart drain n=1 more=False items=1/1@5 latest=True",
                "world b advance 12 ok",
                "world b drain n=1 more=False items=2/1@12 latest=True",
                "backlog armed all=True",
                "backlog advance 10 ok",
                "backlog same tick ok",
                "backlog blocked=InvalidOperationException now=10",
                "backlog drain1 n=2 more=True items=1/1@4,2/1@4 latest=True",
                "backlog cancel ready=True",
                "backlog drain2 n=1 more=True items=4/1@7 latest=True",
                "backlog drain3 n=1 more=False items=5/1@7 latest=True",
                "backlog consumed cancel=False",
                "stopstart armed all=True",
                "stopstart advance 2 ok",
                "stopstart partial n=1 more=True items=1/1@2 latest=True",
                "stopstart reset now=5",
                "stopstart old backlog cancel=False",
                "stopstart drain after reset n=0 more=False items=",
                "stopstart new arm=True",
                "stopstart advance 6 ok",
                "stopstart drain n=1 more=False items=1/1@6 latest=True"
            };
            CheckScript("cross-world/reset/backlog", CrossWorldScript, expected);
        }

        private static string[] CrossWorldScript(DeadlineProviderKind kind)
        {
            List<string> log = new List<string>();
            using (IAoiDeadlineScheduler a = DeadlineProviders.Create(kind, 3, 0, 4))
            using (IAoiDeadlineScheduler b = DeadlineProviders.Create(kind, 3, 0, 4))
            {
                DeadlineTicket x;
                DeadlineTicket y;
                bool okX = a.TrySchedule(O(7), 9, out x);
                bool okY = b.TrySchedule(O(7), 9, out y);
                log.Add("world arm both=" + (okX && okY));
                log.Add("world tickets differ=" + (x != y));
                log.Add("cross cancel=" + b.TryCancel(x));
                DeadlineTicket crossRearm;
                log.Add("cross reschedule=" + a.TryReschedule(y, 12, out crossRearm) + " default=" + !crossRearm.IsIssued);
                DeadlineTicket duplicate;
                log.Add("duplicate owner=" + a.TrySchedule(O(7), 5, out duplicate));
                DeadlineDue[] buffer = new DeadlineDue[8];
                bool more;
                a.AdvanceTo(9);
                log.Add("world a advance 9 ok");
                int na = a.DrainDue(buffer, 0, 8, out more);
                log.Add("world a drain n=" + na + " more=" + more + " items=" + DueItems(buffer, 0, na) + " latest=" + (buffer[0].Ticket == x));
                b.AdvanceTo(9);
                log.Add("world b advance 9 ok");
                int nb = b.DrainDue(buffer, 0, 8, out more);
                log.Add("world b drain n=" + nb + " more=" + more + " items=" + DueItems(buffer, 0, nb) + " latest=" + (buffer[0].Ticket == y));
                Ok(na == 1 && nb == 1 && !more && x != y, "world isolation");
                DeadlineTicket worldTicket;
                bool okWorld = b.TrySchedule(O(2), 12, out worldTicket);
                log.Add("world b arm after=" + okWorld);
                Ok(okWorld, "arm world b after drain");
                using (IAoiDeadlineScheduler c = DeadlineProviders.Create(kind, 3, 0, 4))
                {
                    DeadlineTicket oldTicket;
                    Ok(c.TrySchedule(O(1), 6, out oldTicket), "arm before reset");
                    c.Reset(2);
                    log.Add("restart reset now=" + c.NowTick);
                    log.Add("old cancel after reset=" + c.TryCancel(oldTicket));
                    DeadlineTicket resetRearm;
                    log.Add("old reschedule after reset=" + c.TryReschedule(oldTicket, 5, out resetRearm) + " default=" + !resetRearm.IsIssued);
                    DeadlineTicket atNow;
                    log.Add("schedule due at now=" + c.TrySchedule(O(1), 2, out atNow));
                    DeadlineTicket fresh;
                    bool okFresh = c.TrySchedule(O(1), 5, out fresh);
                    log.Add("schedule after reset=" + okFresh + " changed=" + (fresh != oldTicket));
                    log.Add("old cancel still=" + c.TryCancel(oldTicket));
                    c.AdvanceTo(5);
                    log.Add("restart advance 5 ok");
                    int nf = c.DrainDue(buffer, 0, 8, out more);
                    log.Add("restart drain n=" + nf + " more=" + more + " items=" + DueItems(buffer, 0, nf) + " latest=" + (buffer[0].Ticket == fresh));
                    Ok(nf == 1 && !more && buffer[0].Ticket == fresh, "fresh ticket after reset");
                }
                b.AdvanceTo(12);
                log.Add("world b advance 12 ok");
                int nw = b.DrainDue(buffer, 0, 8, out more);
                log.Add("world b drain n=" + nw + " more=" + more + " items=" + DueItems(buffer, 0, nw) + " latest=" + (buffer[0].Ticket == worldTicket));
                Ok(nw == 1 && !more, "other world intact after reset");
            }
            using (IAoiDeadlineScheduler d = DeadlineProviders.Create(kind, 5, 0, 4))
            {
                DeadlineDue[] buffer = new DeadlineDue[8];
                bool more;
                DeadlineTicket t1 = default(DeadlineTicket);
                DeadlineTicket t2 = default(DeadlineTicket);
                DeadlineTicket t3 = default(DeadlineTicket);
                DeadlineTicket t4 = default(DeadlineTicket);
                DeadlineTicket t5 = default(DeadlineTicket);
                bool all = d.TrySchedule(O(1), 4, out t1)
                    && d.TrySchedule(O(2), 4, out t2)
                    && d.TrySchedule(O(3), 4, out t3)
                    && d.TrySchedule(O(4), 7, out t4)
                    && d.TrySchedule(O(5), 7, out t5);
                log.Add("backlog armed all=" + all);
                d.AdvanceTo(10);
                log.Add("backlog advance 10 ok");
                d.AdvanceTo(10);
                log.Add("backlog same tick ok");
                log.Add("backlog blocked=" + Catch(() => d.AdvanceTo(11)) + " now=" + d.NowTick);
                int n1 = d.DrainDue(buffer, 0, 2, out more);
                log.Add("backlog drain1 n=" + n1 + " more=" + more + " items=" + DueItems(buffer, 0, n1) + " latest=" + (buffer[0].Ticket == t1 && buffer[1].Ticket == t2));
                log.Add("backlog cancel ready=" + d.TryCancel(t3));
                int n2 = d.DrainDue(buffer, 0, 1, out more);
                log.Add("backlog drain2 n=" + n2 + " more=" + more + " items=" + DueItems(buffer, 0, n2) + " latest=" + (buffer[0].Ticket == t4));
                int n3 = d.DrainDue(buffer, 0, 1, out more);
                log.Add("backlog drain3 n=" + n3 + " more=" + more + " items=" + DueItems(buffer, 0, n3) + " latest=" + (buffer[0].Ticket == t5));
                log.Add("backlog consumed cancel=" + d.TryCancel(t4));
                Ok(n1 == 2 && n2 == 1 && n3 == 1, "backlog partial drain");
            }
            using (IAoiDeadlineScheduler e = DeadlineProviders.Create(kind, 4, 0, 4))
            {
                DeadlineDue[] buffer = new DeadlineDue[8];
                bool more;
                DeadlineTicket p1 = default(DeadlineTicket);
                DeadlineTicket p2 = default(DeadlineTicket);
                DeadlineTicket p3 = default(DeadlineTicket);
                DeadlineTicket p4 = default(DeadlineTicket);
                bool all = e.TrySchedule(O(1), 2, out p1)
                    && e.TrySchedule(O(2), 2, out p2)
                    && e.TrySchedule(O(3), 2, out p3)
                    && e.TrySchedule(O(4), 2, out p4);
                log.Add("stopstart armed all=" + all);
                e.AdvanceTo(2);
                log.Add("stopstart advance 2 ok");
                int n1 = e.DrainDue(buffer, 0, 1, out more);
                log.Add("stopstart partial n=" + n1 + " more=" + more + " items=" + DueItems(buffer, 0, n1) + " latest=" + (buffer[0].Ticket == p1));
                e.Reset(5);
                log.Add("stopstart reset now=" + e.NowTick);
                log.Add("stopstart old backlog cancel=" + e.TryCancel(p2));
                int n2 = e.DrainDue(buffer, 0, 8, out more);
                log.Add("stopstart drain after reset n=" + n2 + " more=" + more + " items=" + DueItems(buffer, 0, n2));
                DeadlineTicket fresh;
                bool okFresh = e.TrySchedule(O(1), 6, out fresh);
                log.Add("stopstart new arm=" + okFresh);
                e.AdvanceTo(6);
                log.Add("stopstart advance 6 ok");
                int n3 = e.DrainDue(buffer, 0, 8, out more);
                log.Add("stopstart drain n=" + n3 + " more=" + more + " items=" + DueItems(buffer, 0, n3) + " latest=" + (buffer[0].Ticket == fresh));
                Ok(n1 == 1 && n2 == 0 && n3 == 1, "restart invalidates undrained backlog");
            }
            return log.ToArray();
        }

        private static void LongSpanAndWrap()
        {
            long intMax = int.MaxValue;
            long tie = intMax + 100;
            long longMax = long.MaxValue;
            string[] spanExpected = new string[]
            {
                "arm all=True",
                "advance 10 ok",
                "drain n=1 more=False items=1/1@5 latest=True",
                "advance intMax+50 ok",
                "drain n=0 more=False items=",
                "advance tie ok",
                "drain n=1 more=False items=2/1@" + tie + " latest=True",
                "advance longMax ok",
                "drain n=1 more=False items=3/1@" + longMax + " latest=True"
            };
            CheckScript("long span", LongSpanScript, spanExpected);

            long start = (long)uint.MaxValue - 2;
            string[] wrapExpected = new string[]
            {
                "wrap arm both=True",
                "advance start+3 ok",
                "drain n=1 more=False items=2/1@" + (start + 1) + " latest=True",
                "advance start+5 ok",
                "drain n=1 more=False items=1/1@" + (start + 5) + " latest=True"
            };
            CheckScript("uint wrap", kind => WrapScript(kind, start), wrapExpected);

            string[] tieExpected = new string[]
            {
                "tie arm far=True",
                "advance 100 ok",
                "tie arm near=True",
                "advance tie ok",
                "drain n=2 more=False items=1/1@" + tie + ",2/1@" + tie + " latest=True"
            };
            CheckScript("far near tie", kind => TieScript(kind, tie), tieExpected);
        }

        private static string[] LongSpanScript(DeadlineProviderKind kind)
        {
            long intMax = int.MaxValue;
            long tie = intMax + 100;
            List<string> log = new List<string>();
            using (IAoiDeadlineScheduler sched = DeadlineProviders.Create(kind, 4, 0, 4))
            {
                DeadlineDue[] buffer = new DeadlineDue[4];
                bool more;
                DeadlineTicket t1 = default(DeadlineTicket);
                DeadlineTicket t2 = default(DeadlineTicket);
                DeadlineTicket t3 = default(DeadlineTicket);
                bool all = sched.TrySchedule(O(1), 5, out t1)
                    && sched.TrySchedule(O(2), tie, out t2)
                    && sched.TrySchedule(O(3), long.MaxValue, out t3);
                log.Add("arm all=" + all);
                sched.AdvanceTo(10);
                log.Add("advance 10 ok");
                int n1 = sched.DrainDue(buffer, 0, 4, out more);
                log.Add("drain n=" + n1 + " more=" + more + " items=" + DueItems(buffer, 0, n1) + " latest=" + (buffer[0].Ticket == t1));
                sched.AdvanceTo(intMax + 50);
                log.Add("advance intMax+50 ok");
                int n2 = sched.DrainDue(buffer, 0, 4, out more);
                log.Add("drain n=" + n2 + " more=" + more + " items=" + DueItems(buffer, 0, n2));
                sched.AdvanceTo(tie);
                log.Add("advance tie ok");
                int n3 = sched.DrainDue(buffer, 0, 4, out more);
                log.Add("drain n=" + n3 + " more=" + more + " items=" + DueItems(buffer, 0, n3) + " latest=" + (buffer[0].Ticket == t2));
                sched.AdvanceTo(long.MaxValue);
                log.Add("advance longMax ok");
                int n4 = sched.DrainDue(buffer, 0, 4, out more);
                log.Add("drain n=" + n4 + " more=" + more + " items=" + DueItems(buffer, 0, n4) + " latest=" + (buffer[0].Ticket == t3));
                Ok(n1 == 1 && n2 == 0 && n3 == 1 && n4 == 1, "long span delivery");
            }
            return log.ToArray();
        }

        private static string[] WrapScript(DeadlineProviderKind kind, long start)
        {
            List<string> log = new List<string>();
            using (IAoiDeadlineScheduler sched = DeadlineProviders.Create(kind, 4, start, 4))
            {
                DeadlineDue[] buffer = new DeadlineDue[4];
                bool more;
                DeadlineTicket t1 = default(DeadlineTicket);
                DeadlineTicket t2 = default(DeadlineTicket);
                bool both = sched.TrySchedule(O(1), start + 5, out t1)
                    && sched.TrySchedule(O(2), start + 1, out t2);
                log.Add("wrap arm both=" + both);
                sched.AdvanceTo(start + 3);
                log.Add("advance start+3 ok");
                int n1 = sched.DrainDue(buffer, 0, 4, out more);
                log.Add("drain n=" + n1 + " more=" + more + " items=" + DueItems(buffer, 0, n1) + " latest=" + (buffer[0].Ticket == t2));
                sched.AdvanceTo(start + 5);
                log.Add("advance start+5 ok");
                int n2 = sched.DrainDue(buffer, 0, 4, out more);
                log.Add("drain n=" + n2 + " more=" + more + " items=" + DueItems(buffer, 0, n2) + " latest=" + (buffer[0].Ticket == t1));
                Ok(n1 == 1 && n2 == 1 && !more, "uint wrap delivery");
            }
            return log.ToArray();
        }

        private static string[] TieScript(DeadlineProviderKind kind, long tie)
        {
            List<string> log = new List<string>();
            using (IAoiDeadlineScheduler sched = DeadlineProviders.Create(kind, 4, 0, 4))
            {
                DeadlineDue[] buffer = new DeadlineDue[4];
                bool more;
                DeadlineTicket t1;
                bool okFar = sched.TrySchedule(O(1), tie, out t1);
                log.Add("tie arm far=" + okFar);
                sched.AdvanceTo(100);
                log.Add("advance 100 ok");
                DeadlineTicket t2;
                bool okNear = sched.TrySchedule(O(2), tie, out t2);
                log.Add("tie arm near=" + okNear);
                sched.AdvanceTo(tie);
                log.Add("advance tie ok");
                int n = sched.DrainDue(buffer, 0, 4, out more);
                log.Add("drain n=" + n + " more=" + more + " items=" + DueItems(buffer, 0, n) + " latest=" + (buffer[0].Ticket == t1 && buffer[1].Ticket == t2));
                Ok(okFar && okNear && n == 2 && !more, "far and near tie delivery");
            }
            return log.ToArray();
        }

        private static void BoundariesAndNegatives()
        {
            string[] expected = new string[]
            {
                "capacity0=ArgumentOutOfRangeException",
                "startNeg=ArgumentOutOfRangeException",
                "invalidOwnerSlot=False default=True",
                "invalidOwnerGen=False default=True",
                "dueNow=False",
                "dueNeg=False",
                "arm first=True issued=True",
                "duplicateOwner=False default=True",
                "arm second=True",
                "thirdTicket=True issued=True",
                "rescheduleDueNow=False default=True",
                "cancelDefault=False",
                "drainNull=ArgumentNullException",
                "drainZero=ArgumentOutOfRangeException",
                "drainNegOffset=ArgumentOutOfRangeException",
                "drainOverflow=ArgumentOutOfRangeException",
                "drainHugeOffset=ArgumentOutOfRangeException",
                "advanceNeg=ArgumentOutOfRangeException now=0",
                "advance 5 ok",
                "drain n=0 more=False",
                "advanceBlocked=InvalidOperationException now=10",
                "drain n=1 more=False items=1/1@10 latest=True",
                "drain n=1 more=False items=2/1@11 latest=True",
                "same tick ok",
                "advance 12 ok",
                "drain n=1 more=False items=3/1@12 latest=True",
                "disposed schedule=False default=True",
                "disposed rearm=False default=True",
                "disposed cancel=False",
                "disposed advance=ObjectDisposedException",
                "disposed drain=ObjectDisposedException",
                "disposed reset=ObjectDisposedException",
                "disposed dispose2=none",
                "resetNegative=ArgumentOutOfRangeException",
                "reset after drain ok",
                "reset old cancel=False",
                "reset arm=True changed=True",
                "reset drain n=1 items=1/1@1 latest=True"
            };
            CheckScript("boundaries/negatives", BoundariesScript, expected);
        }

        private static string[] BoundariesScript(DeadlineProviderKind kind)
        {
            List<string> log = new List<string>();
            log.Add("capacity0=" + Catch(() => DeadlineProviders.Create(kind, 0, 0, 4)));
            log.Add("startNeg=" + Catch(() => DeadlineProviders.Create(kind, 2, -1, 4)));
            using (IAoiDeadlineScheduler sched = DeadlineProviders.Create(kind, 2, 0, 4))
            {
                DeadlineTicket ticket;
                log.Add("invalidOwnerSlot=" + sched.TrySchedule(O(-1), 1, out ticket) + " default=" + !ticket.IsIssued);
                log.Add("invalidOwnerGen=" + sched.TrySchedule(O(1, 0), 10, out ticket) + " default=" + !ticket.IsIssued);
                log.Add("dueNow=" + sched.TrySchedule(O(1), 0, out ticket));
                log.Add("dueNeg=" + sched.TrySchedule(O(1), -5, out ticket));
                DeadlineTicket t1;
                bool ok1 = sched.TrySchedule(O(1), 10, out t1);
                log.Add("arm first=" + ok1 + " issued=" + t1.IsIssued);
                DeadlineTicket duplicate;
                log.Add("duplicateOwner=" + sched.TrySchedule(O(1), 11, out duplicate) + " default=" + !duplicate.IsIssued);
                DeadlineTicket t2;
                bool ok2 = sched.TrySchedule(O(2), 11, out t2);
                log.Add("arm second=" + ok2);
                DeadlineTicket third;
                bool ok3 = sched.TrySchedule(O(3), 12, out third);
                log.Add("thirdTicket=" + ok3 + " issued=" + third.IsIssued);
                DeadlineTicket badRearm;
                log.Add("rescheduleDueNow=" + sched.TryReschedule(t1, 0, out badRearm) + " default=" + !badRearm.IsIssued);
                log.Add("cancelDefault=" + sched.TryCancel(default(DeadlineTicket)));
                DeadlineDue[] buffer = new DeadlineDue[2];
                bool more;
                log.Add("drainNull=" + Catch(() => AttemptDrain(sched, null, 0, 1)));
                log.Add("drainZero=" + Catch(() => AttemptDrain(sched, buffer, 0, 0)));
                log.Add("drainNegOffset=" + Catch(() => AttemptDrain(sched, buffer, -1, 1)));
                log.Add("drainOverflow=" + Catch(() => AttemptDrain(sched, buffer, 2, 1)));
                log.Add("drainHugeOffset=" + Catch(() => AttemptDrain(sched, buffer, int.MaxValue, 1)));
                log.Add("advanceNeg=" + Catch(() => sched.AdvanceTo(-1)) + " now=" + sched.NowTick);
                sched.AdvanceTo(5);
                log.Add("advance 5 ok");
                int n0 = sched.DrainDue(buffer, 0, 2, out more);
                log.Add("drain n=" + n0 + " more=" + more);
                sched.AdvanceTo(10);
                log.Add("advanceBlocked=" + Catch(() => sched.AdvanceTo(11)) + " now=" + sched.NowTick);
                int n1 = sched.DrainDue(buffer, 0, 1, out more);
                log.Add("drain n=" + n1 + " more=" + more + " items=" + DueItems(buffer, 0, n1) + " latest=" + (buffer[0].Ticket == t1));
                sched.AdvanceTo(11);
                int n2 = sched.DrainDue(buffer, 0, 2, out more);
                log.Add("drain n=" + n2 + " more=" + more + " items=" + DueItems(buffer, 0, n2) + " latest=" + (buffer[0].Ticket == t2));
                sched.AdvanceTo(11);
                log.Add("same tick ok");
                Ok(ok1 && ok2 && ok3 && third != t1 && third != t2 && n0 == 0 && n1 == 1 && n2 == 1 && !more, "boundary sequence");
                sched.AdvanceTo(12);
                log.Add("advance 12 ok");
                int n3 = sched.DrainDue(buffer, 0, 2, out more);
                log.Add("drain n=" + n3 + " more=" + more + " items=" + DueItems(buffer, 0, n3) + " latest=" + (buffer[0].Ticket == third));
                Ok(n3 == 1 && !more && buffer[0].Owner == O(3) && buffer[0].DueTick == 12, "third ticket expires after old tickets");
                sched.Dispose();
                DeadlineTicket after;
                log.Add("disposed schedule=" + sched.TrySchedule(O(3), 12, out after) + " default=" + !after.IsIssued);
                DeadlineTicket rearmAfter;
                log.Add("disposed rearm=" + sched.TryReschedule(t1, 12, out rearmAfter) + " default=" + !rearmAfter.IsIssued);
                log.Add("disposed cancel=" + sched.TryCancel(default(DeadlineTicket)));
                log.Add("disposed advance=" + Catch(() => sched.AdvanceTo(12)));
                log.Add("disposed drain=" + Catch(() => AttemptDrain(sched, buffer, 0, 1)));
                log.Add("disposed reset=" + Catch(() => sched.Reset(0)));
                log.Add("disposed dispose2=" + Catch(() => sched.Dispose()));
            }
            using (IAoiDeadlineScheduler again = DeadlineProviders.Create(kind, 2, 0, 4))
            {
                log.Add("resetNegative=" + Catch(() => again.Reset(-1)));
                DeadlineTicket t;
                bool arm = again.TrySchedule(O(1), 1, out t);
                again.AdvanceTo(1);
                DeadlineDue[] buffer = new DeadlineDue[4];
                bool more;
                int n = again.DrainDue(buffer, 0, 4, out more);
                Ok(arm && n == 1 && !more, "pre-reset delivery");
                log.Add("reset after drain ok");
                again.Reset(0);
                log.Add("reset old cancel=" + again.TryCancel(t));
                DeadlineTicket t2;
                bool arm2 = again.TrySchedule(O(1), 1, out t2);
                log.Add("reset arm=" + arm2 + " changed=" + (t2 != t));
                again.AdvanceTo(1);
                int n2 = again.DrainDue(buffer, 0, 4, out more);
                log.Add("reset drain n=" + n2 + " items=" + DueItems(buffer, 0, n2) + " latest=" + (buffer[0].Ticket == t2));
                Ok(arm2 && n2 == 1 && !more, "post-reset delivery");
            }
            return log.ToArray();
        }

        private static void ExhaustionRetirement()
        {
            string[] expected = new string[]
            {
                "epoch arm=True",
                "epoch reset=OverflowException",
                "epoch post schedule=False",
                "epoch post advance=ObjectDisposedException",
                "seq arm=True",
                "seq rearm=False default=True",
                "seq drain n=1 more=False items=1/1@1 latest=True",
                "seq reset=OverflowException",
                "seq post cancel=False",
                "gen arm=True",
                "gen cancel=True",
                "gen rearm=False",
                "gen reset=OverflowException"
            };
            CheckScript("exhaustion", ExhaustionScript, expected);
        }

        private static void SetField(object target, string name, object value)
        {
            FieldInfo field = target.GetType().GetField(name, BindingFlags.NonPublic | BindingFlags.Instance);
            field.SetValue(target, value);
        }

        private static void SetEntryGeneration(object target, int index, long generation)
        {
            Type type = target.GetType();
            FieldInfo entriesField = type.GetField("entries", BindingFlags.NonPublic | BindingFlags.Instance);
            Array entries = (Array)entriesField.GetValue(target);
            object entry = entries.GetValue(index);
            FieldInfo generationField = entry.GetType().GetField("SlotGeneration", BindingFlags.NonPublic | BindingFlags.Instance);
            generationField.SetValue(entry, generation);
            entries.SetValue(entry, index);
        }

        private static string[] ExhaustionScript(DeadlineProviderKind kind)
        {
            List<string> log = new List<string>();
            using (IAoiDeadlineScheduler sched = DeadlineProviders.Create(kind, 1, 0, 4))
            {
                SetField(sched, "epoch", long.MaxValue);
                DeadlineTicket ticket;
                log.Add("epoch arm=" + sched.TrySchedule(O(1), 1, out ticket));
                log.Add("epoch reset=" + Catch(() => sched.Reset(0)));
                DeadlineTicket after;
                log.Add("epoch post schedule=" + sched.TrySchedule(O(2), 2, out after));
                log.Add("epoch post advance=" + Catch(() => sched.AdvanceTo(1)));
            }
            using (IAoiDeadlineScheduler sched = DeadlineProviders.Create(kind, 1, 0, 4))
            {
                SetField(sched, "sequence", long.MaxValue - 1);
                DeadlineTicket ticket;
                log.Add("seq arm=" + sched.TrySchedule(O(1), 1, out ticket));
                DeadlineTicket replacement;
                log.Add("seq rearm=" + sched.TryReschedule(ticket, 2, out replacement) + " default=" + !replacement.IsIssued);
                sched.AdvanceTo(1);
                DeadlineDue[] buffer = new DeadlineDue[1];
                bool more;
                int n = sched.DrainDue(buffer, 0, 1, out more);
                log.Add("seq drain n=" + n + " more=" + more + " items=" + DueItems(buffer, 0, n) + " latest=" + (buffer[0].Ticket == ticket));
                log.Add("seq reset=" + Catch(() => sched.Reset(0)));
                log.Add("seq post cancel=" + sched.TryCancel(ticket));
            }
            using (IAoiDeadlineScheduler sched = DeadlineProviders.Create(kind, 1, 0, 4))
            {
                SetEntryGeneration(sched, 0, long.MaxValue - 1);
                DeadlineTicket ticket;
                log.Add("gen arm=" + sched.TrySchedule(O(0), 1, out ticket));
                log.Add("gen cancel=" + sched.TryCancel(ticket));
                DeadlineTicket next;
                log.Add("gen rearm=" + sched.TrySchedule(O(1), 2, out next));
                log.Add("gen reset=" + Catch(() => sched.Reset(0)));
            }
            return log.ToArray();
        }

        private static void ComparatorNegativeControl()
        {
            Ok(!TranscriptsEqual(new string[] { "a" }, new string[] { "b" }), "different line detected");
            Ok(!TranscriptsEqual(new string[] { "a" }, new string[] { "a", "b" }), "extra line detected");
            Ok(!TranscriptsEqual(new string[] { "a", "b" }, new string[] { "a" }), "missing line detected");
            Ok(TranscriptsEqual(new string[] { "a", "b" }, new string[] { "a", "b" }), "equal transcripts accepted");
        }
    }
}

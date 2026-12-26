using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using AOITest.Research.Deadlines;
using WorldSpatial.V1.Deadline;

namespace Independent.A11
{
    /// <summary>独立数学期望状态：按 (到期时刻, 受理次序) 重算所有预约、取消、改签、重启与积压投递；不读取任何产品结构。</summary>
    internal sealed class OracleWorld
    {
        /// <summary>一条外部期望预约；只保存符号票号、归属、到期与受理序，不读取任何产品结构。</summary>
        private sealed class Pending
        {
            public string Symbolic;
            public string OwnerLabel;
            public DeadlineOwner Owner;
            public long Due;
            public long Sequence;
            public bool Live;
        }

        private readonly List<Pending> pending = new List<Pending>();
        private long now;
        private long sequence;
        private int ticketCounter;
        private bool disposed;
        private readonly string symbolicPrefix;

        public OracleWorld(long startTick, string prefix = "T")
        {
            now = startTick;
            symbolicPrefix = prefix;
        }

        public long Now
        {
            get
            {
                return now;
            }
        }

        public bool IsDisposed
        {
            get
            {
                return disposed;
            }
        }

        /// <summary>
        /// 按 M1 合同预测一次预约是否受理：仅非未来到期或同 Owner 仍有有效预约时失败。
        /// 构造容量只是初始预留提示，合法预约在实际槽位用尽时自动增长，因此预言机不设固定容量上限。
        /// </summary>
        public string Schedule(string ownerLabel, DeadlineOwner owner, long due)
        {
            if (disposed)
            {
                return "ObjectDisposedException";
            }
            if (due <= now || pending.Exists(item => item.Live && item.Owner == owner))
            {
                return "fail";
            }
            string symbolic = symbolicPrefix + (++ticketCounter);
            pending.Add(new Pending
            {
                Symbolic = symbolic,
                OwnerLabel = ownerLabel,
                Owner = owner,
                Due = due,
                Sequence = ++sequence,
                Live = true
            });
            return "ok|" + symbolic;
        }

        /// <summary>预测取消结果；过期、已消费、错世界或已重启的符号票一律为 false。</summary>
        public bool Cancel(string symbolic)
        {
            if (disposed)
            {
                throw new ObjectDisposedException("OracleWorld");
            }
            for (int i = 0; i < pending.Count; i++)
            {
                if (pending[i].Live && pending[i].Symbolic == symbolic)
                {
                    pending[i].Live = false;
                    return true;
                }
            }
            return false;
        }

        /// <summary>预测改签；成功后旧符号票失效并产生新受理序，失败保持旧预约有效。</summary>
        public string Reschedule(string symbolic, long due)
        {
            if (disposed)
            {
                return "ObjectDisposedException";
            }
            if (due <= now)
            {
                return "fail";
            }
            for (int i = 0; i < pending.Count; i++)
            {
                Pending item = pending[i];
                if (item.Live && item.Symbolic == symbolic)
                {
                    string replacement = symbolicPrefix + (++ticketCounter);
                    item.Symbolic = replacement;
                    item.Due = due;
                    item.Sequence = ++sequence;
                    return "ok|" + replacement;
                }
            }
            return "fail";
        }

        /// <summary>预测时钟推进与未取积压时的拒绝行为。</summary>
        public string Advance(long tick)
        {
            if (disposed)
            {
                return "ObjectDisposedException";
            }
            if (tick < now)
            {
                return "ArgumentOutOfRangeException";
            }
            if (tick > now && DueItems().Count > 0)
            {
                return "InvalidOperationException";
            }
            now = tick;
            return "void";
        }

        /// <summary>预测一次有界 DrainDue 的条数、moreDue 与精确投递顺序。</summary>
        public string Drain(int offset, int length, int bufferLength)
        {
            if (disposed)
            {
                return "ObjectDisposedException";
            }
            if (offset < 0 || length < 1 || offset > bufferLength - length)
            {
                return "ArgumentOutOfRangeException";
            }
            List<Pending> due = DueItems();
            int taken = Math.Min(length, due.Count);
            List<string> items = new List<string>();
            for (int i = 0; i < taken; i++)
            {
                Pending item = due[i];
                item.Live = false;
                items.Add(item.Symbolic + ":" + item.OwnerLabel + "@" + item.Due);
            }
            bool more = due.Count > taken;
            return "n=" + taken + "|more=" + more + "|items=" + string.Join(",", items);
        }

        /// <summary>预测重启 epoch：清空有效预约并重置时钟，但不回拨已发符号票号。</summary>
        public string Reset(long startTick)
        {
            if (disposed)
            {
                return "ObjectDisposedException";
            }
            if (startTick < 0)
            {
                return "ArgumentOutOfRangeException";
            }
            now = startTick;
            sequence = 0;
            for (int i = 0; i < pending.Count; i++)
            {
                pending[i].Live = false;
            }
            return "void";
        }

        public void Dispose()
        {
            disposed = true;
            pending.Clear();
        }

        public bool IsLive(string symbolic)
        {
            for (int i = 0; i < pending.Count; i++)
            {
                if (pending[i].Live && pending[i].Symbolic == symbolic)
                {
                    return true;
                }
            }
            return false;
        }

        private List<Pending> DueItems()
        {
            List<Pending> result = new List<Pending>();
            for (int i = 0; i < pending.Count; i++)
            {
                if (pending[i].Live && pending[i].Due <= now)
                {
                    result.Add(pending[i]);
                }
            }
            result.Sort((left, right) =>
            {
                if (left.Due != right.Due)
                {
                    return left.Due.CompareTo(right.Due);
                }
                return left.Sequence.CompareTo(right.Sequence);
            });
            return result;
        }
    }

    /// <summary>真实 FishMMO 调度器的薄适配与可撤故障注入；正常档完全转发产品合同。</summary>
    internal sealed class ProviderAdapter
    {
        private readonly IAoiDeadlineScheduler live;
        private readonly string fault;
        private readonly Dictionary<DeadlineOwner, DeadlineTicket> liveByOwner = new Dictionary<DeadlineOwner, DeadlineTicket>();

        public ProviderAdapter(IAoiDeadlineScheduler live, string fault)
        {
            this.live = live;
            this.fault = fault;
            Inject = true;
        }

        public bool Inject { get; set; }

        public long NowTick
        {
            get
            {
                return live.NowTick;
            }
        }

        public bool TrySchedule(DeadlineOwner owner, long due, out DeadlineTicket ticket)
        {
            ticket = default(DeadlineTicket);
            bool ok = live.TrySchedule(owner, due, out ticket);
            if (!ok && Inject && fault == "duplicate-schedule")
            {
                DeadlineTicket existing;
                if (liveByOwner.TryGetValue(owner, out existing) && live.TryCancel(existing))
                {
                    liveByOwner.Remove(owner);
                    ok = live.TrySchedule(owner, due, out ticket);
                }
            }
            if (ok)
            {
                liveByOwner[owner] = ticket;
            }
            return ok;
        }

        public bool TryReschedule(DeadlineTicket old, long due, out DeadlineTicket replacement)
        {
            bool ok = live.TryReschedule(old, due, out replacement);
            if (ok)
            {
                List<DeadlineOwner> hits = new List<DeadlineOwner>();
                foreach (KeyValuePair<DeadlineOwner, DeadlineTicket> pair in liveByOwner)
                {
                    if (pair.Value == old)
                    {
                        hits.Add(pair.Key);
                    }
                }
                for (int i = 0; i < hits.Count; i++)
                {
                    liveByOwner[hits[i]] = replacement;
                }
            }
            return ok;
        }

        /// <summary>按故障档注入取消缺口：忽略取消、接受过期票、错世界或重启旧票别名到活票。</summary>
        public bool TryCancel(DeadlineTicket ticket)
        {
            if (Inject && fault == "ignore-cancel")
            {
                return true;
            }
            bool ok = live.TryCancel(ticket);
            if (ok)
            {
                RemoveByTicket(ticket);
                return true;
            }
            if (Inject && (fault == "accept-stale" || fault == "cross-world-leak" || fault == "ignore-reset-epoch"))
            {
                foreach (KeyValuePair<DeadlineOwner, DeadlineTicket> pair in liveByOwner)
                {
                    if (live.TryCancel(pair.Value))
                    {
                        liveByOwner.Remove(pair.Key);
                        return true;
                    }
                }
            }
            return false;
        }

        public void AdvanceTo(long tick)
        {
            live.AdvanceTo(tick);
        }

        /// <summary>按故障档注入积压截断或乱序交付。</summary>
        public int DrainDue(DeadlineDue[] output, int offset, int length, out bool moreDue)
        {
            int taken = live.DrainDue(output, offset, length, out moreDue);
            for (int i = 0; i < taken; i++)
            {
                DeadlineDue due = output[offset + i];
                DeadlineTicket ownerTicket;
                if (liveByOwner.TryGetValue(due.Owner, out ownerTicket) && ownerTicket == due.Ticket)
                {
                    liveByOwner.Remove(due.Owner);
                }
            }
            if (Inject && fault == "drop-partial-drain" && length < 4)
            {
                taken = 0;
                moreDue = false;
            }
            if (Inject && fault == "reorder-due" && taken >= 2)
            {
                Array.Reverse(output, offset, taken);
            }
            return taken;
        }

        public void Reset(long startTick)
        {
            live.Reset(startTick);
            liveByOwner.Clear();
        }

        public void Dispose()
        {
            live.Dispose();
            liveByOwner.Clear();
        }

        private void RemoveByTicket(DeadlineTicket ticket)
        {
            List<DeadlineOwner> hits = new List<DeadlineOwner>();
            foreach (KeyValuePair<DeadlineOwner, DeadlineTicket> pair in liveByOwner)
            {
                if (pair.Value == ticket)
                {
                    hits.Add(pair.Key);
                }
            }
            for (int i = 0; i < hits.Count; i++)
            {
                liveByOwner.Remove(hits[i]);
            }
        }
    }

    /// <summary>同脚本执行器：同步驱动独立预言机与真实 FishMMO 后端，逐项比较 M1 操作结果。</summary>
    internal sealed class Runner
    {
        private readonly Dictionary<string, OracleWorld> oracles = new Dictionary<string, OracleWorld>();
        private readonly Dictionary<string, ProviderAdapter> adapters = new Dictionary<string, ProviderAdapter>();
        private readonly Dictionary<DeadlineTicket, string> labels = new Dictionary<DeadlineTicket, string>();
        private readonly Dictionary<string, DeadlineTicket> tickets = new Dictionary<string, DeadlineTicket>();
        private readonly Dictionary<DeadlineOwner, string> ownerLabels = new Dictionary<DeadlineOwner, string>();
        private readonly string prefix;
        private int step;

        public Runner(string prefix)
        {
            this.prefix = prefix;
        }

        public void Add(string world, OracleWorld oracle, ProviderAdapter adapter)
        {
            oracles.Add(world, oracle);
            adapters.Add(world, adapter);
        }

        public DeadlineTicket TicketOf(string symbolic)
        {
            return tickets[symbolic];
        }

        public long NowOf(string world)
        {
            return oracles[world].Now;
        }

        public bool IsLive(string world, string symbolic)
        {
            return oracles[world].IsLive(symbolic);
        }

        /// <summary>预约并把不透明票据登记为符号票；比较合同受理结果与票据新鲜度。</summary>
        public string Schedule(string world, string ownerLabel, int slot, long generation, long due)
        {
            DeadlineOwner owner = new DeadlineOwner(slot, generation);
            ownerLabels[owner] = ownerLabel;
            string expected = oracles[world].Schedule(ownerLabel, owner, due);
            DeadlineTicket ticket;
            bool ok = adapters[world].TrySchedule(owner, due, out ticket);
            string actual;
            if (expected.StartsWith("ok|", StringComparison.Ordinal))
            {
                string symbolic = expected.Substring(3);
                if (ok && ticket.IsIssued)
                {
                    if (labels.ContainsKey(ticket))
                    {
                        actual = "reusedTicket|" + labels[ticket];
                    }
                    else
                    {
                        labels.Add(ticket, symbolic);
                        tickets[symbolic] = ticket;
                        actual = expected;
                    }
                }
                else
                {
                    actual = ok ? "issuedFalse" : "fail";
                }
            }
            else
            {
                actual = ok ? "unexpectedOk|" + ticket.IsIssued : "fail";
            }
            Record("schedule." + ownerLabel + "@" + due, expected, actual);
            return expected.StartsWith("ok|", StringComparison.Ordinal) ? expected.Substring(3) : null;
        }

        public void Cancel(string world, string symbolic, string label = "cancel")
        {
            string expected = oracles[world].Cancel(symbolic) ? "true" : "false";
            string actual = adapters[world].TryCancel(tickets[symbolic]) ? "true" : "false";
            Record(label, expected, actual);
        }

        /// <summary>把来自另一真实 Fish 世界实例的票据交给本世界撤销，期望必须拒绝且不影响本世界活票。</summary>
        public void CancelForeign(string targetWorld, string foreignSymbolic, string label)
        {
            string expected = "false";
            string actual = adapters[targetWorld].TryCancel(tickets[foreignSymbolic]) ? "true" : "false";
            Record(label, expected, actual);
        }

        public string Reschedule(string world, string symbolic, long due, string label = "reschedule")
        {
            string expected = oracles[world].Reschedule(symbolic, due);
            DeadlineTicket replacement;
            bool ok = adapters[world].TryReschedule(tickets[symbolic], due, out replacement);
            string actual;
            if (expected.StartsWith("ok|", StringComparison.Ordinal))
            {
                string nextSymbolic = expected.Substring(3);
                if (ok && replacement.IsIssued && replacement != tickets[symbolic])
                {
                    if (labels.ContainsKey(replacement))
                    {
                        actual = "reusedTicket|" + labels[replacement];
                    }
                    else
                    {
                        labels.Add(replacement, nextSymbolic);
                        tickets[nextSymbolic] = replacement;
                        actual = expected;
                    }
                }
                else
                {
                    actual = ok ? "staleReplacement" : "fail";
                }
            }
            else
            {
                actual = ok ? "unexpectedOk|" + replacement.IsIssued : "fail";
            }
            Record(label, expected, actual);
            return expected.StartsWith("ok|", StringComparison.Ordinal) ? expected.Substring(3) : null;
        }

        public void Advance(string world, long tick)
        {
            string expected = oracles[world].Advance(tick);
            string actual = Program.Catch(() => adapters[world].AdvanceTo(tick));
            Record("advance." + tick, expected, actual);
            string expectedNow = (expected == "void" ? tick : oracles[world].Now).ToString();
            Record("now." + tick, expectedNow, adapters[world].NowTick.ToString());
        }

        public void Drain(string world, int offset, int length, int bufferLength, string label = "drain")
        {
            string expected = oracles[world].Drain(offset, length, bufferLength);
            DeadlineDue[] buffer = new DeadlineDue[bufferLength];
            int taken = 0;
            bool more = false;
            string thrown = Program.Catch(() =>
            {
                taken = adapters[world].DrainDue(buffer, offset, length, out more);
            });
            string actual = thrown == "void" ? FormatDrain(buffer, offset, taken, more) : thrown;
            Record(label, expected, actual);
        }

        public void Reset(string world, long startTick)
        {
            string expected = oracles[world].Reset(startTick);
            string actual = Program.Catch(() => adapters[world].Reset(startTick));
            Record("reset." + startTick, expected, actual);
            Record("nowAfterReset." + startTick, oracles[world].Now.ToString(), adapters[world].NowTick.ToString());
        }

        public void Dispose(string world)
        {
            oracles[world].Dispose();
            Program.Catch(() => adapters[world].Dispose());
            Record("dispose", "void", "void");
        }

        /// <summary>释放后重复调用及所有 M1 操作都必须抛出 ObjectDisposedException。</summary>
        public void PostDisposeGuards(string world, DeadlineTicket staleTicket)
        {
            Program.Check(prefix + ".postDispose.doubleDispose", "void", Program.Catch(() => adapters[world].Dispose()));
            Program.Check(prefix + ".postDispose.advance", "ObjectDisposedException", Program.Catch(() => adapters[world].AdvanceTo(999)));
            Program.Check(prefix + ".postDispose.drain", "ObjectDisposedException", Program.Catch(() =>
            {
                bool ignored;
                adapters[world].DrainDue(new DeadlineDue[1], 0, 1, out ignored);
            }));
            Program.Check(prefix + ".postDispose.reset", "ObjectDisposedException", Program.Catch(() => adapters[world].Reset(0)));
            Program.Check(prefix + ".postDispose.cancel", "noThrow", Program.Catch(() =>
            {
                if (adapters[world].TryCancel(staleTicket))
                {
                    throw new InvalidOperationException("cancel after dispose");
                }
            }) == "void" ? "noThrow" : "threw");
            Program.Check(prefix + ".postDispose.schedule", "noThrow", Program.Catch(() =>
            {
                DeadlineTicket ignored;
                if (adapters[world].TrySchedule(new DeadlineOwner(1, 1), 999, out ignored))
                {
                    throw new InvalidOperationException("schedule after dispose");
                }
            }) == "void" ? "noThrow" : "threw");
            Program.Check(prefix + ".postDispose.reschedule", "noThrow", Program.Catch(() =>
            {
                DeadlineTicket ignored;
                if (adapters[world].TryReschedule(staleTicket, 999, out ignored))
                {
                    throw new InvalidOperationException("reschedule after dispose");
                }
            }) == "void" ? "noThrow" : "threw");
        }

        private string FormatDrain(DeadlineDue[] buffer, int offset, int count, bool more)
        {
            List<string> items = new List<string>();
            for (int i = 0; i < count; i++)
            {
                DeadlineDue due = buffer[offset + i];
                string symbolic;
                string ownerLabel;
                if (!labels.TryGetValue(due.Ticket, out symbolic))
                {
                    symbolic = "UNKNOWN";
                }
                if (!ownerLabels.TryGetValue(due.Owner, out ownerLabel))
                {
                    ownerLabel = "?";
                }
                items.Add(symbolic + ":" + ownerLabel + "@" + due.DueTick);
            }
            return "n=" + count + "|more=" + more + "|items=" + string.Join(",", items);
        }

        private void Record(string name, string expected, string actual)
        {
            string id = prefix + "." + (++step) + "." + name;
            Program.Check(id, expected, actual);
        }
    }

    /// <summary>M06-P 独立验收：唯一真实 FishMMO 后端逐项对照独立数学预言机，并执行可撤负控。</summary>
    internal static class Program
    {
        private const int MaximumSafeCapacity = 1073741824;
        private static int checks;
        private static int errors;

        internal static void Check<T>(string id, T expected, T actual)
        {
            bool ok = EqualityComparer<T>.Default.Equals(expected, actual);
            checks++;
            if (!ok)
            {
                errors++;
            }
            Console.WriteLine(JsonSerializer.Serialize(new { kind = "assert", id, expected, actual, ok }));
        }

        internal static string Catch(Action work)
        {
            try
            {
                work();
                return "void";
            }
            catch (Exception error)
            {
                return error.GetType().Name;
            }
        }

        private static ProviderAdapter Wrap(int capacity, long startTick, int spokes = 256, string localFault = "none")
        {
            IAoiDeadlineScheduler scheduler = DeadlineProviders.Create(DeadlineProviderKind.FishMMO, capacity, startTick, spokes);
            return new ProviderAdapter(scheduler, localFault);
        }

        private static void Run(string label, Action<Runner> script)
        {
            script(new Runner(label));
        }

        private static void ProviderIdentityAndBoundaries()
        {
            Check("provider.fishId", "fishmmo-timerwheel-1155a0dee2f9", DeadlineProviders.FishMMOProviderId);
            Check("provider.upstreamCommit", "1155a0dee2f99be82fb358628c88f1bb4c280577", DeadlineProviders.FishMMOUpstreamCommit);
            Check("provider.upstreamBlob", "a263d0aab5125448b72984ec1b4de9f0d4251091", DeadlineProviders.FishMMOSourceBlob);
            Check("provider.getFish", DeadlineProviders.FishMMOProviderId, DeadlineProviders.GetProviderId(DeadlineProviderKind.FishMMO));
            Check("provider.retiredZeroId", "ArgumentOutOfRangeException", Catch(() => DeadlineProviders.GetProviderId((DeadlineProviderKind)0)));
            Check("provider.unknownId", "ArgumentOutOfRangeException", Catch(() => DeadlineProviders.GetProviderId((DeadlineProviderKind)99)));
            Check("provider.retiredZeroCreate", "ArgumentOutOfRangeException", Catch(() => DeadlineProviders.Create((DeadlineProviderKind)0, 2)));
            Check("provider.unknownCreate", "ArgumentOutOfRangeException", Catch(() => DeadlineProviders.Create((DeadlineProviderKind)99, 2)));
            Check("provider.fishCapacityZero", "ArgumentOutOfRangeException", Catch(() => DeadlineProviders.CreateFishMMO(0)));
            Check("provider.fishCapacityNegative", "ArgumentOutOfRangeException", Catch(() => DeadlineProviders.CreateFishMMO(-1)));
            Check("provider.fishCapacityOverMax", "ArgumentOutOfRangeException", Catch(() => DeadlineProviders.CreateFishMMO(MaximumSafeCapacity + 1)));
            Check("provider.fishStartNegative", "ArgumentOutOfRangeException", Catch(() => DeadlineProviders.CreateFishMMO(1, -1)));
            Check("provider.fishSpokesZero", "ArgumentOutOfRangeException", Catch(() => DeadlineProviders.CreateFishMMO(1, 0, 0)));
            Check("provider.fishSpokesOverflow", "ArgumentOutOfRangeException", Catch(() => DeadlineProviders.CreateFishMMO(1, 0, 65537)));
            Check("provider.fishType", "FishMMODeadlineScheduler", DeadlineProviders.Create(DeadlineProviderKind.FishMMO, 1).GetType().Name);
            ProviderAdapter adapter = Wrap(2, 7, 4);
            Check("ctor.now.fish", 7L, adapter.NowTick);
            Check("ctor.backwards.fish", "ArgumentOutOfRangeException", Catch(() => adapter.AdvanceTo(6)));
            Check("ctor.drainNull.fish", "ArgumentNullException", Catch(() =>
            {
                bool ignored;
                adapter.DrainDue(null, 0, 1, out ignored);
            }));
            Check("ctor.drainOffset.fish", "ArgumentOutOfRangeException", Catch(() =>
            {
                bool ignored;
                adapter.DrainDue(new DeadlineDue[2], -1, 1, out ignored);
            }));
            Check("ctor.drainLength.fish", "ArgumentOutOfRangeException", Catch(() =>
            {
                bool ignored;
                adapter.DrainDue(new DeadlineDue[2], 0, 0, out ignored);
            }));
            Check("ctor.drainOverflow.fish", "ArgumentOutOfRangeException", Catch(() =>
            {
                bool ignored;
                adapter.DrainDue(new DeadlineDue[2], 1, 2, out ignored);
            }));
            DeadlineTicket ticket;
            Check("ctor.invalidOwner.fish", false, adapter.TrySchedule(new DeadlineOwner(-1, 1), 9, out ticket) || ticket.IsIssued);
            Check("ctor.invalidGeneration.fish", false, adapter.TrySchedule(new DeadlineOwner(1, 0), 9, out ticket) || ticket.IsIssued);
            Check("ctor.nonFuture.fish", false, adapter.TrySchedule(new DeadlineOwner(1, 1), 7, out ticket) || ticket.IsIssued);
            Check("ctor.defaultCancel.fish", false, adapter.TryCancel(default(DeadlineTicket)));
            Check("ctor.defaultReschedule.fish", false, adapter.TryReschedule(default(DeadlineTicket), 9, out ticket) || ticket.IsIssued);
            adapter.Dispose();
        }

        private static void SameTickAndBacklog(Runner runner)
        {
            runner.Add("w", new OracleWorld(0, "w:"), Wrap(8, 0, 4));
            string a = runner.Schedule("w", "A", 1, 1, 5);
            string b = runner.Schedule("w", "B", 2, 1, 5);
            string c = runner.Schedule("w", "C", 3, 1, 5);
            runner.Schedule("w", "A", 1, 1, 9);
            runner.Schedule("w", "D", 4, 1, 8);
            runner.Advance("w", 5);
            runner.Advance("w", 5);
            runner.Drain("w", 0, 2, 4, "backlog.partial");
            runner.Advance("w", 6);
            runner.Drain("w", 1, 3, 4, "backlog.offset");
            runner.Drain("w", 0, 4, 4, "backlog.empty");
            runner.Advance("w", 8);
            runner.Drain("w", 0, 4, 4, "backlog.nextRound");
            runner.Advance("w", 8);
            runner.Drain("w", 0, 4, 4, "backlog.terminal");
            runner.Cancel("w", a, "backlog.consumedA");
            runner.Cancel("w", b, "backlog.consumedB");
            runner.Cancel("w", c, "backlog.consumedC");
        }

        private static void RearmCancelAndGenerations(Runner runner)
        {
            runner.Add("w", new OracleWorld(10, "w:"), Wrap(6, 10, 4));
            string t1 = runner.Schedule("w", "G1", 1, 1, 20);
            string t2 = runner.Schedule("w", "G2", 1, 2, 22);
            string t3 = runner.Reschedule("w", t1, 25, "rearm.t1");
            runner.Cancel("w", t1, "rearm.staleCancel");
            runner.Reschedule("w", t1, 30, "rearm.staleReschedule");
            runner.Cancel("w", t3, "rearm.cancelReplacement");
            runner.Cancel("w", t2, "rearm.cancelGen2");
            string t4 = runner.Schedule("w", "G1", 1, 1, 30);
            runner.Advance("w", 30);
            runner.Drain("w", 0, 4, 4, "rearm.deliverG1");
            string t5 = runner.Schedule("w", "G1", 1, 1, 35);
            runner.Cancel("w", t4, "rearm.deliveredTicket");
            runner.Cancel("w", t3, "rearm.cancelledTicket");
            runner.Advance("w", 35);
            runner.Drain("w", 0, 4, 4, "rearm.deliverReborn");
            runner.Cancel("w", t5, "rearm.consumed");
        }

        private static void LongSpansAndWrap(Runner runner)
        {
            runner.Add("far", new OracleWorld(1000, "far:"), Wrap(8, 1000, 16));
            long span = (long)int.MaxValue + 5000L;
            runner.Schedule("far", "Near", 3, 1, 1008);
            runner.Schedule("far", "FarA", 1, 1, 1000 + span);
            runner.Schedule("far", "FarB", 2, 1, 1000 + span + 1);
            runner.Advance("far", 1008);
            runner.Drain("far", 0, 4, 4, "span.near");
            runner.Advance("far", 1000 + (long)int.MaxValue);
            runner.Drain("far", 0, 4, 4, "span.beforeFar");
            runner.Advance("far", 1000 + span);
            runner.Drain("far", 0, 1, 4, "span.farPartial");
            runner.Advance("far", 1000 + span + 1);
            runner.Drain("far", 0, 4, 4, "span.farRemainder");

            long wrapStart = 0xFFFFFF00L;
            runner.Add("wrap", new OracleWorld(wrapStart, "wrap:"), Wrap(4, wrapStart, 8));
            runner.Schedule("wrap", "WrapA", 1, 1, wrapStart + 512);
            runner.Schedule("wrap", "WrapB", 2, 1, wrapStart + 600);
            runner.Advance("wrap", wrapStart + 512);
            runner.Drain("wrap", 0, 4, 4, "span.wrapA");
            runner.Advance("wrap", wrapStart + 600);
            runner.Drain("wrap", 0, 4, 4, "span.wrapB");
        }

        private static void ResetAndStopStart(Runner runner)
        {
            runner.Add("w", new OracleWorld(0, "w:"), Wrap(4, 0, 8));
            string first = runner.Schedule("w", "Old", 1, 1, 5);
            runner.Advance("w", 5);
            runner.Drain("w", 0, 4, 4, "reset.deliverOld");
            string carried = runner.Schedule("w", "Carried", 2, 1, 10);
            runner.Reset("w", 100);
            runner.Cancel("w", carried, "reset.staleCancel");
            runner.Reschedule("w", carried, 120, "reset.staleReschedule");
            runner.Cancel("w", first, "reset.firstTicket");
            string fresh = runner.Schedule("w", "Carried", 2, 1, 105);
            runner.Cancel("w", carried, "reset.oldCannotCancelNew");
            runner.Advance("w", 105);
            runner.Drain("w", 0, 4, 4, "reset.deliverFresh");
            runner.Reset("w", 200);
            string afterSecondReset = runner.Schedule("w", "New", 3, 1, 205);
            runner.Cancel("w", fresh, "reset.freshStale");
            runner.Dispose("w");
            runner.PostDisposeGuards("w", runner.TicketOf(afterSecondReset));
        }

        /// <summary>构造容量 2 只是初始提示：合法第三票必须成功，增长前的原票仍可取消、改签并被真实交付。</summary>
        private static void GrowthBeyondHint(Runner runner)
        {
            runner.Add("w", new OracleWorld(0, "w:"), Wrap(2, 0, 4));
            string original = runner.Schedule("w", "A", 1, 1, 5);
            string cancelled = runner.Schedule("w", "B", 2, 1, 5);
            runner.Schedule("w", "C", 3, 1, 3);
            runner.Schedule("w", "A", 1, 1, 9);
            string rearmed = runner.Schedule("w", "D", 4, 1, 8);
            runner.Cancel("w", cancelled, "growth.cancelOriginal");
            runner.Cancel("w", cancelled, "growth.cancelOriginalAgain");
            runner.Schedule("w", "B", 2, 1, 4);
            runner.Reschedule("w", rearmed, 2, "growth.rearmOriginal");
            runner.Schedule("w", "G", 5, 1, 3);
            runner.Advance("w", 3);
            runner.Drain("w", 0, 2, 4, "growth.partial");
            runner.Advance("w", 4);
            runner.Drain("w", 0, 4, 4, "growth.remainder");
            runner.Advance("w", 5);
            runner.Drain("w", 0, 4, 4, "growth.originals");
            runner.Cancel("w", original, "growth.consumedOriginal");
            runner.Schedule("w", "A", 1, 1, 6);
            runner.Advance("w", 6);
            runner.Drain("w", 0, 4, 4, "growth.rebornAfterGrowth");
        }

        /// <summary>容量 1 时增长必须保持远端索引：远期预约未到期不受影响，增长后仍可按到期序交付。</summary>
        private static void GrowthAcrossFarHeap(Runner runner)
        {
            runner.Add("far", new OracleWorld(0, "far:"), Wrap(1, 0, 4));
            long farDue = (long)int.MaxValue + 10;
            string far = runner.Schedule("far", "Far", 1, 1, farDue);
            runner.Schedule("far", "Near", 2, 1, 5);
            string farB = runner.Schedule("far", "FarB", 3, 1, farDue + 1);
            runner.Advance("far", 5);
            runner.Drain("far", 0, 4, 4, "farGrowth.nearOnly");
            runner.Schedule("far", "Near2", 5, 1, 6);
            runner.Cancel("far", far, "farGrowth.cancelOriginalFar");
            runner.Reschedule("far", far, farDue + 2, "farGrowth.staleFar");
            runner.Schedule("far", "Far", 1, 1, farDue);
            runner.Reschedule("far", farB, farDue + 5, "farGrowth.rearmFarB");
            runner.Advance("far", 6);
            runner.Drain("far", 0, 4, 4, "farGrowth.nearTwo");
            runner.Advance("far", farDue + 5);
            runner.Drain("far", 0, 4, 4, "farGrowth.farOrder");
        }

        /// <summary>容量 1 且已有未取到期项时增长：积压阻断推进的规则不变，随后按到期序逐个交付。</summary>
        private static void GrowthUnderBacklog(Runner runner)
        {
            runner.Add("w", new OracleWorld(5, "w:"), Wrap(1, 5, 4));
            string first = runner.Schedule("w", "A", 1, 1, 7);
            string second = runner.Schedule("w", "B", 2, 1, 7);
            string third = runner.Schedule("w", "C", 3, 1, 7);
            string rearmed = runner.Schedule("w", "D", 4, 1, 9);
            runner.Reschedule("w", rearmed, 7, "readyGrowth.rearmIntoReady");
            runner.Advance("w", 7);
            runner.Schedule("w", "E", 5, 1, 8);
            runner.Advance("w", 8);
            runner.Drain("w", 0, 1, 2, "readyGrowth.partial");
            runner.Advance("w", 8);
            runner.Drain("w", 1, 1, 2, "readyGrowth.offset");
            runner.Drain("w", 0, 4, 4, "readyGrowth.remainder");
            runner.Cancel("w", first, "readyGrowth.consumedFirst");
            runner.Cancel("w", second, "readyGrowth.consumedSecond");
            runner.Cancel("w", third, "readyGrowth.consumedThird");
            string carried = runner.Schedule("w", "Carried", 6, 1, 20);
            string sibling = runner.Schedule("w", "Sibling", 6, 2, 21);
            runner.Reset("w", 100);
            runner.Cancel("w", carried, "readyGrowth.staleCarried");
            runner.Reschedule("w", sibling, 130, "readyGrowth.staleSibling");
            runner.Schedule("w", "Carried", 6, 1, 105);
            runner.Cancel("w", carried, "readyGrowth.oldCannotCancelNew");
        }

        /// <summary>两个独立真实 Fish 世界：同数值 (Slot, Generation) 互不相通，错票取消与改签双向拒绝。</summary>
        private static void CrossWorldMixed(string label, bool reverse)
        {
            Runner runner = new Runner(label);
            runner.Add("A", new OracleWorld(0, "A:"), Wrap(4, 0, 8));
            runner.Add("B", new OracleWorld(0, "B:"), Wrap(4, 0, 8));
            string first = reverse ? "B" : "A";
            string second = reverse ? "A" : "B";
            string firstTicket = runner.Schedule(first, "SameOwner", 1, 1, 5);
            string secondTicket = runner.Schedule(second, "SameOwner", 1, 1, 7);
            runner.CancelForeign(first, secondTicket, "cross.cancelSecondOnFirst");
            runner.CancelForeign(second, firstTicket, "cross.cancelFirstOnSecond");
            runner.Reschedule(first, secondTicket, 12, "cross.rescheduleSecondOnFirst");
            runner.Reschedule(second, firstTicket, 12, "cross.rescheduleFirstOnSecond");
            runner.Advance(first, 5);
            runner.Drain(first, 0, 4, 4, "cross.deliverFirst");
            runner.Drain(second, 0, 4, 4, "cross.secondNotDelivered");
            runner.Advance(second, 7);
            runner.Drain(second, 0, 4, 4, "cross.deliverSecond");
            runner.Cancel(first, firstTicket, "cross.consumedFirst");
            runner.Cancel(second, secondTicket, "cross.consumedSecond");
        }

        private static void RandomMix(Runner runner, int seed, int capacity, int spokes)
        {
            Random random = new Random(seed);
            runner.Add("w", new OracleWorld(0, "w:"), Wrap(capacity, 0, spokes));
            List<string> live = new List<string>();
            for (int step = 0; step < 100; step++)
            {
                int action = random.Next(10);
                if (live.Count == 0 || action < 4)
                {
                    int slot = random.Next(6);
                    long generation = 1 + random.Next(3);
                    long due = runner.NowOf("w") + 1 + random.Next(40);
                    string symbolic = runner.Schedule("w", "R" + slot + "/" + generation, slot, generation, due);
                    if (symbolic != null)
                    {
                        live.Add(symbolic);
                    }
                }
                else if (action < 6)
                {
                    int index = random.Next(live.Count);
                    string target = live[index];
                    live.RemoveAt(index);
                    runner.Cancel("w", target, "mix.cancel." + step);
                }
                else if (action < 8)
                {
                    int index = random.Next(live.Count);
                    string target = live[index];
                    long due = runner.NowOf("w") + 1 + random.Next(60);
                    string replacement = runner.Reschedule("w", target, due, "mix.rearm." + step);
                    live.RemoveAt(index);
                    if (replacement != null)
                    {
                        live.Add(replacement);
                    }
                }
                else if (action == 8)
                {
                    long nextNow = runner.NowOf("w") + 1 + random.Next(30);
                    runner.Advance("w", nextNow);
                }
                else
                {
                    runner.Drain("w", 0, 1 + random.Next(3), 4, "mix.drain." + step);
                    RemoveDelivered(runner, live);
                }
                if (step == 45)
                {
                    runner.Reset("w", runner.NowOf("w") + 5);
                    live.Clear();
                }
            }
        }

        private static void RemoveDelivered(Runner runner, List<string> live)
        {
            List<string> stillLive = new List<string>();
            for (int i = 0; i < live.Count; i++)
            {
                if (runner.IsLive("w", live[i]))
                {
                    stillLive.Add(live[i]);
                }
            }
            live.Clear();
            live.AddRange(stillLive);
        }

        /// <summary>在隔离输出窗口内运行单个负控脚本，核对指定断言确实变红。</summary>
        private static void RunNegative(string name, string keyword, Action<Runner> script)
        {
            StringWriter capture = new StringWriter();
            TextWriter original = Console.Out;
            Console.SetOut(capture);
            Runner runner = new Runner("nc." + name);
            script(runner);
            Console.SetOut(original);
            string text = capture.ToString();
            Console.Out.Write(text);
            bool hit = false;
            foreach (string line in text.Split('\n'))
            {
                if (line.Contains(keyword) && line.Contains("\"ok\":false"))
                {
                    hit = true;
                }
            }
            Check("negative." + name + ".designated", true, hit);
        }

        private static void NegIgnoreCancel(Runner runner)
        {
            runner.Add("w", new OracleWorld(0, "w:"), Wrap(4, 0, 8, "ignore-cancel"));
            string first = runner.Schedule("w", "A", 1, 1, 5);
            runner.Cancel("w", first, "staleCancel");
            runner.Cancel("w", first, "staleCancel");
        }

        private static void NegAcceptStale(Runner runner)
        {
            runner.Add("w", new OracleWorld(0, "w:"), Wrap(4, 0, 8, "accept-stale"));
            string first = runner.Schedule("w", "A", 1, 1, 5);
            runner.Reschedule("w", first, 9, "rearm");
            runner.Cancel("w", first, "acceptStale.stale");
        }

        private static void NegDropPartial(Runner runner)
        {
            runner.Add("w", new OracleWorld(0, "w:"), Wrap(4, 0, 8, "drop-partial-drain"));
            runner.Schedule("w", "A", 1, 1, 5);
            runner.Schedule("w", "B", 2, 1, 5);
            runner.Schedule("w", "C", 3, 1, 5);
            runner.Advance("w", 5);
            runner.Drain("w", 0, 2, 4, "dropPartial.drain");
        }

        private static void NegReorderDue(Runner runner)
        {
            runner.Add("w", new OracleWorld(0, "w:"), Wrap(4, 0, 8, "reorder-due"));
            runner.Schedule("w", "A", 1, 1, 5);
            runner.Schedule("w", "B", 2, 1, 5);
            runner.Advance("w", 5);
            runner.Drain("w", 0, 2, 4, "reorder.order");
        }

        private static void NegCrossWorld(Runner runner)
        {
            runner.Add("A", new OracleWorld(0, "A:"), Wrap(4, 0, 8));
            runner.Add("B", new OracleWorld(0, "B:"), Wrap(4, 0, 8, "cross-world-leak"));
            string ticketA = runner.Schedule("A", "Same", 1, 1, 5);
            runner.Schedule("B", "Same", 1, 1, 7);
            runner.CancelForeign("B", ticketA, "crossWorld.cancel");
        }

        private static void NegIgnoreReset(Runner runner)
        {
            runner.Add("w", new OracleWorld(0, "w:"), Wrap(4, 0, 8, "ignore-reset-epoch"));
            string oldTicket = runner.Schedule("w", "A", 1, 1, 5);
            runner.Reset("w", 100);
            runner.Schedule("w", "A", 1, 1, 105);
            runner.Cancel("w", oldTicket, "ignoreReset.oldTicket");
        }

        private static void NegDuplicateSchedule(Runner runner)
        {
            runner.Add("w", new OracleWorld(0, "w:"), Wrap(4, 0, 8, "duplicate-schedule"));
            runner.Schedule("w", "A", 1, 1, 5);
            runner.Schedule("w", "A", 1, 1, 9);
        }

        public static int Main(string[] args)
        {
            if (args.Length > 1)
            {
                return 64;
            }
            string fault = args.Length == 0 ? "none" : args[0];
            string[] known = { "none", "ignore-cancel", "accept-stale", "drop-partial-drain",
                "reorder-due", "cross-world-leak", "ignore-reset-epoch", "duplicate-schedule" };
            if (Array.IndexOf(known, fault) < 0)
            {
                return 64;
            }
            if (fault == "none")
            {
                ProviderIdentityAndBoundaries();
                Run("sameTick", SameTickAndBacklog);
                Run("rearm", RearmCancelAndGenerations);
                Run("longSpan", LongSpansAndWrap);
                Run("resetStop", ResetAndStopStart);
                Run("growth", GrowthBeyondHint);
                Run("farGrowth", GrowthAcrossFarHeap);
                Run("readyGrowth", GrowthUnderBacklog);
                CrossWorldMixed("cross.worldAToB", false);
                CrossWorldMixed("cross.worldBToA", true);
                Run("mix884211", runner => RandomMix(runner, 884211, 8, 16));
                Run("mixTight", runner => RandomMix(runner, 517913, 4, 4));
            }
            else
            {
                switch (fault)
                {
                    case "ignore-cancel":
                        RunNegative(fault, "staleCancel", NegIgnoreCancel);
                        break;
                    case "accept-stale":
                        RunNegative(fault, "acceptStale.stale", NegAcceptStale);
                        break;
                    case "drop-partial-drain":
                        RunNegative(fault, "dropPartial.drain", NegDropPartial);
                        break;
                    case "reorder-due":
                        RunNegative(fault, "reorder.order", NegReorderDue);
                        break;
                    case "cross-world-leak":
                        RunNegative(fault, "crossWorld.cancel", NegCrossWorld);
                        break;
                    case "ignore-reset-epoch":
                        RunNegative(fault, "ignoreReset.oldTicket", NegIgnoreReset);
                        break;
                    case "duplicate-schedule":
                        RunNegative(fault, "schedule.A@9", NegDuplicateSchedule);
                        break;
                }
            }
            Console.WriteLine(JsonSerializer.Serialize(new { kind = "result", suite = "A11", fault, checks, errors }));
            return errors == 0 ? 0 : 3;
        }
    }
}

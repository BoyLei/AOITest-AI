using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;
using AOITest.Research.Deadlines;
using FishMMO.Core;
using WorldSpatial.V1.Deadline;

namespace Independent.A11GrowthC04
{
    /// <summary>
    /// C04 独立真实 Fish 功能真值。所有期望按已冻结输入、成功指令序及有效原票重算；
    /// 不计时、不测GC、不运行任何其他后端或AOI世界。
    /// </summary>
    internal static class Program
    {
        private const string SpecSha = "dbd5ab5eb78073bf327c90e8bb583590f7341b90e9cd6c426d60fb5d02d3d556";
        private const string FishId = "fishmmo-timerwheel-1155a0dee2f9";
        private const int Seed = 20261224;
        private const int DrainLimit = 17;
        private static long checks;

        /// <summary>独立期望值只保留实际收到有效票和业务指令的逻辑顺序。</summary>
        private readonly struct Expected
        {
            public Expected(DeadlineOwner owner, DeadlineTicket ticket, long due, long admission)
            {
                Owner = owner;
                Ticket = ticket;
                Due = due;
                Admission = admission;
            }

            public DeadlineOwner Owner { get; }
            public DeadlineTicket Ticket { get; }
            public long Due { get; }
            public long Admission { get; }
        }

        /// <summary>接收统计与独立序列摘要，不将真实opaque ticket折算成不稳定hash。</summary>
        private readonly struct DrainResult
        {
            public DrainResult(int delivered, int shortReads, int dueTicks, string digest)
            {
                Delivered = delivered;
                ShortReads = shortReads;
                DueTicks = dueTicks;
                Digest = digest;
            }

            public int Delivered { get; }
            public int ShortReads { get; }
            public int DueTicks { get; }
            public string Digest { get; }
        }

        /// <summary>精确失败ID，防止以异常或崩溃冒充命中指定负控。</summary>
        private sealed class CheckFailure : Exception
        {
            public CheckFailure(string label, int index = -1) : base(label)
            {
                Label = label;
                Index = index;
            }

            public string Label { get; }
            public int Index { get; }
        }

        private static void Check(bool condition, string label, int index = -1)
        {
            if (!condition)
            {
                throw new CheckFailure(label, index);
            }
            checks++;
        }

        private static void Emit(object value)
        {
            Console.WriteLine(JsonSerializer.Serialize(value));
        }

        public static int Main(string[] args)
        {
            string activeCase = "cli";
            try
            {
                Dictionary<string, string> options = Parse(args);
                Check(options["--provider"] == "fish", "N-C04.provider");
                Check(HasTestSymbol(), "N-C04.symbol");
                VerifySpec(options["--spec"]);
                string mode = options["--mode"];
                if (mode == "calibration")
                {
                    string requested = options.GetValueOrDefault("--case", "all");
                    string[] cases = { "cal-same", "cal-spread", "cal-wrap", "cal-ready" };
                    Check(requested == "all" || cases.Contains(requested), "N-C04.calibration.case");
                    foreach (string candidate in cases)
                    {
                        if (requested != "all" && requested != candidate)
                        {
                            continue;
                        }
                        activeCase = candidate;
                        checks = 0;
                        if (candidate == "cal-same" || candidate == "cal-spread")
                        {
                            RunScale("CAL-C04." + candidate, 65, candidate == "cal-same" ? "same" : "spread", true);
                        }
                        else if (candidate == "cal-wrap")
                        {
                            RunWrapFar();
                        }
                        else
                        {
                            RunReadyGrowth();
                        }
                    }
                    Emit(new { kind = "summary", status = "CALIBRATION_ONLY", formalCases = 0,
                        provider = FishId, requested, performance = false });
                    return 0;
                }

                Check(mode == "scale" && options.ContainsKey("--case"), "N-C04.arguments");
                Check(OperatingSystem.IsLinux() && options.GetValueOrDefault("--allow-large") == "cloud-functional", "N-C04.large.not-authorized");
                string id = options["--case"];
                foreach (int size in new[] { 17689, 50000, 100000, 200000 })
                {
                    foreach (string distribution in new[] { "same", "spread" })
                    {
                        if (id != $"P-C04.scale.{size}.{distribution}")
                        {
                            continue;
                        }
                        activeCase = id;
                        checks = 0;
                        RunScale(id, size, distribution, false);
                        return 0;
                    }
                }
                throw new CheckFailure("N-C04.unknown-scale");
            }
            catch (CheckFailure error)
            {
                Emit(new { kind = "failure", status = "FAIL", label = error.Label, index = error.Index,
                    caseId = activeCase, checks, provider = FishId });
                return 1;
            }
            catch (Exception error)
            {
                Emit(new { kind = "failure", status = "FAIL", label = "N-C04.unexpected-exception",
                    caseId = activeCase, detail = error.ToString(), checks });
                return 1;
            }
        }

        private static Dictionary<string, string> Parse(string[] args)
        {
            string[] allowed = { "--mode", "--provider", "--spec", "--case", "--allow-large" };
            Dictionary<string, string> result = new(StringComparer.Ordinal);
            Check(args.Length % 2 == 0, "N-C04.arguments");
            for (int i = 0; i < args.Length; i += 2)
            {
                Check(allowed.Contains(args[i]) && !string.IsNullOrWhiteSpace(args[i + 1]) &&
                    result.TryAdd(args[i], args[i + 1]), "N-C04.arguments");
            }
            Check(result.ContainsKey("--mode") && result.ContainsKey("--provider") && result.ContainsKey("--spec"), "N-C04.arguments");
            return result;
        }

        private static bool HasTestSymbol()
        {
#if AOI_GROWTH_TEST
            return true;
#else
            return false;
#endif
        }

        private static void VerifySpec(string path)
        {
            byte[] raw = File.ReadAllBytes(path);
            Check(Convert.ToHexString(SHA256.HashData(raw)).ToLowerInvariant() == SpecSha, "N-C04.spec.sha");
            using JsonDocument doc = JsonDocument.Parse(raw);
            JsonElement list = doc.RootElement.GetProperty("cases");
            var items = list.EnumerateArray().ToArray();
            Check(items.Length == 8, "N-C04.spec.groups");
            int k = 0;
            foreach (int size in new[] { 17689, 50000, 100000, 200000 })
            {
                foreach (string mode in new[] { "same", "spread" })
                {
                    JsonElement item = items[k++];
                    Check(item.GetProperty("id").GetString() == $"P-C04.scale.{size}.{mode}" &&
                        item.GetProperty("size").GetInt32() == size && item.GetProperty("mode").GetString() == mode &&
                        item.GetProperty("initialCapacity").GetInt32() == 2 && item.GetProperty("spokes").GetInt32() == 256 &&
                        item.GetProperty("seed").GetInt32() == Seed && item.GetProperty("cancelCount").GetInt32() == size / 4 &&
                        item.GetProperty("rescheduleCount").GetInt32() == size / 4 &&
                        item.GetProperty("expectedDelivered").GetInt32() == size - size / 4 &&
                        item.GetProperty("drainBuffer").GetInt32() == DrainLimit, "N-C04.spec.case");
                }
            }
        }

        private static IAoiDeadlineScheduler Open(long start)
        {
            IAoiDeadlineScheduler scheduler = DeadlineProviders.Create(DeadlineProviderKind.FishMMO, 2, start, 256);
            Check(scheduler.GetType() == typeof(FishMMODeadlineScheduler) &&
                DeadlineProviders.GetProviderId(DeadlineProviderKind.FishMMO) == FishId &&
                scheduler.NowTick == start, "N-C04.actual-provider");
            return scheduler;
        }

        private static TimerWheel GetWheel(IAoiDeadlineScheduler scheduler)
        {
            // 只观察真实私轮对象身份/容量/计数；不写任何生产字段，不借该值生成独立到期真值。
            FieldInfo field = typeof(FishMMODeadlineScheduler).GetField("wheel", BindingFlags.Instance | BindingFlags.NonPublic)
                ?? throw new CheckFailure("N-C04.native-wheel-field");
            return (TimerWheel)(field.GetValue(scheduler) ?? throw new CheckFailure("N-C04.native-wheel-null"));
        }

        private static T ReadProviderField<T>(IAoiDeadlineScheduler scheduler, string name)
        {
            FieldInfo field = typeof(FishMMODeadlineScheduler).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)
                ?? throw new CheckFailure("N-C04.native-state-field");
            return (T)(field.GetValue(scheduler) ?? throw new CheckFailure("N-C04.native-state-null"));
        }

        private static void CheckActualEmpty(IAoiDeadlineScheduler scheduler, TimerWheel wheel)
        {
            // 每组末态核实际逻辑 owner 目录、远端、ready 与空槽，防止单看 native Count 伪空。
            int capacity = ReadProviderField<Array>(scheduler, "entries").Length;
            Check(ReadProviderField<Dictionary<DeadlineOwner, int>>(scheduler, "owners").Count == 0 &&
                ReadProviderField<int>(scheduler, "farCount") == 0 &&
                ReadProviderField<int>(scheduler, "readyCount") == 0 &&
                ReadProviderField<int>(scheduler, "freeCount") == capacity &&
                wheel.Count == 0 && wheel.Capacity >= capacity && ReferenceEquals(wheel, GetWheel(scheduler)),
                "N-C04.final.all-stores-empty");
        }

        private static Expected Issue(IAoiDeadlineScheduler scheduler, int slot, long due, long admission,
            HashSet<DeadlineTicket> issued)
        {
            DeadlineOwner owner = new(slot, 1);
            long clock = scheduler.NowTick;
            bool success = scheduler.TrySchedule(owner, due, out DeadlineTicket ticket);
            Check(success && ticket.IsIssued && issued.Add(ticket) && scheduler.NowTick == clock, "N-C04.schedule", slot);
            return new Expected(owner, ticket, due, admission);
        }

        private static long InitialDue(int slot, string mode)
        {
            return mode == "same" ? 100 : 100 + ((long)slot * 31 + Seed) % 997;
        }

        private static void RunScale(string id, int size, string mode, bool calibration)
        {
            using IAoiDeadlineScheduler scheduler = Open(0);
            TimerWheel wheel = GetWheel(scheduler);
            Check(wheel.Capacity == 2 && wheel.Count == 0, "N-C04.initial-capacity");
            HashSet<DeadlineTicket> issued = new();
            Expected[] entries = new Expected[size];
            int growths = 0;
            int capacity = wheel.Capacity;
            int q = size / 4;
            for (int slot = 0; slot < size; slot++)
            {
                entries[slot] = Issue(scheduler, slot, InitialDue(slot, mode), slot + 1L, issued);
                if (wheel.Capacity != capacity)
                {
                    Check(wheel.Capacity > capacity && ReferenceEquals(wheel, GetWheel(scheduler)), "N-C04.growth.identity", slot);
                    growths++;
                    capacity = wheel.Capacity;
                }
            }
            Check(issued.Count == size && wheel.Capacity >= size && growths > 1 && wheel.Count == size &&
                ReferenceEquals(wheel, GetWheel(scheduler)), "N-C04.native-chain");
            for (int slot = 0; slot < q; slot++)
            {
                DeadlineTicket old = entries[slot].Ticket;
                Check(scheduler.TryCancel(old), "N-C04.cancel", slot);
                Check(!scheduler.TryCancel(old) && !scheduler.TryReschedule(old, entries[slot].Due + 1, out DeadlineTicket invalid) &&
                    !invalid.IsIssued, "N-C04.cancel.old-receipt", slot);
            }
            long nextOrder = size;
            for (int slot = q; slot < q * 2; slot++)
            {
                Expected old = entries[slot];
                long due = old.Due + (mode == "same" ? 0 : 13);
                Check(scheduler.TryReschedule(old.Ticket, due, out DeadlineTicket replacement) &&
                    replacement.IsIssued && replacement != old.Ticket && issued.Add(replacement), "N-C04.reschedule", slot);
                Check(!scheduler.TryCancel(old.Ticket) && !scheduler.TryReschedule(old.Ticket, due + 1, out DeadlineTicket stale) &&
                    !stale.IsIssued, "N-C04.reschedule.old-receipt", slot);
                entries[slot] = new Expected(old.Owner, replacement, due, ++nextOrder);
            }
            Check(scheduler.NowTick == 0 && wheel.Capacity == capacity && wheel.Count == size - q &&
                issued.Count == size + q && ReferenceEquals(wheel, GetWheel(scheduler)), "N-C04.pre-drain.counts");
            Expected[] pending = entries.Skip(q).ToArray();
            DrainResult result = DrainRemaining(scheduler, pending, DrainLimit);
            Check(result.Delivered == size-q && wheel.Count == 0 && ReferenceEquals(GetWheel(scheduler), wheel),
                "N-C04.final.active");
            CheckActualEmpty(scheduler, wheel);
            if (mode == "same")
            {
                Check(result.ShortReads > 0, "N-C04.short-drain.required");
            }
            Emit(new { kind = "case", status = "PASS", id, calibration, provider = FishId, size, mode,
                initialCapacity = 2, spokes = 256, seed = Seed, initialIssued = size, cancellations = q, reschedules = q,
                delivered = result.Delivered, receiptEquals = result.Delivered, dueTicks = result.DueTicks,
                shortReads = result.ShortReads, growths, finalCapacity = capacity, nativeIdentityStable = true,
                finalEmpty = true, digest = result.Digest, assertions = checks, performance = false });
        }

        private static DrainResult DrainRemaining(IAoiDeadlineScheduler scheduler, Expected[] pending, int length)
        {
            Expected[] expected = pending.OrderBy(item => item.Due).ThenBy(item => item.Admission).ToArray();
            DeadlineDue[] buffer = new DeadlineDue[length + 2];
            HashSet<DeadlineOwner> seenOwners = new();
            HashSet<DeadlineTicket> seenTickets = new();
            using IncrementalHash digest = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            Span<byte> record = stackalloc byte[32];
            int cursor = 0;
            int shortReads = 0;
            int dueTicks = 0;
            while (cursor < expected.Length)
            {
                long due = expected[cursor].Due;
                Check(due >= scheduler.NowTick, "N-C04.due.backward", cursor);
                if (due > scheduler.NowTick && due - scheduler.NowTick > 1)
                {
                    scheduler.AdvanceTo(due - 1);
                    EmptyDrain(scheduler, buffer, length);
                }
                scheduler.AdvanceTo(due);
                Check(scheduler.NowTick == due, "N-C04.advance.clock", cursor);
                dueTicks++;
                int end = cursor + 1;
                while (end < expected.Length && expected[end].Due == due)
                {
                    end++;
                }
                while (cursor < end)
                {
                    Array.Clear(buffer);
                    int required = Math.Min(length, end - cursor);
                    int n = scheduler.DrainDue(buffer, 1, length, out bool more);
                    Check(n == required, "N-C04.delivery.count", cursor);
                    Check(more == (cursor + n < end), "N-C04.short-drain.more", cursor);
                    if (more)
                    {
                        shortReads++;
                    }
                    Check(IsDefault(buffer[0]) && IsDefault(buffer[^1]), "N-C04.short-drain.guard", cursor);
                    for (int i = n + 1; i < buffer.Length; i++)
                    {
                        Check(IsDefault(buffer[i]), "N-C04.short-drain.tail", cursor + i);
                    }
                    for (int i = 0; i < n; i++)
                    {
                        DeadlineDue got = buffer[i + 1];
                        Expected want = expected[cursor + i];
                        Check(got.Owner == want.Owner, "N-C04.order.owner", cursor + i);
                        Check(got.DueTick == want.Due && got.DueTick == due, "N-C04.delivery.due", cursor + i);
                        Check(got.Ticket.Equals(want.Ticket) && got.Ticket.IsIssued, "N-C04.delivery.receipt", cursor + i);
                        Check(seenOwners.Add(got.Owner) && seenTickets.Add(got.Ticket), "N-C04.delivery.duplicate", cursor + i);
                        Check(!scheduler.TryCancel(got.Ticket), "N-C04.delivery.consumed", cursor + i);
                        BinaryPrimitives.WriteInt64LittleEndian(record, got.Owner.Slot);
                        BinaryPrimitives.WriteInt64LittleEndian(record[8..], got.Owner.Generation);
                        BinaryPrimitives.WriteInt64LittleEndian(record[16..], got.DueTick);
                        BinaryPrimitives.WriteInt64LittleEndian(record[24..], want.Admission);
                        digest.AppendData(record);
                    }
                    cursor += n;
                }
                EmptyDrain(scheduler, buffer, length);
            }
            if (scheduler.NowTick < long.MaxValue)
            {
                scheduler.AdvanceTo(scheduler.NowTick + 1);
            }
            EmptyDrain(scheduler, buffer, length);
            Check(cursor == expected.Length && seenOwners.Count == expected.Length &&
                seenTickets.Count == expected.Length, "N-C04.delivery.total");
            return new DrainResult(cursor, shortReads, dueTicks, Convert.ToHexString(digest.GetHashAndReset()).ToLowerInvariant());
        }

        private static bool IsDefault(DeadlineDue due)
        {
            return !due.Owner.IsValid && !due.Ticket.IsIssued && due.DueTick == 0;
        }

        private static void EmptyDrain(IAoiDeadlineScheduler scheduler, DeadlineDue[] buffer, int length)
        {
            Array.Clear(buffer);
            int actual = scheduler.DrainDue(buffer, 1, length, out bool more);
            Check(actual == 0 && !more && buffer.All(IsDefault), "N-C04.delivery.early-or-extra");
        }

        private static void RunWrapFar()
        {
            long start = (long)uint.MaxValue - 3;
            using IAoiDeadlineScheduler scheduler = Open(start);
            TimerWheel wheel = GetWheel(scheduler);
            HashSet<DeadlineTicket> issued = new();
            long tie = start + int.MaxValue + 12;
            Expected early = Issue(scheduler, 0, start + 1, 1, issued);
            Expected wrap = Issue(scheduler, 1, start + 7, 2, issued);
            Expected far = Issue(scheduler, 2, tie, 3, issued);
            Expected half = Issue(scheduler, 3, start + int.MaxValue, 4, issued);
            Expected maximum = Issue(scheduler, 4, long.MaxValue, 5, issued);
            Expected farOnly = Issue(scheduler, 7, tie - 1, 6, issued);
            Check(wheel.Capacity >= 6 && wheel.Count == 3 && ReferenceEquals(wheel, GetWheel(scheduler)),
                "N-C04.wrap.far-wheel-partition");
            DrainResult first = DrainRemaining(scheduler, new[] { early, wrap }, 1);
            // DrainRemaining proves only the two explicitly earlier appointments; the long/far ones must be untouched.
            Check(first.Delivered == 2 && wheel.CurrentTick == unchecked((uint)scheduler.NowTick), "N-C04.wrap.native-clock");
            scheduler.AdvanceTo(start + 12);
            DeadlineDue[] empty = new DeadlineDue[3];
            EmptyDrain(scheduler, empty, 1);
            Expected near = Issue(scheduler, 5, tie, 7, issued);
            Check(wheel.Count == 2 && ReferenceEquals(wheel, GetWheel(scheduler)), "N-C04.wrap.tie.near-and-far");
            DrainResult remaining = DrainRemaining(scheduler, new[] { far, half, maximum, farOnly, near }, 1);
            Check(remaining.Delivered == 5 && remaining.ShortReads == 1 && scheduler.NowTick == long.MaxValue &&
                wheel.Count == 0 && ReferenceEquals(wheel, GetWheel(scheduler)), "N-C04.wrap.far-complete");
            CheckActualEmpty(scheduler, wheel);
            Emit(new { kind = "case", status = "PASS", id = "CAL-C04.wrap-far-half", calibration = true,
                provider = FishId, delivered = first.Delivered + remaining.Delivered, finalEmpty = true,
                nativeIdentityStable = true, shortReads = remaining.ShortReads, assertions = checks, performance = false });
        }

        private static void RunReadyGrowth()
        {
            using IAoiDeadlineScheduler scheduler = Open(0);
            TimerWheel wheel = GetWheel(scheduler);
            HashSet<DeadlineTicket> issued = new();
            Expected first = Issue(scheduler, 0, 1, 1, issued);
            Expected ready = Issue(scheduler, 1, 1, 2, issued);
            Expected far = Issue(scheduler, 2, (long)int.MaxValue + 5, 3, issued);
            scheduler.AdvanceTo(1);
            DeadlineDue[] one = new DeadlineDue[3];
            int n = scheduler.DrainDue(one, 1, 1, out bool more);
            Check(n == 1 && more && one[1].Owner == first.Owner && one[1].Ticket == first.Ticket &&
                one[1].DueTick == first.Due && IsDefault(one[0]) && IsDefault(one[2]), "N-C04.ready.first-short");
            Check(!scheduler.TryCancel(first.Ticket), "N-C04.ready.first-consumed");
            try
            {
                scheduler.AdvanceTo(2);
                throw new CheckFailure("N-C04.ready.advance-not-rejected");
            }
            catch (InvalidOperationException)
            {
                Check(scheduler.NowTick == 1, "N-C04.ready.advance-clock-stable");
            }
            int oldCapacity = wheel.Capacity;
            List<Expected> remaining = new() { ready, far };
            for (int i = 3; i < 12; i++)
            {
                remaining.Add(Issue(scheduler, i, 4 + i % 3, i + 1L, issued));
            }
            Check(wheel.Capacity > oldCapacity && ReferenceEquals(wheel, GetWheel(scheduler)) &&
                scheduler.NowTick == 1, "N-C04.ready.grown-with-pending");
            DrainResult result = DrainRemaining(scheduler, remaining.ToArray(), 1);
            Check(result.Delivered == remaining.Count && wheel.Count == 0 && ReferenceEquals(wheel, GetWheel(scheduler)),
                "N-C04.ready.final");
            CheckActualEmpty(scheduler, wheel);
            Emit(new { kind = "case", status = "PASS", id = "CAL-C04.ready-growth", calibration = true,
                provider = FishId, delivered = result.Delivered + 1, finalEmpty = true, nativeIdentityStable = true,
                shortReads = result.ShortReads + 1, assertions = checks, performance = false });
        }
    }
}

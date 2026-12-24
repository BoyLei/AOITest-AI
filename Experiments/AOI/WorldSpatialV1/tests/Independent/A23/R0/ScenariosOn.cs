using System;
using System.Collections.Generic;
using System.Globalization;
using AOITest.Research.Deadlines;
using WorldSpatial.V1.Contracts;
using WorldSpatial.V1.Deadline;
using WorldSpatial.V1.Deadline.EntityDue;
using WorldSpatial.V1.Integration.Deadline;
using WorldSpatial.V1.Ports;
using WorldSpatial.V1.Prediction.Safety;

namespace A23R0Independent;

/// <summary>默认 On 与显式 On 的正控：真实 FishMMO 到期重签、改签取消、同刻积压跳时、静止停放与唤醒。</summary>
internal static class ScenariosOn
{
    private static readonly ShapeConfig box = Fixture.UnitBox();

    public static void RunForProvider(DeadlineProviderKind provider)
    {
        string tag = Fixture.ProviderTag(provider);
        string expectedProviderId = DeadlineProviders.GetProviderId(provider);
        Check.Assert(expectedProviderId == "fishmmo-timerwheel-1155a0dee2f9" &&
            DeadlineProviders.FishMMOProviderId == "fishmmo-timerwheel-1155a0dee2f9" &&
            DeadlineProviders.FishMMOUpstreamCommit == "1155a0dee2f99be82fb358628c88f1bb4c280577",
            "options." + tag + ".providerIdsFixed",
            "expected=" + expectedProviderId + ";fish=" + DeadlineProviders.FishMMOProviderId + ";commit=" + DeadlineProviders.FishMMOUpstreamCommit);
        Check.Assert(new DeadlineHostOptions().PredictionEnabled && new DeadlineHostOptions { PredictionEnabled = true }.PredictionEnabled &&
            !new DeadlineHostOptions { PredictionEnabled = false }.PredictionEnabled,
            "options." + tag + ".defaultOnExplicitOnOff",
            "default=" + new DeadlineHostOptions().PredictionEnabled + ";explicitOn=" + new DeadlineHostOptions { PredictionEnabled = true }.PredictionEnabled
            + ";off=" + new DeadlineHostOptions { PredictionEnabled = false }.PredictionEnabled);

        RunFishDueAndTick(provider, tag, expectedProviderId);
        RunRescheduleAndTick(provider, tag, expectedProviderId);
        RunBacklogJump(provider, tag, expectedProviderId);
        RunStationaryWake(provider, tag, expectedProviderId);
        RunCancelAndReuse(provider, tag, expectedProviderId);
    }

    private static DeadlineAoiHost NewHost(DeadlineProviderKind provider, int scenario, DeadlineHostOptions options)
    {
        WorldSession owner = new WorldSession(Fixture.ScenarioWorldId(provider, scenario), 1);
        return new DeadlineAoiHost(owner, provider, options);
    }

    private static void RunFishDueAndTick(DeadlineProviderKind provider, string tag, string expectedProviderId)
    {
        using DeadlineAoiHost host = NewHost(provider, 20, Fixture.DefaultOnOptions());
        EntityHandle entity = host.Add(201, new Position(7.0, 0.0, 4.0), box);
        bool initialSnapshot = host.TryGetPublishedEntity(entity, out HostEntitySnapshot initial);
        Check.Assert(host.ProviderKind == provider && host.ProviderId == expectedProviderId && entity != default(EntityHandle)
            && host.NowTick == 0 && initialSnapshot && initial.X == 7.0 && initial.Z == 4.0
            && host.PublishedVersion == 1 && host.BoundaryPredictionCount == 0 && host.IssuedCertificateCount == 0 && host.CertificateCount == 0,
            "on." + tag + ".fishDue.initial",
            "kind=" + host.ProviderKind + ";id=" + host.ProviderId + ";now=" + host.NowTick.ToString(CultureInfo.InvariantCulture)
            + ";x=" + (initialSnapshot ? Check.FormatDouble(initial.X) : "missing")
            + ";version=" + host.PublishedVersion.ToString(CultureInfo.InvariantCulture));

        WriteStatus motion = host.SetMotion(entity, Fixture.Plan1());
        bool hasOldAppointment = host.TryGetAppointment(entity, out EntityAppointment oldAppointment);
        bool hasOldCertificate = host.TryGetCertificate(entity, out SafetyCertificate armedCertificate);
        bool hasArmedCertificate = host.TryGetCertificate(entity, out SafetyCertificate oldCertificate);
        bool hasSnapshot1 = host.TryGetPublishedEntity(entity, out HostEntitySnapshot snapshot);
        Check.Assert(host.BoundaryPredictionCount > 0 && host.IssuedCertificateCount > 0 && host.CertificateCount > 0
            && hasOldCertificate && armedCertificate.ExpiresTick == 100 && hasOldAppointment && oldAppointment.Ticket.IsIssued
            && host.ProviderKind == provider && host.ProviderId == expectedProviderId,
            "on." + tag + ".default.predictionAndCertificateActive",
            "pred=" + host.BoundaryPredictionCount.ToString(CultureInfo.InvariantCulture)
            + ";issued=" + host.IssuedCertificateCount.ToString(CultureInfo.InvariantCulture)
            + ";cert=" + host.CertificateCount.ToString(CultureInfo.InvariantCulture)
            + ";certExp=" + armedCertificate.ExpiresTick.ToString(CultureInfo.InvariantCulture)
            + ";appt=" + hasOldAppointment + ";ticket=" + oldAppointment.Ticket.IsIssued + ";provider=" + host.ProviderId);
        Check.Assert(motion == WriteStatus.Queued && host.BoundaryPredictionCount == 1 && host.IssuedCertificateCount == 1 && host.CertificateCount == 1
            && hasArmedCertificate && oldCertificate.IssuedTick == 0 && oldCertificate.ExpiresTick == 100
            && oldCertificate.EffectiveHorizonTicks == 100 && hasOldAppointment && oldAppointment.DueTick == 100 && oldAppointment.Ticket.IsIssued
            && oldAppointment.MotionRevision == 1 && oldAppointment.AppointmentRevision > 0 && hasSnapshot1
            && snapshot.HasPlan && Oracle.SamePlan(snapshot.Plan, Fixture.Plan1()) && snapshot.ReservationDueTick == 100
            && snapshot.ReservationRevision > 0 && host.NowTick == 0 && host.ProcessedDueCount == 0,
            "on." + tag + ".fishDue.armedAt100",
            "motion=" + motion + ";pred=" + host.BoundaryPredictionCount.ToString(CultureInfo.InvariantCulture)
            + ";issued=" + host.IssuedCertificateCount.ToString(CultureInfo.InvariantCulture)
            + ";certExp=" + oldCertificate.ExpiresTick.ToString(CultureInfo.InvariantCulture)
            + ";apptDue=" + oldAppointment.DueTick.ToString(CultureInfo.InvariantCulture)
            + ";apptRev=" + oldAppointment.AppointmentRevision.ToString(CultureInfo.InvariantCulture)
            + ";motionRev=" + oldAppointment.MotionRevision.ToString(CultureInfo.InvariantCulture)
            + ";resRev=" + (hasSnapshot1 ? snapshot.ReservationRevision.ToString(CultureInfo.InvariantCulture) : "0")
            + ";ticket=" + oldAppointment.Ticket.IsIssued);

        DeadlineTicket oldTicket = oldAppointment.Ticket;
        long oldAppointmentRevision = oldAppointment.AppointmentRevision;
        HostTickResult early = host.Tick(50);
        bool earlyAppointmentFound = host.TryGetAppointment(entity, out EntityAppointment earlyAppointment);
        bool earlyCertificateFound = host.TryGetCertificate(entity, out SafetyCertificate earlyCertificate);
        Check.Assert(early.Status == HostTickStatus.Advanced && early.ProcessedDue == 0 && early.MembershipChanges == 0
            && host.NowTick == 50 && host.ProcessedDueCount == 0
            && host.ProviderKind == provider && host.ProviderKind == DeadlineProviderKind.FishMMO && host.ProviderId == expectedProviderId
            && earlyAppointmentFound && earlyAppointment == oldAppointment
            && earlyAppointment.DueTick == 100 && earlyAppointment.MotionRevision == 1
            && earlyAppointment.AppointmentRevision == oldAppointmentRevision && earlyAppointment.Ticket == oldTicket
            && earlyAppointment.Ticket.IsIssued
            && earlyCertificateFound && earlyCertificate == oldCertificate
            && earlyCertificate.IssuedTick == 0 && earlyCertificate.ExpiresTick == 100
            && host.BoundaryPredictionCount == 1 && host.IssuedCertificateCount == 1 && host.CertificateCount == 1
            && host.PublishedVersion == 1,
            "on." + tag + ".fishDue.earlyTickPreservesExactTicket",
            "tick=" + early.Status + ":" + early.ProcessedDue.ToString(CultureInfo.InvariantCulture)
            + ";now=" + host.NowTick.ToString(CultureInfo.InvariantCulture)
            + ";due=" + earlyAppointment.DueTick.ToString(CultureInfo.InvariantCulture)
            + ";motionRev=" + earlyAppointment.MotionRevision.ToString(CultureInfo.InvariantCulture)
            + ";apptRev=" + earlyAppointment.AppointmentRevision.ToString(CultureInfo.InvariantCulture)
            + ";ticketSame=" + (earlyAppointment.Ticket == oldTicket) + ";ticket=" + earlyAppointment.Ticket.IsIssued
            + ";certSame=" + (earlyCertificate == oldCertificate)
            + ";certExp=" + earlyCertificate.ExpiresTick.ToString(CultureInfo.InvariantCulture)
            + ";pred=" + host.BoundaryPredictionCount.ToString(CultureInfo.InvariantCulture)
            + ";issued=" + host.IssuedCertificateCount.ToString(CultureInfo.InvariantCulture)
            + ";version=" + host.PublishedVersion.ToString(CultureInfo.InvariantCulture)
            + ";provider=" + host.ProviderKind + ":" + host.ProviderId);

        HostTickResult tick = host.Tick(100);
        bool renewed = host.TryGetCertificate(entity, out SafetyCertificate certificate100) && certificate100.IssuedTick == 100 && certificate100.ExpiresTick == 200;
        bool appt200 = host.TryGetAppointment(entity, out EntityAppointment appointment200) && appointment200.DueTick == 200 && appointment200.Ticket.IsIssued
            && appointment200.MotionRevision == 1 && appointment200.Ticket != oldTicket && appointment200.AppointmentRevision > oldAppointmentRevision;
        HostTickResult repeat = host.Tick(100);
        bool repeatCert = host.TryGetCertificate(entity, out SafetyCertificate certificateRepeat) && certificateRepeat == certificate100;
        bool repeatAppt = host.TryGetAppointment(entity, out EntityAppointment appointmentRepeat) && appointmentRepeat == appointment200
            && appointmentRepeat.Ticket == appointment200.Ticket && appointmentRepeat.Ticket != oldTicket && appointmentRepeat.Ticket.IsIssued;
        Check.Assert(tick.Status == HostTickStatus.Advanced && tick.ProcessedDue == 1 && tick.MembershipChanges == 0 && host.ProcessedDueCount == 1
            && renewed && appt200 && host.BoundaryPredictionCount == 2 && host.IssuedCertificateCount == 2 && host.CertificateCount == 1
            && host.RecheckCount == 2
            && repeat.Status == HostTickStatus.Unchanged && repeat.ProcessedDue == 0 && repeat.MembershipChanges == 0
            && repeatCert && repeatAppt && host.ProcessedDueCount == 1 && host.NowTick == 100
            && host.BoundaryPredictionCount == 2 && host.IssuedCertificateCount == 2 && host.CertificateCount == 1
            && host.ProviderKind == provider && host.ProviderId == expectedProviderId,
            "on." + tag + ".fishDue.due100DeliveredOnceAndRenews200",
            "tick=" + tick.Status + ":" + tick.ProcessedDue.ToString(CultureInfo.InvariantCulture)
            + ";processed=" + host.ProcessedDueCount.ToString(CultureInfo.InvariantCulture)
            + ";cert=" + certificate100.IssuedTick.ToString(CultureInfo.InvariantCulture) + ":" + certificate100.ExpiresTick.ToString(CultureInfo.InvariantCulture)
            + ";appt=" + appointment200.DueTick.ToString(CultureInfo.InvariantCulture)
            + ";apptRev=" + appointment200.AppointmentRevision.ToString(CultureInfo.InvariantCulture)
            + ";motionRev=" + appointment200.MotionRevision.ToString(CultureInfo.InvariantCulture)
            + ";ticketChanged=" + (appointment200.Ticket != oldTicket) + ";ticket=" + appointment200.Ticket.IsIssued
            + ";repeat=" + repeat.Status + ":" + repeat.ProcessedDue.ToString(CultureInfo.InvariantCulture)
            + ";repeatCert=" + repeatCert + ";repeatAppt=" + repeatAppt
            + ";pred=" + host.BoundaryPredictionCount.ToString(CultureInfo.InvariantCulture)
            + ";issued=" + host.IssuedCertificateCount.ToString(CultureInfo.InvariantCulture)
            + ";recheck=" + host.RecheckCount.ToString(CultureInfo.InvariantCulture)
            + ";version=" + host.PublishedVersion.ToString(CultureInfo.InvariantCulture)
            + ";now=" + host.NowTick.ToString(CultureInfo.InvariantCulture));
    }

    private static void RunRescheduleAndTick(DeadlineProviderKind provider, string tag, string expectedProviderId)
    {
        using DeadlineAoiHost host = NewHost(provider, 21, Fixture.DefaultOnOptions());
        EntityHandle entity = host.Add(202, new Position(7.0, 0.0, 4.0), box);
        WriteStatus firstMotion = host.SetMotion(entity, Fixture.Plan1());
        bool firstAppt = host.TryGetAppointment(entity, out EntityAppointment appointment1);
        DeadlineTicket oldTicket = appointment1.Ticket;
        long oldRevision = appointment1.AppointmentRevision;
        Check.Assert(firstMotion == WriteStatus.Queued && firstAppt && appointment1.DueTick == 100 && oldTicket.IsIssued &&
            host.ProviderId == expectedProviderId,
            "on." + tag + ".reschedule.firstTicket",
            "status=" + firstMotion + ";due=" + appointment1.DueTick.ToString(CultureInfo.InvariantCulture) + ";ticket=" + oldTicket.IsIssued + ";provider=" + host.ProviderId);

        HostTickResult tick50 = host.Tick(50);
        MotionPlan plan2 = new MotionPlan(new Position(5.0, 0.0, 0.0), 5000, 2, MotionTrust.GuaranteedLinear);
        WriteStatus secondMotion = host.SetMotion(entity, plan2);
        bool secondAppt = host.TryGetAppointment(entity, out EntityAppointment appointment2);
        bool cert150 = host.TryGetCertificate(entity, out SafetyCertificate certificate2) && certificate2.IssuedTick == 50 && certificate2.ExpiresTick == 150;
        Check.Assert(tick50.Status == HostTickStatus.Advanced && tick50.ProcessedDue == 0 && secondMotion == WriteStatus.Queued
            && secondAppt && appointment2.DueTick == 150 && appointment2.MotionRevision == 2 && appointment2.Ticket.IsIssued
            && appointment2.Ticket != oldTicket && appointment2.AppointmentRevision > oldRevision && cert150
            && host.BoundaryPredictionCount == 2 && host.IssuedCertificateCount == 2 && host.CertificateCount == 1,
            "on." + tag + ".reschedule.replacesOldTicketAndCertificate",
            "tick50=" + tick50.Status + ":" + tick50.ProcessedDue.ToString(CultureInfo.InvariantCulture)
            + ";due=" + appointment2.DueTick.ToString(CultureInfo.InvariantCulture) + ";motionRev=" + appointment2.MotionRevision.ToString(CultureInfo.InvariantCulture)
            + ";ticketChanged=" + (appointment2.Ticket != oldTicket) + ";apptRev=" + appointment2.AppointmentRevision.ToString(CultureInfo.InvariantCulture)
            + ";cert=" + certificate2.IssuedTick.ToString(CultureInfo.InvariantCulture) + ":" + certificate2.ExpiresTick.ToString(CultureInfo.InvariantCulture));

        HostTickResult tick100 = host.Tick(100);
        HostTickResult tick100Repeat = host.Tick(100);
        HostTickResult tick99 = host.Tick(99);
        bool certStill150 = host.TryGetCertificate(entity, out SafetyCertificate certificateStay) && certificateStay.ExpiresTick == 150;
        Check.Assert(tick100.Status == HostTickStatus.Advanced && tick100.ProcessedDue == 0 && tick100Repeat.Status == HostTickStatus.Unchanged
            && tick100Repeat.ProcessedDue == 0 && tick99.Status == HostTickStatus.Backwards && tick99.ProcessedDue == 0
            && host.NowTick == 100 && host.ProcessedDueCount == 0 && certStill150 && host.CertificateCount == 1,
            "on." + tag + ".reschedule.oldDue100NotDeliveredAndTickSemantics",
            "tick100=" + tick100.Status + ":" + tick100.ProcessedDue.ToString(CultureInfo.InvariantCulture)
            + ";repeat=" + tick100Repeat.Status + ";back99=" + tick99.Status + ";now=" + host.NowTick.ToString(CultureInfo.InvariantCulture)
            + ";processed=" + host.ProcessedDueCount.ToString(CultureInfo.InvariantCulture) + ";certStay=" + certStill150);

        HostTickResult tick150 = host.Tick(150);
        bool cert250 = host.TryGetCertificate(entity, out SafetyCertificate certificate3) && certificate3.IssuedTick == 150 && certificate3.ExpiresTick == 250;
        bool appt250 = host.TryGetAppointment(entity, out EntityAppointment appointment3) && appointment3.DueTick == 250 && appointment3.MotionRevision == 2;
        Check.Assert(tick150.Status == HostTickStatus.Advanced && tick150.ProcessedDue == 1 && host.ProcessedDueCount == 1
            && cert250 && appt250 && host.BoundaryPredictionCount == 3 && host.IssuedCertificateCount == 3 && host.RecheckCount == 3,
            "on." + tag + ".reschedule.due150DeliveredRenewed250",
            "tick150=" + tick150.Status + ":" + tick150.ProcessedDue.ToString(CultureInfo.InvariantCulture)
            + ";processed=" + host.ProcessedDueCount.ToString(CultureInfo.InvariantCulture)
            + ";cert=" + certificate3.IssuedTick.ToString(CultureInfo.InvariantCulture) + ":" + certificate3.ExpiresTick.ToString(CultureInfo.InvariantCulture)
            + ";appt=" + appointment3.DueTick.ToString(CultureInfo.InvariantCulture) + ";recheck=" + host.RecheckCount.ToString(CultureInfo.InvariantCulture));
    }

    private static void RunBacklogJump(DeadlineProviderKind provider, string tag, string expectedProviderId)
    {
        using DeadlineAoiHost host = NewHost(provider, 22, Fixture.DefaultOnOptions());
        EntityHandle first = host.Add(210, new Position(7.0, 0.0, 4.0), box);
        EntityHandle second = host.Add(211, new Position(7.0, 0.0, 4.0), box);
        WriteStatus s1 = host.SetMotion(first, Fixture.Plan1());
        WriteStatus s2 = host.SetMotion(second, Fixture.Plan1());
        bool armed1 = host.TryGetAppointment(first, out EntityAppointment appt1);
        bool armed2 = host.TryGetAppointment(second, out EntityAppointment appt2);
        bool bothArmed = armed1 && armed2;
        Check.Assert(s1 == WriteStatus.Queued && s2 == WriteStatus.Queued && bothArmed && appt1.DueTick == 100 && appt2.DueTick == 100
            && appt1.Ticket.IsIssued && appt2.Ticket.IsIssued && appt1.Ticket != appt2.Ticket && host.ProviderId == expectedProviderId,
            "on." + tag + ".backlog.bothArmedSameTick",
            "status=" + s1 + "/" + s2 + ";dues=" + appt1.DueTick.ToString(CultureInfo.InvariantCulture) + "/" + appt2.DueTick.ToString(CultureInfo.InvariantCulture)
            + ";tickets=" + appt1.Ticket.IsIssued + "/" + appt2.Ticket.IsIssued);

        host.ClearPublishedBatches();
        HostTickResult jump = host.Tick(250);
        bool certOk1 = host.TryGetCertificate(first, out SafetyCertificate cert1) && cert1.IssuedTick == 250 && cert1.ExpiresTick == 350;
        bool certOk2 = host.TryGetCertificate(second, out SafetyCertificate cert2) && cert2.IssuedTick == 250 && cert2.ExpiresTick == 350;
        bool apptOk1 = host.TryGetAppointment(first, out EntityAppointment next1) && next1.DueTick == 350 && next1.Ticket.IsIssued;
        bool apptOk2 = host.TryGetAppointment(second, out EntityAppointment next2) && next2.DueTick == 350 && next2.Ticket.IsIssued;
        Check.Assert(jump.Status == HostTickStatus.Advanced && jump.ProcessedDue == 2 && jump.MembershipChanges == 0 && host.ProcessedDueCount == 2
            && certOk1 && certOk2 && apptOk1 && apptOk2 && host.BoundaryPredictionCount == 4 && host.IssuedCertificateCount == 4
            && host.CertificateCount == 2 && host.PublishedVersion == 2 && host.PublishedBatches.Count == 0 && host.RejectedDue == 0,
            "on." + tag + ".backlog.jumpDeliversBothAndRenews",
            "tick=" + jump.Status + ";processed=" + jump.ProcessedDue.ToString(CultureInfo.InvariantCulture)
            + ";cert1=" + cert1.IssuedTick.ToString(CultureInfo.InvariantCulture) + ":" + cert1.ExpiresTick.ToString(CultureInfo.InvariantCulture)
            + ";cert2=" + cert2.IssuedTick.ToString(CultureInfo.InvariantCulture) + ":" + cert2.ExpiresTick.ToString(CultureInfo.InvariantCulture)
            + ";appts=" + next1.DueTick.ToString(CultureInfo.InvariantCulture) + "/" + next2.DueTick.ToString(CultureInfo.InvariantCulture)
            + ";version=" + host.PublishedVersion.ToString(CultureInfo.InvariantCulture) + ";rejectedDue=" + host.RejectedDue.ToString(CultureInfo.InvariantCulture));

        HostTickResult next = host.Tick(350);
        bool cert350aOk = host.TryGetCertificate(first, out SafetyCertificate cert350a);
        bool cert350bOk = host.TryGetCertificate(second, out SafetyCertificate cert350b);
        Check.Assert(next.Status == HostTickStatus.Advanced && next.ProcessedDue == 2 && host.ProcessedDueCount == 4
            && cert350aOk && cert350a.IssuedTick == 350 && cert350a.ExpiresTick == 450
            && cert350bOk && cert350b.IssuedTick == 350 && cert350b.ExpiresTick == 450
            && host.PublishedBatches.Count == 0 && host.RejectedDue == 0,
            "on." + tag + ".backlog.secondDueRenewsBoth",
            "processed=" + next.ProcessedDue.ToString(CultureInfo.InvariantCulture) + ";total=" + host.ProcessedDueCount.ToString(CultureInfo.InvariantCulture)
            + ";certA=" + cert350a.ExpiresTick.ToString(CultureInfo.InvariantCulture) + ";certB=" + cert350b.ExpiresTick.ToString(CultureInfo.InvariantCulture)
            + ";rejectedDue=" + host.RejectedDue.ToString(CultureInfo.InvariantCulture));
    }

    private static void RunStationaryWake(DeadlineProviderKind provider, string tag, string expectedProviderId)
    {
        using DeadlineAoiHost host = NewHost(provider, 23, Fixture.DefaultOnOptions());
        EntityHandle entity = host.Add(220, new Position(2.0, 0.0, 4.0), box);
        MotionPlan still = new MotionPlan(new Position(0.0, 0.0, 0.0), 2000, 1, MotionTrust.GuaranteedLinear);
        WriteStatus stillStatus = host.SetMotion(entity, still);
        bool cert200 = host.TryGetCertificate(entity, out SafetyCertificate cert0) && cert0.IssuedTick == 0 && cert0.ExpiresTick == 200
            && cert0.EffectiveHorizonTicks == 200;
        bool parked = !host.TryGetAppointment(entity, out _);
        Check.Assert(stillStatus == WriteStatus.Queued && cert200 && parked && host.BoundaryPredictionCount == 1 && host.IssuedCertificateCount == 1
            && host.CertificateCount == 1 && host.ProviderId == expectedProviderId
            && host.TryGetPublishedEntity(entity, out HostEntitySnapshot snap0) && snap0.HasPlan && Oracle.SamePlan(snap0.Plan, still),
            "on." + tag + ".stationary.parkedWithCertificateNoTicket",
            "status=" + stillStatus + ";cert=" + cert0.IssuedTick.ToString(CultureInfo.InvariantCulture) + ":" + cert0.ExpiresTick.ToString(CultureInfo.InvariantCulture)
            + ";parked=" + parked + ";pred=" + host.BoundaryPredictionCount.ToString(CultureInfo.InvariantCulture)
            + ";issued=" + host.IssuedCertificateCount.ToString(CultureInfo.InvariantCulture));

        HostTickResult tick50 = host.Tick(50);
        WriteStatus same50 = host.SetPosition(entity, new Position(2.0, 0.0, 4.0));
        bool certKept = host.TryGetCertificate(entity, out SafetyCertificate certStay) && certStay == cert0;
        Check.Assert(tick50.Status == HostTickStatus.Advanced && tick50.ProcessedDue == 0 && same50 == WriteStatus.Queued && certKept
            && host.PoseOnlySampleCount == 1 && host.RecheckSampleCount == 0 && host.RecheckCount == 1 && host.CertificateCount == 1
            && host.PublishedVersion == 1 && !host.TryGetAppointment(entity, out _),
            "on." + tag + ".stationary.inWindowSamplePoseOnly",
            "same=" + same50 + ";poseOnly=" + host.PoseOnlySampleCount.ToString(CultureInfo.InvariantCulture)
            + ";recheckSamples=" + host.RecheckSampleCount.ToString(CultureInfo.InvariantCulture)
            + ";recheck=" + host.RecheckCount.ToString(CultureInfo.InvariantCulture) + ";certKept=" + certKept);

        HostTickResult tick200 = host.Tick(200);
        WriteStatus at200 = host.SetPosition(entity, new Position(2.0, 0.0, 4.0));
        bool cert400 = host.TryGetCertificate(entity, out SafetyCertificate certAt200) && certAt200.IssuedTick == 200 && certAt200.ExpiresTick == 400;
        Check.Assert(tick200.Status == HostTickStatus.Advanced && tick200.ProcessedDue == 0 && at200 == WriteStatus.Queued && cert400
            && host.RecheckSampleCount == 1 && host.RecheckCount == 2 && host.PoseOnlySampleCount == 1 && host.BoundaryPredictionCount == 2
            && host.IssuedCertificateCount == 2 && host.CertificateCount == 1 && !host.TryGetAppointment(entity, out _),
            "on." + tag + ".stationary.expirySampleRechecksAndRenewsParked",
            "at200=" + at200 + ";cert=" + certAt200.IssuedTick.ToString(CultureInfo.InvariantCulture) + ":" + certAt200.ExpiresTick.ToString(CultureInfo.InvariantCulture)
            + ";recheckSamples=" + host.RecheckSampleCount.ToString(CultureInfo.InvariantCulture) + ";recheck=" + host.RecheckCount.ToString(CultureInfo.InvariantCulture)
            + ";pred=" + host.BoundaryPredictionCount.ToString(CultureInfo.InvariantCulture));

        HostTickResult tick220 = host.Tick(220);
        MotionPlan wakePlan = new MotionPlan(new Position(5.0, 0.0, 0.0), 5000, 2, MotionTrust.GuaranteedLinear);
        WriteStatus wake = host.SetMotion(entity, wakePlan);
        bool wakeCert = host.TryGetCertificate(entity, out SafetyCertificate certWake) && certWake.IssuedTick == 220 && certWake.ExpiresTick == 420;
        bool wakeAppt = host.TryGetAppointment(entity, out EntityAppointment apptWake) && apptWake.DueTick == 420 && apptWake.MotionRevision == 2
            && apptWake.Ticket.IsIssued;
        Check.Assert(tick220.Status == HostTickStatus.Advanced && wake == WriteStatus.Queued && wakeCert && wakeAppt
            && host.ExpansionCount == 1 && host.CertificateCount == 1 && host.ProcessedDueCount == 0,
            "on." + tag + ".stationary.wakeArmsTicket",
            "wake=" + wake + ";cert=" + certWake.IssuedTick.ToString(CultureInfo.InvariantCulture) + ":" + certWake.ExpiresTick.ToString(CultureInfo.InvariantCulture)
            + ";appt=" + apptWake.DueTick.ToString(CultureInfo.InvariantCulture) + ";ticket=" + apptWake.Ticket.IsIssued
            + ";exp=" + host.ExpansionCount.ToString(CultureInfo.InvariantCulture));
    }

    private static void RunCancelAndReuse(DeadlineProviderKind provider, string tag, string expectedProviderId)
    {
        using DeadlineAoiHost host = NewHost(provider, 24, Fixture.DefaultOnOptions());
        EntityHandle oldHandle = host.Add(230, new Position(7.0, 0.0, 4.0), box);
        host.SetMotion(oldHandle, Fixture.Plan1());
        bool beforeRemove = host.TryGetAppointment(oldHandle, out EntityAppointment appointment) && appointment.DueTick == 100 && appointment.Ticket.IsIssued
            && host.TryGetCertificate(oldHandle, out SafetyCertificate cert) && cert.ExpiresTick == 100;
        long versionBefore = host.PublishedVersion;
        host.ClearPublishedBatches();
        WriteStatus removed = host.Remove(oldHandle);
        HostTickResult tick = host.Tick(100);
        bool staleRejected = host.SetPosition(oldHandle, new Position(2.0, 0.0, 4.0)) == WriteStatus.InvalidHandle
            && host.SetMotion(oldHandle, Fixture.Plan1()) == WriteStatus.InvalidHandle && host.Remove(oldHandle) == WriteStatus.InvalidHandle;
        Check.Assert(beforeRemove && removed == WriteStatus.Queued && !host.TryGetPublishedEntity(oldHandle, out _)
            && !host.TryGetCertificate(oldHandle, out _) && !host.TryGetAppointment(oldHandle, out _) && host.CertificateCount == 0
            && host.PublishedVersion == versionBefore + 1 && tick.Status == HostTickStatus.Advanced && tick.ProcessedDue == 0
            && host.ProcessedDueCount == 0 && host.RejectedDue == 0 && staleRejected && host.ProviderId == expectedProviderId,
            "on." + tag + ".lifecycle.removeCancelsTicketWithoutStaleDelivery",
            "removed=" + removed + ";version=" + versionBefore.ToString(CultureInfo.InvariantCulture) + "->" + host.PublishedVersion.ToString(CultureInfo.InvariantCulture)
            + ";tickDue=" + tick.ProcessedDue.ToString(CultureInfo.InvariantCulture) + ";rejectedDue=" + host.RejectedDue.ToString(CultureInfo.InvariantCulture)
            + ";staleRejected=" + staleRejected);

        EntityHandle newHandle = host.Add(230, new Position(2.0, 0.0, 4.0), box);
        bool reusedSlot = newHandle.Slot == oldHandle.Slot;
        bool oldRejectedAfter = host.SetPosition(oldHandle, new Position(2.5, 0.0, 4.0)) == WriteStatus.InvalidHandle
            && host.Remove(oldHandle) == WriteStatus.InvalidHandle;
        bool newSnapOk = host.TryGetPublishedEntity(newHandle, out HostEntitySnapshot newSnap);
        Check.Assert(newHandle != default(EntityHandle) && newHandle != oldHandle && newHandle.Generation > oldHandle.Generation
            && newSnapOk && newSnap.X == 2.0 && newSnap.PoseVersion == 1
            && !host.TryGetCertificate(newHandle, out _) && !host.TryGetAppointment(newHandle, out _) && oldRejectedAfter,
            "on." + tag + ".lifecycle.reuseSameSlotNewGenerationNoStaleTicket",
            "old=" + oldHandle.Slot.ToString(CultureInfo.InvariantCulture) + "/" + oldHandle.Generation.ToString(CultureInfo.InvariantCulture)
            + ";new=" + newHandle.Slot.ToString(CultureInfo.InvariantCulture) + "/" + newHandle.Generation.ToString(CultureInfo.InvariantCulture)
            + ";sameSlot=" + reusedSlot + ";oldRejected=" + oldRejectedAfter + ";newX=" + newSnap.X.ToString(CultureInfo.InvariantCulture));

        long versionBeforeStaged = host.PublishedVersion;
        WriteStatus staged = host.StageSetPosition(newHandle, new Position(2.5, 0.0, 4.0));
        int pending = host.PendingOperationCount;
        host.AbortPending();
        bool aborted = host.PendingOperationCount == 0 && host.TryGetPublishedEntity(newHandle, out HostEntitySnapshot unchanged) && unchanged.X == 2.0
            && host.PublishedVersion == versionBeforeStaged;
        Check.Assert(staged == WriteStatus.Queued && pending == 1 && aborted,
            "on." + tag + ".lifecycle.abortPendingPreservesCommittedState",
            "staged=" + staged + ";pending=" + pending.ToString(CultureInfo.InvariantCulture) + ";aborted=" + aborted
            + ";version=" + host.PublishedVersion.ToString(CultureInfo.InvariantCulture));
    }
}

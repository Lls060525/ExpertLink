using System.Net;
using ExpertLink.Data;
using ExpertLink.Models;
using ExpertLink.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace ExpertLink.Controllers;

// BOOKING: interactive slot selection, booking, payment (simulated gateway),
// e-receipt, reschedule and cancellation (by client).
[Authorize(Roles = "Client")]
public class BookingController(AppDbContext db, SlotService slots, NotificationService ns, EmailService email, StripeService stripe, AuditService audit, VoucherService vouchers,
    CalendarService calendar) : Controller
{
    private int Me => User.GetUserId();

    public const int FreeCancelHours = 24;      // full refund if cancelled >= 24h before
    public const int MaxReschedules = 2;

    private Task<Service?> FindService(int serviceId) =>
        db.Services.Include(s => s.Consultant).ThenInclude(c => c.Category)
          .FirstOrDefaultAsync(s => s.Id == serviceId && s.IsActive && s.Consultant.IsApproved && s.Consultant.IsActive);

    // =======================================================================
    // AJAX: available slots for a service on a date  (also used by reschedule)
    // =======================================================================
    // Number of back-to-back sessions: from the booking being rescheduled, otherwise from the request (1 or 2)
    private async Task<int> SessionsFor(int exclude, int sessions)
    {
        if (exclude > 0)
        {
            var n = await db.Appointments.Where(a => a.Id == exclude && a.ClientId == Me).Select(a => (int?)a.Sessions).FirstOrDefaultAsync();
            if (n != null) return n.Value;
        }
        return Math.Clamp(sessions, 1, BookVM.MaxSessions);
    }

    [AllowAnonymous]
    public async Task<IActionResult> Slots(int serviceId, DateOnly date, int exclude = 0, int sessions = 1)
    {
        await slots.ExpireUnpaidAsync();
        var s = await FindService(serviceId);
        if (s == null) return NotFound();
        var list = await slots.GetSlotsAsync(s, date, Me, exclude, await SessionsFor(exclude, sessions));
        bool off = await db.TimeOffs.AnyAsync(t => t.ConsultantId == s.ConsultantId && t.Date == date && (t.StartTime == null || t.EndTime == null));
        return Json(new { date = date.ToString("dddd, d MMMM yyyy"), off, slots = list });
    }

    // AJAX: which days in a month have free slots (for calendar highlighting)
    [AllowAnonymous]
    public async Task<IActionResult> Month(int serviceId, int year, int month, int exclude = 0, int sessions = 1)
    {
        var s = await FindService(serviceId);
        if (s == null || month < 1 || month > 12 || year < 2000 || year > 2100) return NotFound();
        var n = await SessionsFor(exclude, sessions);
        var result = new Dictionary<string, int>();
        var first = new DateOnly(year, month, 1);
        for (var d = first; d.Month == month; d = d.AddDays(1))
        {
            var list = await slots.GetSlotsAsync(s, d, Me, exclude, n);
            result[d.ToString("yyyy-MM-dd")] = list.Count(x => x.Available);
        }
        return Json(result);
    }

    // =======================================================================
    // Book
    // =======================================================================
    public async Task<IActionResult> Book(int id)   // id = serviceId
    {
        var s = await FindService(id);
        if (s == null) return NotFound();
        if (!s.Schedulable)
        {
            TempData["Error"] = $"{s.Name} is only available as \"Pay & Consult Now\".";
            return RedirectToAction("Details", "Consultants", new { id = s.ConsultantId });
        }
        var vm = new BookVM { ServiceId = s.Id, Service = s };
        if (s.AllowOnline && !s.AllowInPerson) vm.Mode = ConsultationMode.Online;
        if (!s.AllowOnline && s.AllowInPerson) vm.Mode = ConsultationMode.InPerson;
        return View(vm);
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> Book(BookVM vm)
    {
        await slots.ExpireUnpaidAsync();
        var s = await FindService(vm.ServiceId);
        if (s == null) return NotFound();
        if (!s.Schedulable) return RedirectToAction("Book", new { id = s.Id });
        vm.Service = s;

        if (vm.Mode == ConsultationMode.Online && !s.AllowOnline)
            ModelState.AddModelError("Mode", "This service is not available online.");
        if (vm.Mode == ConsultationMode.InPerson && !s.AllowInPerson)
            ModelState.AddModelError("Mode", "This service is not available in person.");
        if (ModelState.IsValid && !await slots.IsSlotAvailableAsync(s, vm.Date!.Value, vm.StartTime!.Value, Me, sessions: vm.Sessions))
            ModelState.AddModelError("StartTime", vm.Sessions > 1
                ? $"Sorry, there is no free {vm.Sessions * s.DurationMinutes}-minute block at this time any more. Please choose another slot."
                : "Sorry, this time slot is no longer available. Please choose another slot.");

        if (!ModelState.IsValid) return View(vm);

        // Back-to-back sessions: one continuous block and one payment (fee x sessions)
        var a = new Appointment
        {
            ClientId = Me,
            ConsultantId = s.ConsultantId,
            ServiceId = s.Id,
            Date = vm.Date!.Value,
            StartTime = vm.StartTime!.Value,
            EndTime = vm.StartTime!.Value.AddMinutes(s.DurationMinutes * vm.Sessions),
            Sessions = vm.Sessions,
            Mode = vm.Mode!.Value,
            Concern = vm.Concern?.Trim(),
            Fee = s.Fee * vm.Sessions,
            Status = AppointmentStatus.Pending,
            CreatedAt = DateTime.Now,
        };
        db.Appointments.Add(a);
        await db.SaveChangesAsync();

        await audit.LogAsync(AuditActions.AppointmentBooked, "Appointment", a.Id, $"{s.Name}{(a.Sessions > 1 ? $" x{a.Sessions}" : "")} on {a.Date:d MMM yyyy} {a.StartTime.Time12()} ({a.Mode.Text()})");
        TempData["Info"] = $"Slot reserved! Please complete payment within {SlotService.UnpaidExpiryMinutes} minutes to secure your booking.";
        return RedirectToAction("Pay", new { id = a.Id });
    }

    // =======================================================================
    // Pay & Consult Now: online session that starts right after payment
    // (no time slot; the consultant must have "Take instant sessions" on)
    // =======================================================================
    private async Task<string?> InstantError(Service s, int excludeAppointmentId = 0)
    {
        if (!s.AllowInstant || !s.AllowOnline) return "This service is not offered as \"Pay & Consult Now\".";
        if (!s.Consultant.AcceptingInstant) return $"{s.Consultant.Name} is not taking instant sessions right now. Please book a scheduled session instead.";
        return await slots.InstantBlockerAsync(s, Me, DateTime.Now, excludeAppointmentId);
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> Instant(int id, string? concern)   // id = serviceId
    {
        await slots.ExpireUnpaidAsync();
        var s = await FindService(id);
        if (s == null) return NotFound();

        // An earlier "Pay & Consult Now" that was never paid is replaced by this one
        var stale = await db.Appointments.Where(x => x.ClientId == Me && x.IsInstant && x.Status == AppointmentStatus.Pending && x.Payment == null).ToListAsync();
        foreach (var x in stale)
        {
            x.Status = AppointmentStatus.Cancelled;
            x.CancelReason = "Replaced by a new Pay & Consult Now request (not paid).";
        }
        if (stale.Count > 0) await db.SaveChangesAsync();

        if (await InstantError(s) is string err)
        {
            TempData["Error"] = err;
            return RedirectToAction("Details", "Consultants", new { id = s.ConsultantId });
        }
        concern = concern?.Trim();
        if (concern?.Length > 500) concern = concern[..500];

        var now = DateTime.Now;
        var start = new TimeOnly(now.Hour, now.Minute);
        var a = new Appointment
        {
            ClientId = Me,
            ConsultantId = s.ConsultantId,
            ServiceId = s.Id,
            IsInstant = true,
            Date = DateOnly.FromDateTime(now),
            StartTime = start,                                  // moved to the payment time when paid
            EndTime = start.AddMinutes(s.DurationMinutes),
            Mode = ConsultationMode.Online,
            Concern = string.IsNullOrWhiteSpace(concern) ? null : concern,
            Fee = s.Fee,
            Status = AppointmentStatus.Pending,
            CreatedAt = now,
        };
        db.Appointments.Add(a);
        await db.SaveChangesAsync();

        await audit.LogAsync(AuditActions.AppointmentBooked, "Appointment", a.Id, $"Pay & Consult Now: {s.Name} with {s.Consultant.Name}");
        TempData["Info"] = $"Pay within {SlotService.InstantUnpaidMinutes} minutes and your session with {s.Consultant.Name} starts right away.";
        return RedirectToAction("Pay", new { id = a.Id });
    }

    // =======================================================================
    // Payment: simulated gateway (Card with Luhn check / FPX / E-Wallet)
    //          or real Stripe Checkout (test mode)
    // =======================================================================
    private Task<Appointment?> FindMine(int id) =>
        db.Appointments.Include(a => a.Consultant).Include(a => a.Service).Include(a => a.Client)
          .Include(a => a.Payment).ThenInclude(p => p!.Voucher)
          .FirstOrDefaultAsync(a => a.Id == id && a.ClientId == Me);

    public async Task<IActionResult> Pay(int id, string? result = null)
    {
        await slots.ExpireUnpaidAsync();
        var a = await FindMine(id);
        if (a == null) return NotFound();
        if (a.Payment != null) return RedirectToAction("Receipt", new { id });
        if (a.Status != AppointmentStatus.Pending)
        {
            TempData["Error"] = "This booking can no longer be paid: " + (a.CancelReason ?? a.Status.Text());
            return RedirectToAction("Details", "Appointment", new { id });
        }
        if (result == "cancelled")
            TempData["Error"] = "Stripe payment was cancelled. You can try again when you are ready.";
        await PreparePayView(a);
        return View(new PaymentVM { AppointmentId = id, Appointment = a, Method = "Stripe" });
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> Pay(PaymentVM vm)
    {
        await slots.ExpireUnpaidAsync();
        var a = await FindMine(vm.AppointmentId);
        if (a == null) return NotFound();
        if (a.Payment != null) return RedirectToAction("Receipt", new { id = a.Id });
        if (a.Status != AppointmentStatus.Pending)
        {
            TempData["Error"] = "This booking has expired. Please book again.";
            return RedirectToAction("Details", "Appointment", new { id = a.Id });
        }
        // ---- voucher (re-checked on the server even though the page already applied it)
        VoucherResult? vr = null;
        if (!string.IsNullOrWhiteSpace(vm.VoucherCode))
        {
            vr = await vouchers.CheckAsync(vm.VoucherCode, a.Fee, Me);
            if (!vr.Ok) ModelState.AddModelError(nameof(vm.VoucherCode), vr.Error!);
        }
        var total = a.Fee - (vr?.Discount ?? 0);

        // ---- Pay & Consult Now: the consultant must still be available right now
        if (a.IsInstant && ModelState.IsValid)
        {
            await db.Entry(a.Service).Reference(x => x.Consultant).LoadAsync();
            if (await InstantError(a.Service, a.Id) is string instantErr)
                ModelState.AddModelError("", instantErr + " You have not been charged.");
        }

        // ---- Stripe Checkout is the only payment method: redirect to Stripe's hosted payment page
        vm.Method = "Stripe";
        string? error = !ModelState.IsValid ? null
                      : !stripe.Enabled ? "Online payment is not available right now (Stripe is not configured). Please try again later."
                      : total < StripeService.MinAmount ? $"The minimum card payment is {Helper.Money(StripeService.MinAmount)}."
                      : null;
        if (ModelState.IsValid && error == null)
        {
            try
            {
                var success = Url.Action("StripeSuccess", "Booking", new { id = a.Id, voucher = vr?.Voucher?.Id }, Request.Scheme)
                              + (vr?.Voucher != null ? "&" : "?") + "session_id={CHECKOUT_SESSION_ID}";
                var cancel = Url.Action("Pay", "Booking", new { id = a.Id, result = "cancelled" }, Request.Scheme)!;
                return Redirect(await stripe.CreateCheckoutAsync(a, total, success, cancel, vr?.Voucher?.Code));
            }
            catch (Stripe.StripeException ex)
            {
                error = "Could not connect to Stripe: " + ex.Message;
            }
        }
        if (error != null) ModelState.AddModelError("", error);
        vm.Appointment = a;
        await PreparePayView(a);
        return View(vm);
    }

    // Data the payment page needs: countdown + vouchers this client can use
    private async Task PreparePayView(Appointment a)
    {
        ViewBag.ExpiresAt = a.CreatedAt.AddMinutes(a.IsInstant ? SlotService.InstantUnpaidMinutes : SlotService.UnpaidExpiryMinutes);
        ViewBag.Vouchers = await vouchers.AvailableAsync(Me, a.Fee);
    }

    // AJAX: "Apply" button on the payment page
    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> ApplyVoucher(int id, string? code)
    {
        var a = await FindMine(id);
        if (a == null || a.Payment != null) return NotFound();
        var r = await vouchers.CheckAsync(code, a.Fee, Me);
        if (!r.Ok) return Json(new { ok = false, message = r.Error });
        var total = a.Fee - r.Discount;
        return Json(new
        {
            ok = true,
            code = r.Voucher!.Code,
            message = r.Voucher.Description ?? r.Voucher.ValueText,
            discount = Helper.Money(r.Discount),
            total = Helper.Money(total),
            stripeOk = total >= StripeService.MinAmount,
        });
    }

    // Stripe redirects the client back here after paying on the Stripe page.
    // The session is read back from Stripe to confirm it was really paid.
    public async Task<IActionResult> StripeSuccess(int id, [FromQuery(Name = "session_id")] string? sessionId, int? voucher)
    {
        var a = await FindMine(id);
        if (a == null) return NotFound();
        if (a.Payment != null) return RedirectToAction("Receipt", new { id });
        if (string.IsNullOrEmpty(sessionId) || !stripe.Enabled) return RedirectToAction("Pay", new { id });

        Stripe.Checkout.Session s;
        try
        {
            s = await stripe.GetSessionAsync(sessionId);
        }
        catch (Stripe.StripeException ex)
        {
            TempData["Error"] = "Could not verify the Stripe payment: " + ex.Message;
            return RedirectToAction("Pay", new { id });
        }
        if (s.ClientReferenceId != a.Id.ToString() || s.PaymentStatus != "paid")
        {
            TempData["Error"] = "The Stripe payment was not completed.";
            return RedirectToAction("Pay", new { id });
        }

        a.Payment = new Payment
        {
            Amount = (s.AmountTotal ?? 0) / 100m,
            Method = "Stripe",
            CardLast4 = s.PaymentIntent?.LatestCharge?.PaymentMethodDetails?.Card?.Last4,
            ReferenceNo = "PAY" + DateTime.Now.ToString("yyMMddHHmmss") + Random.Shared.Next(100, 999),
            StripePaymentIntentId = s.PaymentIntentId,
            PaidAt = DateTime.Now,
            Status = PaymentStatus.Paid,
        };

        // Voucher used for this Stripe payment: the discount is what was not charged
        if (voucher != null && a.Payment.Amount < a.Fee && await db.Vouchers.AnyAsync(v => v.Id == voucher))
        {
            a.Payment.VoucherId = voucher;
            a.Payment.Discount = a.Fee - a.Payment.Amount;
        }

        // Paid on Stripe, but the 30-minute reservation expired in the meantime -> refund automatically
        if (a.Status != AppointmentStatus.Pending)
        {
            bool refunded = await stripe.RefundAsync(s.PaymentIntentId);
            if (refunded)
            {
                a.Payment.Status = PaymentStatus.Refunded;
                a.Payment.RefundedAt = DateTime.Now;
            }
            await db.SaveChangesAsync();
            TempData["Error"] = refunded
                ? "Your reservation expired before the payment was completed, so the payment has been refunded. Please book again."
                : "Your reservation expired before the payment was completed and the automatic refund failed. Please contact us for a refund.";
            return RedirectToAction("Details", "Appointment", new { id });
        }

        if (a.IsInstant)
        {
            // The session starts now: confirmed automatically with a video-call room for both sides
            var now = DateTime.Now;
            a.Date = DateOnly.FromDateTime(now);
            a.StartTime = new TimeOnly(now.Hour, now.Minute);
            a.EndTime = a.StartTime.AddMinutes(a.Service.DurationMinutes);
            if (a.EndTime <= a.StartTime) a.EndTime = new TimeOnly(23, 59);   // never wrap past midnight
            a.Status = AppointmentStatus.Confirmed;
            a.MeetingLink = InstantMeetingLink(a);
            a.Reminder24Sent = a.Reminder1Sent = true;     // no reminders for a session that is already starting
            await db.SaveChangesAsync();
            await ns.NotifyAsync(a.ConsultantId, $"**{a.Client.Name}** paid for an INSTANT session {a.Reference} · join now", $"/Appointment/Details/{a.Id}");
            SendReceipt(a);
            await audit.LogAsync(AuditActions.InstantSessionStarted, "Appointment", a.Id, $"{a.Reference}: {Helper.Money(a.Payment.Amount)} by Stripe ({a.Payment.ReferenceNo}), {a.Service.DurationMinutes} min");
            TempData["Info"] = $"Payment successful! Your session has started - press Join to enter the video call. {a.Consultant.Name} has been notified.";
            return RedirectToAction("Details", "Appointment", new { id });
        }

        await db.SaveChangesAsync();
        await ns.NotifyAsync(a.ConsultantId, $"**{a.Client.Name}** booked {a.Reference} · {a.Date:d MMM}, {a.StartTime.Time12()}", $"/Appointment/Details/{a.Id}");
        SendReceipt(a);

        await audit.LogAsync(AuditActions.PaymentMade, "Appointment", a.Id, $"{Helper.Money(a.Payment!.Amount)} by Stripe ({a.Payment.ReferenceNo})"
            + (a.Payment.Discount > 0 ? $", voucher discount -{Helper.Money(a.Payment.Discount)}" : ""));
        TempData["Info"] = "Stripe payment successful! Your booking is awaiting the consultant's confirmation.";
        return RedirectToAction("Receipt", new { id });
    }

    // Video-call room for instant sessions (Jitsi Meet needs no account; the room name is unguessable)
    private static string InstantMeetingLink(Appointment a) => $"https://meet.jit.si/ExpertLink-{a.Reference}-{a.CheckInCode[..12]}";

    // =======================================================================
    // E-receipt (printable page + e-mail)
    // =======================================================================
    public async Task<IActionResult> Receipt(int id)
    {
        var a = await FindMine(id);
        if (a == null || a.Payment == null) return NotFound();
        return View(a);
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> EmailReceipt(int id)
    {
        var a = await FindMine(id);
        if (a == null || a.Payment == null) return NotFound();
        bool sent = SendReceipt(a);
        TempData["Info"] = sent ? $"E-receipt sent to {a.Client.Email}." : "SMTP is not configured - the e-receipt was saved to the MailDrop folder instead.";
        return RedirectToAction("Receipt", new { id });
    }

    private bool SendReceipt(Appointment a)
    {
        var p = a.Payment!;
        var link = Url.Action("Details", "Appointment", new { id = a.Id }, Request.Scheme)!;
        var rows = new[]
        {
            ("Booking Ref.", a.Reference),
            ("Consultant", a.Consultant.Name),
            ("Service", a.Service.Name),
            ("Date & Time", $"{a.Date:dddd, d MMM yyyy}, {a.StartTime.Time12()} - {a.EndTime.Time12()}" + (a.IsInstant ? " (Pay & Consult Now)" : "")),
            ("Sessions", a.Sessions > 1 ? $"{a.Sessions} x {a.Service.DurationMinutes} min (back-to-back)" : $"{a.TotalMinutes} min"),
            ("Mode", a.Mode.Text()),
            ("Payment Method", p.Method + (p.CardLast4 != null ? $" (**** {p.CardLast4})" : "")),
            ("Payment Ref.", p.ReferenceNo),
            ("Paid At", p.PaidAt.ToString("d MMM yyyy, h:mm tt")),
            ("Session Fee", Helper.Money(a.Fee)),
            ("Voucher Discount", p.Discount > 0 ? "-" + Helper.Money(p.Discount) : "-"),
            ("Amount Paid", Helper.Money(p.Amount)),
        };
        var table = "<table style='width:100%;border-collapse:collapse'>" +
            string.Concat(rows.Select(r => $"<tr><td style='padding:6px 0;color:#64748b'>{r.Item1}</td><td style='padding:6px 0;text-align:right'><b>{WebUtility.HtmlEncode(r.Item2)}</b></td></tr>")) +
            "</table>";
        var body = EmailService.Template("Payment receipt",
            $"<p>Hi {WebUtility.HtmlEncode(a.Client.Name)},</p><p>Thank you for your booking. Here is your e-receipt. Show the QR code on the appointment page when you arrive for in-person sessions.</p>{table}",
            "View Appointment", link);
        return email.Send(a.Client.Email, $"ExpertLink e-receipt {a.Reference}", body);
    }

    // =======================================================================
    // Reschedule (>= 24 hours before, max 2 times)
    // =======================================================================
    private string? CannotChange(Appointment a, string action)
    {
        if (a.Status is not (AppointmentStatus.Pending or AppointmentStatus.Confirmed))
            return $"Only pending or confirmed appointments can be {action}.";
        if (a.IsInstant && action == "rescheduled")
            return "\"Pay & Consult Now\" sessions cannot be rescheduled.";
        if (a.Payment == null) return null;
        if (a.StartDateTime < DateTime.Now.AddHours(FreeCancelHours) && action == "rescheduled")
            return $"Appointments can only be rescheduled at least {FreeCancelHours} hours in advance.";
        return null;
    }

    public async Task<IActionResult> Reschedule(int id)
    {
        var a = await FindMine(id);
        if (a == null) return NotFound();
        var err = CannotChange(a, "rescheduled") ?? (a.RescheduleCount >= MaxReschedules ? $"An appointment can only be rescheduled {MaxReschedules} times." : null);
        if (err != null)
        {
            TempData["Error"] = err;
            return RedirectToAction("Details", "Appointment", new { id });
        }
        return View(new RescheduleVM { AppointmentId = id, Appointment = a });
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> Reschedule(RescheduleVM vm)
    {
        var a = await FindMine(vm.AppointmentId);
        if (a == null) return NotFound();
        var err = CannotChange(a, "rescheduled") ?? (a.RescheduleCount >= MaxReschedules ? $"An appointment can only be rescheduled {MaxReschedules} times." : null);
        if (err != null)
        {
            TempData["Error"] = err;
            return RedirectToAction("Details", "Appointment", new { id = a.Id });
        }

        if (ModelState.IsValid && !await slots.IsSlotAvailableAsync(a.Service, vm.Date!.Value, vm.StartTime!.Value, Me, a.Id, a.Sessions))
            ModelState.AddModelError("StartTime", "Sorry, this time slot is not available. Please choose another slot.");
        if (ModelState.IsValid && vm.Date == a.Date && vm.StartTime == a.StartTime)
            ModelState.AddModelError("StartTime", "Please choose a different date or time.");
        if (!ModelState.IsValid)
        {
            vm.Appointment = a;
            return View(vm);
        }

        var old = $"{a.Date:d MMM} {a.StartTime.Time12()}";
        a.Date = vm.Date!.Value;
        a.StartTime = vm.StartTime!.Value;
        a.EndTime = a.StartTime.AddMinutes(a.Service.DurationMinutes * a.Sessions);
        a.RescheduleCount++;
        a.Reminder24Sent = false;               // new time -> new reminders
        a.Reminder1Sent = false;
        a.Status = AppointmentStatus.Pending;   // consultant needs to re-confirm the new time
        a.CheckInCode = Guid.NewGuid().ToString("N");
        await db.SaveChangesAsync();

        await calendar.SendUpdateAsync(a, CalendarService.Change.Rescheduled);   // updated .ics (same UID, higher SEQUENCE)
        await ns.NotifyAsync(a.ConsultantId, $"**{a.Client.Name}** rescheduled {a.Reference} to {a.Date:d MMM}, {a.StartTime.Time12()} · please confirm", $"/Appointment/Details/{a.Id}");
        await audit.LogAsync(AuditActions.AppointmentRescheduled, "Appointment", a.Id, $"{a.Reference}: {old} -> {a.Date:d MMM} {a.StartTime.Time12()}");
        TempData["Info"] = "Appointment rescheduled. The consultant will confirm the new time.";
        return RedirectToAction("Details", "Appointment", new { id = a.Id });
    }

    // =======================================================================
    // Cancel (full refund if >= 24 hours before)
    // =======================================================================
    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> Cancel(ReasonVM vm)
    {
        var a = await FindMine(vm.AppointmentId);
        if (a == null) return NotFound();
        var err = CannotChange(a, "cancelled");
        if (err == null && !ModelState.IsValid) err = "Please state a reason for cancelling (max 300 characters).";
        if (err != null)
        {
            TempData["Error"] = err;
            return RedirectToAction("Details", "Appointment", new { id = a.Id });
        }

        // Pay & Consult Now cancelled before the consultant joined -> always a full refund
        bool instantFree = a.IsInstant && a.ConsultantJoinedAt == null;
        bool refund = a.Payment != null && (instantFree || a.StartDateTime >= DateTime.Now.AddHours(FreeCancelHours));
        a.Status = AppointmentStatus.Cancelled;
        a.CancelReason = vm.Reason.Trim();
        if (refund)
        {
            a.Payment!.Status = PaymentStatus.Refunded;
            a.Payment.RefundedAt = DateTime.Now;
        }
        // Paid through Stripe -> refund through the Stripe API as well
        bool stripeFailed = refund && a.Payment!.StripePaymentIntentId != null && !await stripe.RefundAsync(a.Payment.StripePaymentIntentId);
        await db.SaveChangesAsync();

        if (a.Payment != null)
        {
            await ns.NotifyAsync(a.ConsultantId, $"**{a.Client.Name}** cancelled {a.Reference} · {a.Date:d MMM}, {a.StartTime.Time12()}", $"/Appointment/Details/{a.Id}");
            await calendar.SendUpdateAsync(a, CalendarService.Change.Cancelled);   // removes the event from both calendars
        }

        await audit.LogAsync(AuditActions.AppointmentCancelled, "Appointment", a.Id,
            $"{a.Reference}: {(a.Payment == null ? "unpaid" : refund ? "refunded " + Helper.Money(a.Payment!.Amount) : "no refund")}. Reason: {a.CancelReason}");
        TempData["Info"] = a.Payment == null
            ? "Booking cancelled."
            : refund ? $"Appointment cancelled. A full refund of {Helper.Money(a.Payment.Amount)} will be credited within 5-7 working days."
                     : a.IsInstant ? "Session cancelled. No refund is given because the consultant had already joined."
                     : $"Appointment cancelled. No refund is given for cancellations less than {FreeCancelHours} hours before the session.";
        if (stripeFailed) TempData["Error"] = "The Stripe refund could not be processed automatically. Please contact us.";
        return RedirectToAction("Details", "Appointment", new { id = a.Id });
    }
}

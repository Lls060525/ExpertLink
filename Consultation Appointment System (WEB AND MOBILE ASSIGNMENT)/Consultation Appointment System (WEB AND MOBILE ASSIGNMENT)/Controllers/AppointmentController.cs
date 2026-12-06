using System.Net;
using System.Text;
using ExpertLink.Data;
using ExpertLink.Models;
using ExpertLink.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace ExpertLink.Controllers;

// APPOINTMENT MAINTENANCE: listing/history, details (QR e-ticket, chat),
// consultant processing (confirm / reject / check-in / complete / no-show),
// client review.
[Authorize]
public class AppointmentController(AppDbContext db, SlotService slots, NotificationService ns, EmailService email, StripeService stripe, AuditService audit,
    CalendarService calendar, ConductService conduct) : Controller
{
    private int Me => User.GetUserId();

    // Online sessions: "Join" opens from 15 minutes before the start.
    // The client can report a consultant no-show once the grace period has passed.
    public const int JoinEarlyMinutes = 15;
    public const int NoShowGraceMinutes = 15;          // scheduled sessions: after the start time
    public const int InstantGraceMinutes = 10;         // Pay & Consult Now: after payment
    public const int NoShowReportHours = 48;           // how long after the end it can still be reported

    // When the consultant can be reported as a no-show (null = not an online paid session)
    public static DateTime? NoShowReportFrom(Appointment a) =>
        a.Mode != ConsultationMode.Online || a.Payment == null ? null
        : a.IsInstant ? a.StartDateTime.AddMinutes(InstantGraceMinutes)
        : a.StartDateTime.AddMinutes(NoShowGraceMinutes);

    public static bool CanReportConsultantNoShow(Appointment a, DateTime now) =>
        NoShowReportFrom(a) is DateTime from && now >= from && now <= a.EndDateTime.AddHours(NoShowReportHours) &&
        a.Status is AppointmentStatus.Pending or AppointmentStatus.Confirmed &&
        a.ConsultantJoinedAt == null && a.Payment!.Status == PaymentStatus.Paid;

    public static bool CanJoin(Appointment a, DateTime now) =>
        a.Mode == ConsultationMode.Online && a.MeetingLink != null &&
        a.Status is AppointmentStatus.Confirmed or AppointmentStatus.CheckedIn &&
        now >= a.StartDateTime.AddMinutes(-JoinEarlyMinutes) && now <= a.EndDateTime;

    // Appointments the current user is allowed to see
    private IQueryable<Appointment> Visible()
    {
        var q = db.Appointments.Include(a => a.Client).Include(a => a.Consultant).Include(a => a.Service).Include(a => a.Payment).AsQueryable();
        if (User.IsInRole("Admin")) return q;
        if (User.IsInRole("Consultant")) return q.Where(a => a.ConsultantId == Me);
        return q.Where(a => a.ClientId == Me);
    }

    // =======================================================================
    // List (tabs: upcoming / pending / past / cancelled) with paging
    // =======================================================================
    public async Task<IActionResult> Index(string tab = "upcoming", string? status = null, string? search = null, int page = 1)
    {
        await slots.ExpireUnpaidAsync();
        if (User.IsInRole("Admin")) return RedirectToAction("Appointments", "Admin");

        var today = DateOnly.FromDateTime(DateTime.Now);
        var q = Visible();
        if (status == "Pending") tab = "pending";

        // Consultants only see bookings that have been paid
        if (User.IsInRole("Consultant")) q = q.Where(a => a.Payment != null);

        q = tab switch
        {
            "pending" => q.Where(a => a.Status == AppointmentStatus.Pending && a.Date >= today),
            "past" => q.Where(a => a.Status == AppointmentStatus.Completed || a.Status == AppointmentStatus.NoShow ||
                                   (a.Date < today && (a.Status == AppointmentStatus.Confirmed || a.Status == AppointmentStatus.CheckedIn))),
            "cancelled" => q.Where(a => a.Status == AppointmentStatus.Cancelled || a.Status == AppointmentStatus.Rejected || a.Status == AppointmentStatus.ConsultantNoShow),
            _ => q.Where(a => a.Date >= today && (a.Status == AppointmentStatus.Confirmed || a.Status == AppointmentStatus.CheckedIn ||
                                                  a.Status == AppointmentStatus.Pending))
        };

        if (!string.IsNullOrWhiteSpace(search))
        {
            var s = search.Trim();
            q = q.Where(a => a.Client.Name.Contains(s) || a.Consultant.Name.Contains(s) || a.Service.Name.Contains(s));
        }

        q = tab is "past" or "cancelled"
            ? q.OrderByDescending(a => a.Date).ThenByDescending(a => a.StartTime)
            : q.OrderBy(a => a.Date).ThenBy(a => a.StartTime);

        ViewBag.Tab = tab;
        ViewBag.Search = search;
        var mine = User.IsInRole("Consultant") ? db.Appointments.Where(a => a.ConsultantId == Me && a.Payment != null) : db.Appointments.Where(a => a.ClientId == Me);
        ViewBag.PendingCount = await mine.CountAsync(a => a.Status == AppointmentStatus.Pending && a.Date >= today);

        return View(await PagedList<Appointment>.CreateAsync(q, page, 8));
    }

    // =======================================================================
    // Details (QR e-ticket, chat, actions)
    // =======================================================================
    public async Task<IActionResult> Details(int id)
    {
        var a = await Visible().Include(x => x.Review).Include(x => x.Consultant.Category).FirstOrDefaultAsync(x => x.Id == id);
        if (a == null) return NotFound();

        ViewBag.Messages = await db.ChatMessages.Include(m => m.Sender)
            .Where(m => m.AppointmentId == id).OrderBy(m => m.SentAt).ToListAsync();
        ViewBag.CanChat = !User.IsInRole("Admin") && a.Status is not (AppointmentStatus.Cancelled or AppointmentStatus.Rejected) && a.Payment != null;
        ViewBag.Reports = await db.SessionReports.Where(r => r.AppointmentId == id).OrderByDescending(r => r.CreatedAt).ToListAsync();
        return View(a);
    }

    // =======================================================================
    // Add to calendar: standard iCalendar (.ics) file for Outlook / Apple /
    // Google Calendar, with a 1-hour pop-up alarm. Works for client and consultant.
    // =======================================================================
    public async Task<IActionResult> Calendar(int id)
    {
        var a = await Visible().FirstOrDefaultAsync(x => x.Id == id);
        if (a == null) return NotFound();
        if (a.Payment == null || a.Status is not (AppointmentStatus.Pending or AppointmentStatus.Confirmed or AppointmentStatus.CheckedIn))
        {
            TempData["Error"] = "Only upcoming paid appointments can be added to a calendar.";
            return RedirectToAction("Details", new { id });
        }

        var url = Url.Action("Details", "Appointment", new { id = a.Id }, Request.Scheme)!;
        // Same UID + current SEQUENCE as the e-mailed invites -> importing again updates the event
        var bytes = CalendarService.Build(a, User.IsInRole("Consultant"), "PUBLISH", url, email.FromAddress);
        return File(bytes, "text/calendar", $"{a.Reference}.ics");
    }

    // =======================================================================
    // Consultant actions
    // =======================================================================
    private async Task<Appointment?> FindForConsultant(int id) =>
        User.IsInRole("Consultant")
            ? await db.Appointments.Include(a => a.Client).Include(a => a.Service).Include(a => a.Payment).Include(a => a.Consultant)
                .FirstOrDefaultAsync(a => a.Id == id && a.ConsultantId == Me)
            : null;

    [HttpPost, Authorize(Roles = "Consultant"), ValidateAntiForgeryToken]
    public async Task<IActionResult> Confirm(ConfirmVM vm)
    {
        var a = await FindForConsultant(vm.AppointmentId);
        if (a == null) return NotFound();
        if (a.Status != AppointmentStatus.Pending || a.Payment == null)
        {
            TempData["Error"] = "Only paid, pending appointments can be confirmed.";
            return RedirectToAction("Details", new { id = a.Id });
        }
        if (a.Mode == ConsultationMode.Online && string.IsNullOrWhiteSpace(vm.MeetingLink))
            ModelState.AddModelError("MeetingLink", "Please provide a meeting link for online sessions.");
        if (!ModelState.IsValid)
        {
            TempData["Error"] = string.Join(" ", ModelState.Values.SelectMany(v => v.Errors).Select(e => e.ErrorMessage));
            return RedirectToAction("Details", new { id = a.Id });
        }

        a.Status = AppointmentStatus.Confirmed;
        a.MeetingLink = string.IsNullOrWhiteSpace(vm.MeetingLink) ? null : vm.MeetingLink.Trim();
        await db.SaveChangesAsync();

        await ns.NotifyAsync(a.ClientId, $"**{a.Consultant.Name}** confirmed {a.Reference} · {a.Date:d MMM}, {a.StartTime.Time12()}", $"/Appointment/Details/{a.Id}");
        var link = Url.Action("Details", "Appointment", new { id = a.Id }, Request.Scheme)!;
        email.Send(a.Client.Email, $"Appointment confirmed - {a.Reference}", EmailService.Template("Your appointment is confirmed",
            $"<p>Hi {WebUtility.HtmlEncode(a.Client.Name)},</p><p><b>{WebUtility.HtmlEncode(a.Consultant.Name)}</b> has confirmed your <b>{WebUtility.HtmlEncode(a.Service.Name)}</b> session on <b>{a.Date:dddd, d MMM yyyy}</b> at <b>{a.StartTime.Time12()}</b> ({a.Mode.Text()}).</p>" +
            (a.MeetingLink != null ? $"<p>Meeting link: <a href='{WebUtility.HtmlEncode(a.MeetingLink)}'>{WebUtility.HtmlEncode(a.MeetingLink)}</a></p>" : "<p>Please show your QR e-ticket at the reception when you arrive.</p>"),
            "View Appointment", link));
        await calendar.SendUpdateAsync(a, CalendarService.Change.Confirmed);

        await audit.LogAsync(AuditActions.AppointmentConfirmed, "Appointment", a.Id, $"{a.Reference} on {a.Date:d MMM yyyy} {a.StartTime.Time12()} ({a.Mode.Text()})");
        TempData["Info"] = $"{a.Reference} confirmed.";
        return RedirectToAction("Details", new { id = a.Id });
    }

    [HttpPost, Authorize(Roles = "Consultant"), ValidateAntiForgeryToken]
    public async Task<IActionResult> Reject(ReasonVM vm)
    {
        var a = await FindForConsultant(vm.AppointmentId);
        if (a == null) return NotFound();
        if (a.Status is not (AppointmentStatus.Pending or AppointmentStatus.Confirmed) || !ModelState.IsValid)
        {
            TempData["Error"] = !ModelState.IsValid ? "Please state a reason." : "This appointment can no longer be rejected.";
            return RedirectToAction("Details", new { id = a.Id });
        }

        a.Status = AppointmentStatus.Rejected;
        a.CancelReason = vm.Reason.Trim();
        if (a.Payment != null)
        {
            a.Payment.Status = PaymentStatus.Refunded;   // consultant-initiated -> always full refund
            a.Payment.RefundedAt = DateTime.Now;
        }
        // Paid through Stripe -> refund through the Stripe API as well
        bool stripeFailed = a.Payment?.StripePaymentIntentId != null && !await stripe.RefundAsync(a.Payment.StripePaymentIntentId);
        await db.SaveChangesAsync();

        await ns.NotifyAsync(a.ClientId, $"**{a.Consultant.Name}** declined {a.Reference} · full refund issued", $"/Appointment/Details/{a.Id}");
        email.Send(a.Client.Email, $"Appointment not accepted - {a.Reference}", EmailService.Template("Appointment not accepted",
            $"<p>Hi {WebUtility.HtmlEncode(a.Client.Name)},</p><p>Unfortunately {WebUtility.HtmlEncode(a.Consultant.Name)} is unable to take your session on {a.Date:d MMM yyyy} at {a.StartTime.Time12()}.</p><p>Reason: <i>{WebUtility.HtmlEncode(a.CancelReason)}</i></p><p>A full refund of <b>{Helper.Money(a.Payment?.Amount ?? a.Fee)}</b> has been issued.</p>"));

        await calendar.SendUpdateAsync(a, CalendarService.Change.Cancelled);
        await audit.LogAsync(AuditActions.AppointmentRejected, "Appointment", a.Id, $"{a.Reference} refunded {Helper.Money(a.Payment?.Amount ?? a.Fee)}. Reason: {a.CancelReason}");
        TempData["Info"] = $"{a.Reference} rejected and refunded.";
        if (stripeFailed) TempData["Error"] = "The Stripe refund could not be processed automatically - please refund it in the Stripe Dashboard.";
        return RedirectToAction("Details", new { id = a.Id });
    }

    [HttpPost, Authorize(Roles = "Consultant"), ValidateAntiForgeryToken]
    public async Task<IActionResult> Complete(CompleteVM vm)
    {
        var a = await FindForConsultant(vm.AppointmentId);
        if (a == null) return NotFound();
        if (a.Status is not (AppointmentStatus.Confirmed or AppointmentStatus.CheckedIn) || a.StartDateTime > DateTime.Now)
        {
            TempData["Error"] = "Only confirmed sessions that have started can be marked as completed.";
            return RedirectToAction("Details", new { id = a.Id });
        }
        if (!ModelState.IsValid)
        {
            TempData["Error"] = string.Join(" ", ModelState.Values.SelectMany(v => v.Errors).Select(e => e.ErrorMessage));
            return RedirectToAction("Details", new { id = a.Id });
        }

        a.Status = AppointmentStatus.Completed;
        a.SessionNotes = vm.SessionNotes.Trim();
        a.CheckedInAt ??= DateTime.Now;
        await db.SaveChangesAsync();

        await ns.NotifyAsync(a.ClientId, $"**{a.Consultant.Name}** completed {a.Reference} · leave a review", $"/Appointment/Details/{a.Id}#review");
        await audit.LogAsync(AuditActions.AppointmentCompleted, "Appointment", a.Id, a.Reference);
        TempData["Info"] = $"{a.Reference} marked as completed.";
        return RedirectToAction("Details", new { id = a.Id });
    }

    [HttpPost, Authorize(Roles = "Consultant"), ValidateAntiForgeryToken]
    public async Task<IActionResult> NoShow(int id)
    {
        var a = await FindForConsultant(id);
        if (a == null) return NotFound();
        if (a.Status != AppointmentStatus.Confirmed || a.StartDateTime.AddMinutes(15) > DateTime.Now)
        {
            TempData["Error"] = "You can only mark a confirmed appointment as no-show 15 minutes after its start time.";
            return RedirectToAction("Details", new { id = a.Id });
        }
        if (a.ClientJoinedAt != null)
        {
            TempData["Error"] = $"The client joined this online session at {a.ClientJoinedAt:h:mm tt}, so it cannot be marked as a no-show.";
            return RedirectToAction("Details", new { id = a.Id });
        }
        a.Status = AppointmentStatus.NoShow;
        await db.SaveChangesAsync();
        await ns.NotifyAsync(a.ClientId, $"**{a.Consultant.Name}** marked you as no-show · {a.Reference}", $"/Appointment/Details/{a.Id}");
        await audit.LogAsync(AuditActions.AppointmentNoShow, "Appointment", a.Id, a.Reference);
        TempData["Info"] = $"{a.Reference} marked as no-show.";
        return RedirectToAction("Details", new { id = a.Id });
    }

    // =======================================================================
    // QR code check-in (consultant scans the client's e-ticket with webcam)
    // =======================================================================
    [Authorize(Roles = "Consultant")]
    public IActionResult Scanner() => View();

    [HttpPost, Authorize(Roles = "Consultant"), ValidateAntiForgeryToken]
    public async Task<IActionResult> CheckIn(string code)
    {
        // QR content format: "EXL:{appointmentId}:{checkInCode}"
        var parts = (code ?? "").Trim().Split(':');
        if (parts.Length != 3 || parts[0] != "EXL" || !int.TryParse(parts[1], out var id))
            return Json(new { ok = false, message = "This is not a valid ExpertLink e-ticket." });

        var a = await db.Appointments.Include(x => x.Client).Include(x => x.Service)
            .FirstOrDefaultAsync(x => x.Id == id && x.CheckInCode == parts[2]);
        if (a == null)
            return Json(new { ok = false, message = "E-ticket not found or no longer valid." });
        if (a.ConsultantId != Me)
            return Json(new { ok = false, message = "This appointment belongs to another consultant." });
        if (a.Status == AppointmentStatus.CheckedIn)
            return Json(new { ok = false, message = $"{a.Client.Name} has already checked in at {a.CheckedInAt:h:mm tt}." });
        if (a.Status != AppointmentStatus.Confirmed)
            return Json(new { ok = false, message = $"Appointment status is {a.Status.Text()} - cannot check in." });
        if (a.Date != DateOnly.FromDateTime(DateTime.Now))
            return Json(new { ok = false, message = $"This appointment is on {a.Date:d MMM yyyy}, not today." });

        a.Status = AppointmentStatus.CheckedIn;
        a.CheckedInAt = DateTime.Now;
        await db.SaveChangesAsync();
        await audit.LogAsync(AuditActions.CheckedIn, "Appointment", a.Id, $"{a.Reference} - {a.Client.Name} (QR scan)");
        await ns.NotifyAsync(a.ClientId, $"**{a.Consultant.Name}** checked you in · {a.Reference}", $"/Appointment/Details/{a.Id}");

        return Json(new
        {
            ok = true,
            message = $"Checked in: {a.Client.Name}",
            detail = $"{a.Reference} · {a.Service.Name} · {a.StartTime.Time12()} - {a.EndTime.Time12()}",
            url = Url.Action("Details", new { id = a.Id })
        });
    }

    // =======================================================================
    // Online session: "Join" records when the client / consultant joined
    // (used for no-show handling), then opens the meeting link.
    // =======================================================================
    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> Join(int id)
    {
        var a = await Visible().FirstOrDefaultAsync(x => x.Id == id);
        if (a == null || User.IsInRole("Admin")) return NotFound();
        var now = DateTime.Now;
        if (!CanJoin(a, now))
        {
            TempData["Error"] = a.MeetingLink == null
                ? "The meeting link is not available yet."
                : now < a.StartDateTime.AddMinutes(-JoinEarlyMinutes)
                    ? $"You can join from {a.StartDateTime.AddMinutes(-JoinEarlyMinutes):h:mm tt} ({JoinEarlyMinutes} minutes before the start)."
                    : "This session can no longer be joined.";
            return RedirectToAction("Details", new { id });
        }

        bool consultant = User.IsInRole("Consultant");
        bool first = consultant ? a.ConsultantJoinedAt == null : a.ClientJoinedAt == null;
        if (consultant) a.ConsultantJoinedAt ??= now;
        else a.ClientJoinedAt ??= now;
        await db.SaveChangesAsync();

        if (first)
        {
            await audit.LogAsync(AuditActions.SessionJoined, "Appointment", a.Id, $"{a.Reference}: {(consultant ? "consultant" : "client")} joined at {now:h:mm tt}");
            await ns.NotifyAsync(consultant ? a.ClientId : a.ConsultantId,
                $"**{(consultant ? a.Consultant.Name : a.Client.Name)}** joined the online session {a.Reference}", $"/Appointment/Details/{a.Id}");
        }
        return Redirect(a.MeetingLink!);
    }

    // =======================================================================
    // Client reports that the consultant did not join an online session:
    // full refund + a no-show strike for the consultant.
    // =======================================================================
    [HttpPost, Authorize(Roles = "Client"), ValidateAntiForgeryToken]
    public async Task<IActionResult> ReportNoShow(int id)
    {
        var a = await db.Appointments.Include(x => x.Client).Include(x => x.Consultant).Include(x => x.Service).Include(x => x.Payment)
            .FirstOrDefaultAsync(x => x.Id == id && x.ClientId == Me);
        if (a == null) return NotFound();
        var now = DateTime.Now;
        if (!CanReportConsultantNoShow(a, now))
        {
            TempData["Error"] = a.ConsultantJoinedAt != null
                ? $"{a.Consultant.Name} joined this session at {a.ConsultantJoinedAt:h:mm tt}. If something else went wrong, please use \"Report a problem\"."
                : NoShowReportFrom(a) is DateTime from && now < from
                    ? $"Please wait until {from:h:mm tt}. If the consultant has not joined by then, you can report it here."
                    : "This session cannot be reported as a consultant no-show.";
            return RedirectToAction("Details", new { id });
        }

        a.Status = AppointmentStatus.ConsultantNoShow;
        a.CancelReason = $"The consultant did not join the online session (reported by the client {now:d MMM yyyy, h:mm tt}).";
        a.Payment!.Status = PaymentStatus.Refunded;
        a.Payment.RefundedAt = now;
        bool stripeFailed = a.Payment.StripePaymentIntentId != null && !await stripe.RefundAsync(a.Payment.StripePaymentIntentId);
        var report = new SessionReport
        {
            AppointmentId = a.Id,
            ReporterId = Me,
            Reason = "Consultant did not join the online session (no-show).",
            Status = stripeFailed ? ReportStatus.Open : ReportStatus.Resolved,
            AdminNote = stripeFailed
                ? "Automatic: no-show strike added. The Stripe refund FAILED - please refund it in the Stripe Dashboard."
                : $"Automatic: full refund of {Helper.Money(a.Payment.Amount)} issued and a no-show strike added.",
            CreatedAt = now,
            ResolvedAt = stripeFailed ? null : now,
        };
        db.SessionReports.Add(report);
        await db.SaveChangesAsync();

        await conduct.AddStrikeAsync(a.Consultant, a);
        email.Send(a.Client.Email, $"Refund for {a.Reference} - consultant did not join", EmailService.Template("We're sorry your consultant did not show up",
            $"<p>Hi {WebUtility.HtmlEncode(a.Client.Name)},</p><p>{WebUtility.HtmlEncode(a.Consultant.Name)} did not join your online session on {a.Date:d MMM yyyy} at {a.StartTime.Time12()}.</p>" +
            $"<p>A <b>full refund of {Helper.Money(a.Payment.Amount)}</b> has been issued. Your report reference is <b>{report.Reference}</b>.</p>"));
        if (stripeFailed)
            await ns.NotifyAdminsAsync($"**Stripe refund failed** for {a.Reference} (consultant no-show) · {report.Reference}", $"/Admin/SessionReports?search={report.Reference}");
        await audit.LogAsync(AuditActions.ConsultantNoShow, "Appointment", a.Id,
            $"{a.Reference}: {a.Consultant.Name} did not join, refunded {Helper.Money(a.Payment.Amount)}, strike {a.Consultant.NoShowStrikes} ({report.Reference})");

        TempData["Info"] = $"Thank you for letting us know. A full refund of {Helper.Money(a.Payment.Amount)} has been issued (report {report.Reference}).";
        if (stripeFailed) TempData["Error"] = "The Stripe refund could not be processed automatically. The admin has been notified and will refund you manually.";
        return RedirectToAction("Details", new { id });
    }

    // =======================================================================
    // "Report a problem" (client) -> SessionReport reviewed by the admin
    // =======================================================================
    [HttpPost, Authorize(Roles = "Client"), ValidateAntiForgeryToken]
    public async Task<IActionResult> ReportProblem(ReportProblemVM vm)
    {
        var a = await db.Appointments.Include(x => x.Client).FirstOrDefaultAsync(x => x.Id == vm.AppointmentId && x.ClientId == Me);
        if (a == null) return NotFound();
        if (!ModelState.IsValid)
        {
            TempData["Error"] = string.Join(" ", ModelState.Values.SelectMany(v => v.Errors).Select(e => e.ErrorMessage));
            return RedirectToAction("Details", new { id = a.Id });
        }
        if (await db.SessionReports.CountAsync(x => x.AppointmentId == a.Id && x.ReporterId == Me && x.Status == ReportStatus.Open) >= 3)
        {
            TempData["Error"] = "You already have 3 open reports for this appointment. Please wait for the admin to review them.";
            return RedirectToAction("Details", new { id = a.Id });
        }

        var r = new SessionReport { AppointmentId = a.Id, ReporterId = Me, Reason = vm.Reason.Trim(), CreatedAt = DateTime.Now };
        db.SessionReports.Add(r);
        await db.SaveChangesAsync();

        await ns.NotifyAdminsAsync($"**{a.Client.Name}** reported a problem with {a.Reference} · {r.Reference}", $"/Admin/SessionReports?search={r.Reference}");
        await audit.LogAsync(AuditActions.ProblemReported, "SessionReport", r.Id, $"{r.Reference} for {a.Reference}: {r.Reason}");
        TempData["Info"] = $"Your report {r.Reference} has been sent to the ExpertLink admin. We will get back to you soon.";
        return RedirectToAction("Details", new { id = a.Id });
    }

    // =======================================================================
    // Review (client, after completed session)
    // =======================================================================
    [HttpPost, Authorize(Roles = "Client"), ValidateAntiForgeryToken]
    public async Task<IActionResult> Review(ReviewVM vm)
    {
        var a = await db.Appointments.Include(x => x.Review).Include(x => x.Client)
            .FirstOrDefaultAsync(x => x.Id == vm.AppointmentId && x.ClientId == Me);
        if (a == null) return NotFound();
        if (a.Status != AppointmentStatus.Completed || a.Review != null)
        {
            TempData["Error"] = "You can only review a completed session once.";
            return RedirectToAction("Details", new { id = a.Id });
        }
        if (!ModelState.IsValid)
        {
            TempData["Error"] = string.Join(" ", ModelState.Values.SelectMany(v => v.Errors).Select(e => e.ErrorMessage));
            return RedirectToAction("Details", new { id = a.Id });
        }

        a.Review = new Review { Rating = vm.Rating!.Value, Comment = vm.Comment?.Trim(), CreatedAt = DateTime.Now };
        await db.SaveChangesAsync();
        await ns.NotifyAsync(a.ConsultantId, $"**{a.Client.Name}** rated you {vm.Rating}/5 · {a.Reference}", "/Consultant/Reviews");

        await audit.LogAsync(AuditActions.ReviewPosted, "Appointment", a.Id, $"{vm.Rating}-star review for {a.Reference}");
        TempData["Info"] = "Thank you for your review!";
        return RedirectToAction("Details", new { id = a.Id });
    }
}

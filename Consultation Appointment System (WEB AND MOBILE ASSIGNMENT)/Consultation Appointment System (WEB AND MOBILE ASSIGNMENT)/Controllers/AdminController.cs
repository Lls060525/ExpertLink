using System.Net;
using System.Text;
using ExpertLink.Data;
using ExpertLink.Models;
using ExpertLink.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace ExpertLink.Controllers;

// ADMIN: dashboard & reports, user maintenance, consultant approval,
// appointment overview, review moderation.
[Authorize(Roles = "Admin")]
public class AdminController(AppDbContext db, Helper hp, EmailService email, NotificationService ns, AuditService audit, ConductService conduct) : Controller
{
    // =======================================================================
    // Dashboard + charts
    // =======================================================================
    public async Task<IActionResult> Dashboard()
    {
        var now = DateTime.Now;
        var monthStart = new DateOnly(now.Year, now.Month, 1);
        var today = DateOnly.FromDateTime(now);
        var paid = db.Payments.Where(p => p.Status == PaymentStatus.Paid);

        var vm = new DashboardVM
        {
            Clients = await db.Clients.CountAsync(),
            Consultants = await db.Consultants.CountAsync(c => c.IsApproved),
            PendingApprovals = await db.Consultants.CountAsync(c => !c.IsApproved && c.IsActive),
            AppointmentsThisMonth = await db.Appointments.CountAsync(a => a.Date >= monthStart && a.Date < monthStart.AddMonths(1)),
            UpcomingAppointments = await db.Appointments.CountAsync(a => a.Date >= today &&
                (a.Status == AppointmentStatus.Pending || a.Status == AppointmentStatus.Confirmed)),
            RevenueThisMonth = await paid.Where(p => p.PaidAt >= monthStart.ToDateTime(TimeOnly.MinValue)).SumAsync(p => (decimal?)p.Amount) ?? 0,
            TotalRevenue = await paid.SumAsync(p => (decimal?)p.Amount) ?? 0,
            AverageRating = await db.Reviews.AverageAsync(r => (double?)r.Rating) ?? 0,
            Recent = await db.Appointments.Include(a => a.Client).Include(a => a.Consultant).Include(a => a.Service)
                .OrderByDescending(a => a.CreatedAt).Take(8).ToListAsync(),
            AwaitingApproval = await db.Consultants.Include(c => c.Category)
                .Where(c => !c.IsApproved && c.IsActive).OrderBy(c => c.CreatedAt).ToListAsync(),
            PhotosToVerify = await db.Consultants.CountAsync(c => c.IsActive && c.PhotoURL != null && c.PhotoStatus == PhotoStatus.Pending),
            FlaggedConsultants = await db.Consultants.CountAsync(c => c.IsActive && c.FlaggedForReview),
            OpenReports = await db.SessionReports.CountAsync(r => r.Status == ReportStatus.Open),
        };
        return View(vm);
    }

    // AJAX: data for Chart.js
    public async Task<IActionResult> ChartData(int months = 6)
    {
        months = Math.Clamp(months, 3, 12);
        var now = DateTime.Now;
        var from = new DateOnly(now.Year, now.Month, 1).AddMonths(-(months - 1));

        var appts = await db.Appointments
            .Where(a => a.Date >= from)
            .Select(a => new { a.Date, a.Status, Amount = a.Payment != null ? a.Payment.Amount : 0, Category = a.Consultant.Category!.Name, Paid = a.Payment != null && a.Payment.Status == PaymentStatus.Paid })
            .ToListAsync();

        var labels = new List<string>();
        var bookings = new List<int>();
        var revenue = new List<decimal>();
        for (int i = 0; i < months; i++)
        {
            var m = from.AddMonths(i);
            labels.Add(m.ToString("MMM yyyy"));
            var inMonth = appts.Where(a => a.Date.Year == m.Year && a.Date.Month == m.Month).ToList();
            bookings.Add(inMonth.Count);
            revenue.Add(inMonth.Where(a => a.Paid).Sum(a => a.Amount));
        }

        var status = appts.GroupBy(a => a.Status)
            .Select(g => new { label = g.Key.Text(), count = g.Count() })
            .OrderByDescending(x => x.count).ToList();

        var byCategory = appts.Where(a => a.Paid).GroupBy(a => a.Category ?? "Uncategorised")
            .Select(g => new { label = g.Key, revenue = g.Sum(a => a.Amount) })
            .OrderByDescending(x => x.revenue).ToList();

        var topConsultants = await db.Consultants
            .Where(c => c.IsApproved)
            .Select(c => new
            {
                c.Name,
                Sessions = c.Appointments.Count(a => a.Status == AppointmentStatus.Completed && a.Date >= from),
                Rating = c.Appointments.Where(a => a.Review != null).Average(a => (double?)a.Review!.Rating) ?? 0
            })
            .OrderByDescending(c => c.Sessions).Take(5).ToListAsync();

        return Json(new { labels, bookings, revenue, status, byCategory, topConsultants });
    }

    // Export appointments report as CSV (opens in Excel)
    // Server-side check of a From / To filter (the page also checks it in the browser)
    private static string? DateRangeError(DateOnly? from, DateOnly? to) =>
        from != null && to != null && from > to
            ? $"The From date ({from:d MMM yyyy}) cannot be after the To date ({to:d MMM yyyy})."
            : null;

    public async Task<IActionResult> ExportAppointments(DateOnly? from, DateOnly? to)
    {
        if (DateRangeError(from, to) is string rangeError)
        {
            TempData["Error"] = rangeError + " Nothing was exported.";
            return RedirectToAction("Appointments", new { from = from?.ToString("yyyy-MM-dd"), to = to?.ToString("yyyy-MM-dd") });
        }
        var q = db.Appointments.Include(a => a.Client).Include(a => a.Consultant).Include(a => a.Service).Include(a => a.Payment).AsQueryable();
        if (from != null) q = q.Where(a => a.Date >= from);
        if (to != null) q = q.Where(a => a.Date <= to);
        var list = await q.OrderBy(a => a.Date).ThenBy(a => a.StartTime).ToListAsync();

        static string Csv(string? s) => "\"" + (s ?? "").Replace("\"", "\"\"") + "\"";
        var sb = new StringBuilder();
        sb.AppendLine("Reference,Date,Start,End,Client,Consultant,Service,Mode,Status,Fee (RM),Payment,Payment Status");
        foreach (var a in list)
        {
            sb.AppendLine(string.Join(",",
                a.Reference, a.Date.ToString("yyyy-MM-dd"), a.StartTime.ToString("HH:mm"), a.EndTime.ToString("HH:mm"),
                Csv(a.Client.Name), Csv(a.Consultant.Name), Csv(a.Service.Name), a.Mode.Text(), a.Status.Text(),
                a.Fee.ToString("0.00"), a.Payment?.Method ?? "-", a.Payment?.Status.ToString() ?? "Unpaid"));
        }
        await audit.LogAsync(AuditActions.DataExported, "Appointment", null,
            $"Appointments CSV ({list.Count} rows, {from?.ToString("d MMM yyyy") ?? "start"} - {to?.ToString("d MMM yyyy") ?? "now"})");
        var bytes = Encoding.UTF8.GetPreamble().Concat(Encoding.UTF8.GetBytes(sb.ToString())).ToArray();
        return File(bytes, "text/csv", $"appointments_{DateTime.Now:yyyyMMdd}.csv");
    }

    // =======================================================================
    // User maintenance (AJAX search / filter / sort / paging)
    // =======================================================================
    public async Task<IActionResult> Users(string? search, string? role, string? status, string sort = "newest", int page = 1)
    {
        IQueryable<User> q = db.Users;

        if (!string.IsNullOrWhiteSpace(search))
        {
            var s = search.Trim();
            q = q.Where(u => u.Name.Contains(s) || u.Email.Contains(s) || (u.Phone != null && u.Phone.Contains(s)));
        }
        q = role switch
        {
            "Admin" => q.Where(u => u is Admin),
            "Consultant" => q.Where(u => u is Consultant),
            "Client" => q.Where(u => u is Client),
            _ => q
        };
        q = status switch
        {
            "active" => q.Where(u => u.IsActive),
            "inactive" => q.Where(u => !u.IsActive),
            "pending" => q.Where(u => u is Consultant && !((Consultant)u).IsApproved),
            "photo" => q.Where(u => u is Consultant && u.PhotoURL != null && ((Consultant)u).PhotoStatus == PhotoStatus.Pending),
            "flagged" => q.Where(u => u is Consultant && ((Consultant)u).FlaggedForReview),
            "unverified" => q.Where(u => !u.EmailVerified),
            "locked" => q.Where(u => u.LockoutEnd != null && u.LockoutEnd > DateTime.Now),
            _ => q
        };
        q = sort switch
        {
            "name" => q.OrderBy(u => u.Name),
            "name_desc" => q.OrderByDescending(u => u.Name),
            "email" => q.OrderBy(u => u.Email),
            "oldest" => q.OrderBy(u => u.CreatedAt),
            _ => q.OrderByDescending(u => u.CreatedAt)
        };

        ViewBag.Search = search;
        ViewBag.Role = role;
        ViewBag.Status = status;
        ViewBag.Sort = sort;

        var result = await PagedList<User>.CreateAsync(q, page, 10);
        if (Request.Headers.XRequestedWith == "XMLHttpRequest")
            return PartialView("_UserTable", result);
        return View(result);
    }

    public async Task<IActionResult> UserDetail(int id)
    {
        var u = await db.Users.FindAsync(id);
        if (u == null) return NotFound();

        if (u is Consultant c)
        {
            await db.Entry(c).Reference(x => x.Category).LoadAsync();
            await db.Entry(c).Collection(x => x.Services).LoadAsync();
            await db.Entry(c).Collection(x => x.Certificates).LoadAsync();
            ViewBag.Appointments = await db.Appointments.Include(a => a.Client).Include(a => a.Service)
                .Where(a => a.ConsultantId == id).OrderByDescending(a => a.Date).Take(10).ToListAsync();
        }
        else if (u is Client)
        {
            ViewBag.Appointments = await db.Appointments.Include(a => a.Consultant).Include(a => a.Service)
                .Where(a => a.ClientId == id).OrderByDescending(a => a.Date).Take(10).ToListAsync();
        }
        return View(u);
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> ToggleActive(int id)
    {
        var u = await db.Users.FindAsync(id);
        if (u == null) return NotFound();
        if (u.Id == User.GetUserId())
        {
            TempData["Error"] = "You cannot deactivate your own account.";
            return RedirectToAction("UserDetail", new { id });
        }
        u.IsActive = !u.IsActive;
        await db.SaveChangesAsync();
        await audit.LogAsync(u.IsActive ? AuditActions.UserActivated : AuditActions.UserDeactivated, "User", u.Id, $"{u.Name} ({u.Email})");
        TempData["Info"] = $"{u.Name} has been {(u.IsActive ? "activated" : "deactivated")}.";
        return RedirectToAction("UserDetail", new { id });
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> Unlock(int id)
    {
        var u = await db.Users.FindAsync(id);
        if (u == null) return NotFound();
        u.LockoutEnd = null;
        u.FailedLoginCount = 0;
        await db.SaveChangesAsync();
        await audit.LogAsync(AuditActions.UserUnlocked, "User", u.Id, $"{u.Name} ({u.Email})");
        TempData["Info"] = $"{u.Name}'s account has been unlocked.";
        return RedirectToAction("UserDetail", new { id });
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> Approve(int id, bool approve)
    {
        var c = await db.Consultants.FindAsync(id);
        if (c == null) return NotFound();

        if (approve)
        {
            // The profile photo must have been checked (real human face) before the account is approved
            if (c.PhotoURL == null || c.PhotoStatus != PhotoStatus.Approved)
            {
                TempData["Error"] = c.PhotoURL == null
                    ? $"{c.Name} has no profile photo yet. A verified photo of their face is required before approval."
                    : "Please verify the consultant's profile photo (Approve Photo) before approving the account.";
                return RedirectToAction("UserDetail", new { id });
            }
            c.IsApproved = true;
            await db.SaveChangesAsync();
            await ns.NotifyAsync(c.Id, "**ExpertLink Admin** approved your consultant profile · you are now listed", "/Consultant/Dashboard");
            email.Send(c.Email, "Your ExpertLink consultant application is approved",
                EmailService.Template("Application approved", $"<p>Hi {WebUtility.HtmlEncode(c.Name)},</p><p>Your consultant profile is now visible to clients. Remember to set up your services and weekly availability so clients can book you.</p>"));
            await audit.LogAsync(AuditActions.ConsultantApproved, "User", c.Id, $"{c.Name} ({c.Email})");
            TempData["Info"] = $"{c.Name} has been approved.";
        }
        else
        {
            c.IsApproved = false;
            c.IsActive = false;
            await db.SaveChangesAsync();
            email.Send(c.Email, "Your ExpertLink consultant application",
                EmailService.Template("Application not approved", $"<p>Hi {WebUtility.HtmlEncode(c.Name)},</p><p>We are unable to approve your consultant application at this time. Please contact us for more information.</p>"));
            await audit.LogAsync(AuditActions.ConsultantRejected, "User", c.Id, $"{c.Name} ({c.Email})");
            TempData["Info"] = $"{c.Name}'s application has been rejected.";
        }
        return RedirectToAction("UserDetail", new { id });
    }

    public IActionResult CreateUser() => View(new CreateUserVM());

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> CreateUser(CreateUserVM vm)
    {
        var mail = (vm.Email ?? "").Trim().ToLower();
        if (await db.Users.AnyAsync(u => u.Email == mail))
            ModelState.AddModelError("Email", "This email has already been registered.");
        if (!ModelState.IsValid) return View(vm);

        User u = vm.Role == "Admin" ? new Admin() : new Client();
        u.Name = vm.Name.Trim();
        u.Email = mail;
        u.Phone = vm.Phone;
        u.Hash = hp.HashPassword(vm.Password);
        u.EmailVerified = true;
        db.Users.Add(u);
        await db.SaveChangesAsync();

        email.Send(u.Email, "Your ExpertLink account",
            EmailService.Template("An account has been created for you",
                $"<p>Hi {WebUtility.HtmlEncode(u.Name)},</p><p>An administrator created a <b>{u.Role}</b> account for you. Log in with this email and the temporary password given to you, then change your password.</p>"));

        await audit.LogAsync(AuditActions.UserCreated, "User", u.Id, $"{u.Role} account for {u.Name} ({u.Email})");
        TempData["Info"] = $"{u.Role} account for {u.Name} created.";
        return RedirectToAction("Users");
    }

    // =======================================================================
    // Appointments overview
    // =======================================================================
    public async Task<IActionResult> Appointments(string? search, AppointmentStatus? status, DateOnly? from, DateOnly? to, int page = 1)
    {
        var q = db.Appointments.Include(a => a.Client).Include(a => a.Consultant).Include(a => a.Service).Include(a => a.Payment).AsQueryable();
        if (!string.IsNullOrWhiteSpace(search))
        {
            var s = search.Trim();
            q = q.Where(a => a.Client.Name.Contains(s) || a.Consultant.Name.Contains(s) || a.Service.Name.Contains(s));
        }
        if (status != null) q = q.Where(a => a.Status == status);

        // Invalid range -> show the error and list nothing, instead of silently ignoring the dates
        var dateError = DateRangeError(from, to);
        ViewBag.DateError = dateError;
        if (dateError != null) q = q.Where(a => false);
        else
        {
            if (from != null) q = q.Where(a => a.Date >= from);
            if (to != null) q = q.Where(a => a.Date <= to);
        }

        ViewBag.Search = search;
        ViewBag.StatusFilter = status;
        ViewBag.From = from;
        ViewBag.To = to;
        var result = await PagedList<Appointment>.CreateAsync(q.OrderByDescending(a => a.Date).ThenByDescending(a => a.StartTime), page, 15);
        return View(result);
    }

    // =======================================================================
    // Review moderation
    // =======================================================================
    public async Task<IActionResult> Reviews(int? rating, int page = 1)
    {
        var q = db.Reviews.Include(r => r.Appointment).ThenInclude(a => a.Client)
            .Include(r => r.Appointment).ThenInclude(a => a.Consultant).AsQueryable();
        if (rating != null) q = q.Where(r => r.Rating == rating);
        ViewBag.Rating = rating;
        var result = await PagedList<Review>.CreateAsync(q.OrderByDescending(r => r.CreatedAt), page, 10);
        return View(result);
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> DeleteReview(int id)
    {
        var r = await db.Reviews.FindAsync(id);
        if (r != null)
        {
            db.Reviews.Remove(r);
            await db.SaveChangesAsync();
            await audit.LogAsync(AuditActions.ReviewDeleted, "Appointment", r.AppointmentId, $"Removed {r.Rating}-star review: {r.Comment}");
            TempData["Info"] = "Review removed.";
        }
        return RedirectToAction("Reviews");
    }

    // =======================================================================
    // Summary report: on-screen preview + PDF (QuestPDF)
    // =======================================================================
    public async Task<IActionResult> Report(DateOnly? from, DateOnly? to, [FromServices] ReportService reports)
    {
        var (f, t, error) = ReportService.Range(from, to);
        ViewBag.RangeError = error;
        var data = await reports.BuildAdminAsync(f, t, User.Identity?.Name ?? "Admin");
        return View(data);
    }

    public async Task<IActionResult> ReportPdf(DateOnly? from, DateOnly? to, bool download, [FromServices] ReportService reports)
    {
        var (f, t, _) = ReportService.Range(from, to);
        var data = await reports.BuildAdminAsync(f, t, User.Identity?.Name ?? "Admin");
        var pdf = reports.AdminPdf(data);
        await audit.LogAsync(AuditActions.ReportGenerated, "Report", null, $"Business summary {f:d MMM yyyy} - {t:d MMM yyyy}");
        return download
            ? File(pdf, "application/pdf", $"ExpertLink_Business_Report_{f:yyyyMMdd}-{t:yyyyMMdd}.pdf")
            : File(pdf, "application/pdf");   // opens in the browser's PDF viewer
    }

    // =======================================================================
    // Audit log: search / filter / paging + CSV export
    // =======================================================================
    private IQueryable<AuditLog> AuditQuery(string? search, string? type, string? role, DateOnly? from, DateOnly? to)
    {
        var q = db.AuditLogs.AsQueryable();
        if (!string.IsNullOrWhiteSpace(search))
        {
            var s = search.Trim();
            q = q.Where(l => l.UserName.Contains(s) || (l.Details != null && l.Details.Contains(s)) ||
                             (l.EntityId != null && l.EntityId == s) || (l.IpAddress != null && l.IpAddress.Contains(s)));
        }
        if (!string.IsNullOrWhiteSpace(type)) q = q.Where(l => l.Action == type);
        if (!string.IsNullOrWhiteSpace(role)) q = q.Where(l => l.Role == role);
        if (from != null)
        {
            var start = from.Value.ToDateTime(TimeOnly.MinValue);
            q = q.Where(l => l.CreatedAt >= start);
        }
        if (to != null)
        {
            var end = to.Value.AddDays(1).ToDateTime(TimeOnly.MinValue);
            q = q.Where(l => l.CreatedAt < end);
        }
        return q.OrderByDescending(l => l.CreatedAt).ThenByDescending(l => l.Id);
    }

    public async Task<IActionResult> AuditLog(string? search, string? type, string? role, DateOnly? from, DateOnly? to, int page = 1)
    {
        ViewBag.Search = search;
        ViewBag.Type = type;
        ViewBag.Role = role;
        ViewBag.From = from;
        ViewBag.To = to;

        var since = DateTime.Now.AddHours(-24);
        ViewBag.Last24h = await db.AuditLogs.CountAsync(l => l.CreatedAt >= since);
        ViewBag.Failed24h = await db.AuditLogs.CountAsync(l => l.CreatedAt >= since &&
            (l.Action == AuditActions.LoginFailed || l.Action == AuditActions.LoginBlocked || l.Action == AuditActions.AccountLocked));
        ViewBag.Total = await db.AuditLogs.CountAsync();

        var dateError = DateRangeError(from, to);
        ViewBag.DateError = dateError;
        var q = dateError == null ? AuditQuery(search, type, role, from, to) : db.AuditLogs.Where(l => false);
        var result = await PagedList<AuditLog>.CreateAsync(q, page, 20);
        return View(result);
    }

    public async Task<IActionResult> AuditLogCsv(string? search, string? type, string? role, DateOnly? from, DateOnly? to)
    {
        if (DateRangeError(from, to) is string rangeError)
        {
            TempData["Error"] = rangeError + " Nothing was exported.";
            return RedirectToAction("AuditLog", new { search, type, role, from = from?.ToString("yyyy-MM-dd"), to = to?.ToString("yyyy-MM-dd") });
        }
        var list = await AuditQuery(search, type, role, from, to).Take(10000).ToListAsync();

        static string Csv(string? s) => "\"" + (s ?? "").Replace("\"", "\"\"") + "\"";
        var sb = new StringBuilder();
        sb.AppendLine("Time,User,Role,Action,Entity,Entity Id,Details,IP Address");
        foreach (var l in list)
            sb.AppendLine(string.Join(",", l.CreatedAt.ToString("yyyy-MM-dd HH:mm:ss"), Csv(l.UserName), l.Role, Csv(l.Action),
                Csv(l.Entity), Csv(l.EntityId), Csv(l.Details), Csv(l.IpAddress)));

        await audit.LogAsync(AuditActions.DataExported, "AuditLog", null, $"Audit log CSV ({list.Count} rows)");
        var bytes = Encoding.UTF8.GetPreamble().Concat(Encoding.UTF8.GetBytes(sb.ToString())).ToArray();
        return File(bytes, "text/csv", $"audit_log_{DateTime.Now:yyyyMMdd_HHmm}.csv");
    }

    // =======================================================================
    // Consultant profile photo verification (must show a real human face)
    // =======================================================================
    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> VerifyPhoto(int id, bool approve, string? reason)
    {
        var c = await db.Consultants.FindAsync(id);
        if (c == null) return NotFound();
        if (c.PhotoURL == null)
        {
            TempData["Error"] = "This consultant has not uploaded a photo.";
            return RedirectToAction("UserDetail", new { id });
        }
        reason = reason?.Trim();
        if (!approve && string.IsNullOrWhiteSpace(reason))
        {
            TempData["Error"] = "Please give a reason for rejecting the photo (it is shown to the consultant).";
            return RedirectToAction("UserDetail", new { id });
        }
        if (reason?.Length > 300) reason = reason[..300];

        c.PhotoStatus = approve ? PhotoStatus.Approved : PhotoStatus.Rejected;
        c.PhotoRejectReason = approve ? null : reason;
        await db.SaveChangesAsync();

        if (approve)
        {
            await ns.NotifyAsync(c.Id, "**ExpertLink Admin** verified your profile photo", "/Consultant/Profile");
            await audit.LogAsync(AuditActions.PhotoApproved, "User", c.Id, $"{c.Name} ({c.Email})");
            TempData["Info"] = $"{c.Name}'s photo has been verified." + (c.IsApproved ? "" : " You can now approve the account.");
        }
        else
        {
            await ns.NotifyAsync(c.Id, $"**ExpertLink Admin** rejected your profile photo · {reason}", "/Consultant/Profile");
            email.Send(c.Email, "Please upload a new ExpertLink profile photo",
                EmailService.Template("Profile photo not accepted",
                    $"<p>Hi {WebUtility.HtmlEncode(c.Name)},</p><p>Your profile photo could not be accepted: <i>{WebUtility.HtmlEncode(reason)}</i></p>" +
                    "<p>Consultant photos are shown to clients, so they must clearly show your face. Please upload a new photo on your profile page.</p>"));
            await audit.LogAsync(AuditActions.PhotoRejected, "User", c.Id, $"{c.Name}: {reason}");
            TempData["Info"] = $"{c.Name}'s photo has been rejected. They have been asked to upload a new one.";
        }
        return RedirectToAction("UserDetail", new { id });
    }

    // =======================================================================
    // Consultant no-show strikes: warn / reset / deactivate
    // =======================================================================
    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> WarnConsultant(int id)
    {
        var c = await db.Consultants.FindAsync(id);
        if (c == null) return NotFound();
        await conduct.SendWarningAsync(c, $"The ExpertLink admin has reviewed your missed sessions ({c.NoShowStrikes} no-show strike(s)). Further no-shows will lead to your account being deactivated.");
        await audit.LogAsync(AuditActions.ConsultantWarned, "User", c.Id, $"{c.Name}: {c.NoShowStrikes} strike(s)");
        TempData["Info"] = $"A warning has been sent to {c.Name}.";
        return RedirectToAction("UserDetail", new { id });
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> ResetStrikes(int id)
    {
        var c = await db.Consultants.FindAsync(id);
        if (c == null) return NotFound();
        var old = c.NoShowStrikes;
        c.NoShowStrikes = 0;
        c.FlaggedForReview = false;
        await db.SaveChangesAsync();
        await ns.NotifyAsync(c.Id, "**ExpertLink Admin** reset your no-show strikes", "/Consultant/Dashboard");
        await audit.LogAsync(AuditActions.StrikesReset, "User", c.Id, $"{c.Name}: {old} -> 0 strike(s)");
        TempData["Info"] = $"{c.Name}'s no-show strikes have been reset.";
        return RedirectToAction("UserDetail", new { id });
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> DeactivateConsultant(int id)
    {
        var c = await db.Consultants.FindAsync(id);
        if (c == null) return NotFound();
        c.IsActive = false;
        c.AcceptingInstant = false;
        c.FlaggedForReview = false;
        await db.SaveChangesAsync();
        email.Send(c.Email, "Your ExpertLink consultant account has been deactivated",
            EmailService.Template("Account deactivated",
                $"<p>Hi {WebUtility.HtmlEncode(c.Name)},</p><p>Your consultant account has been deactivated after {c.NoShowStrikes} missed session(s). Please contact the ExpertLink admin if you would like to appeal.</p>"));
        await audit.LogAsync(AuditActions.UserDeactivated, "User", c.Id, $"{c.Name} ({c.Email}) - {c.NoShowStrikes} no-show strike(s)");
        TempData["Info"] = $"{c.Name} has been deactivated.";
        return RedirectToAction("UserDetail", new { id });
    }

    // =======================================================================
    // Session reports (problems reported by clients)
    //   search: report ID (RPT-00012 or 12), booking ref (EXL-00005), client / consultant name
    // =======================================================================
    public async Task<IActionResult> SessionReports(string? search, int? consultantId, ReportStatus? status, int page = 1)
    {
        var q = db.SessionReports
            .Include(r => r.Reporter)
            .Include(r => r.Appointment).ThenInclude(a => a.Client)
            .Include(r => r.Appointment).ThenInclude(a => a.Consultant)
            .Include(r => r.Appointment).ThenInclude(a => a.Service)
            .AsQueryable();

        if (!string.IsNullOrWhiteSpace(search))
        {
            var s = search.Trim();
            var rpt = System.Text.RegularExpressions.Regex.Match(s, @"^(?:RPT-?)?0*(\d{1,9})$", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
            var exl = System.Text.RegularExpressions.Regex.Match(s, @"^EXL-?0*(\d{1,9})$", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
            if (exl.Success)
            {
                int apptId = int.Parse(exl.Groups[1].Value);
                q = q.Where(r => r.AppointmentId == apptId);
            }
            else if (rpt.Success)
            {
                // "RPT-00012" or "12": the report with that ID, or the booking with that number
                int n = int.Parse(rpt.Groups[1].Value);
                q = q.Where(r => r.Id == n || r.AppointmentId == n);
            }
            else
            {
                q = q.Where(r => r.Appointment.Client.Name.Contains(s) || r.Appointment.Consultant.Name.Contains(s) || r.Reason.Contains(s));
            }
        }
        if (consultantId != null) q = q.Where(r => r.Appointment.ConsultantId == consultantId);
        if (status != null) q = q.Where(r => r.Status == status);

        ViewBag.Search = search;
        ViewBag.ConsultantId = consultantId;
        ViewBag.Status = status;
        ViewBag.Consultants = await db.Consultants.OrderBy(c => c.Name)
            .Select(c => new Microsoft.AspNetCore.Mvc.Rendering.SelectListItem(c.Name, c.Id.ToString(), c.Id == consultantId)).ToListAsync();
        ViewBag.OpenCount = await db.SessionReports.CountAsync(r => r.Status == ReportStatus.Open);
        ViewBag.Flagged = await db.Consultants.Where(c => c.IsActive && (c.FlaggedForReview || c.NoShowStrikes >= ConductService.WarnAt))
            .OrderByDescending(c => c.NoShowStrikes).ToListAsync();

        var result = await PagedList<SessionReport>.CreateAsync(q.OrderBy(r => r.Status).ThenByDescending(r => r.CreatedAt), page, 15);
        return View(result);
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> UpdateReport(ResolveReportVM vm)
    {
        var r = await db.SessionReports.Include(x => x.Appointment).FirstOrDefaultAsync(x => x.Id == vm.Id);
        if (r == null) return NotFound();
        if (!ModelState.IsValid)
        {
            TempData["Error"] = "Invalid status or the note is too long (max 500 characters).";
            return RedirectToAction("SessionReports");
        }
        r.Status = Enum.Parse<ReportStatus>(vm.Status);
        r.AdminNote = string.IsNullOrWhiteSpace(vm.AdminNote) ? null : vm.AdminNote.Trim();
        r.ResolvedAt = r.Status == ReportStatus.Open ? null : DateTime.Now;
        await db.SaveChangesAsync();

        if (r.Status != ReportStatus.Open)
            await ns.NotifyAsync(r.ReporterId, $"**ExpertLink Admin** {r.Status.ToString().ToLower()} your report {r.Reference}" + (r.AdminNote != null ? $" · {r.AdminNote}" : ""), $"/Appointment/Details/{r.AppointmentId}");
        await audit.LogAsync(AuditActions.ReportUpdated, "SessionReport", r.Id, $"{r.Reference} ({r.Appointment.Reference}) -> {r.Status}" + (r.AdminNote != null ? $": {r.AdminNote}" : ""));
        TempData["Info"] = $"{r.Reference} marked as {r.Status}.";
        return RedirectToAction("SessionReports", new { search = r.Reference });
    }

    // =======================================================================
    // Consultant reports: performance summary of every consultant,
    // filter by specialty and date range, full report / PDF per consultant
    // =======================================================================
    public async Task<IActionResult> ConsultantReports(int? categoryId, DateOnly? from, DateOnly? to, string? search, string sort = "revenue")
    {
        var (f, t, error) = ReportService.Range(from, to);
        ViewBag.RangeError = error;
        ViewBag.From = f;
        ViewBag.To = t;
        ViewBag.CategoryId = categoryId;
        ViewBag.Search = search;
        ViewBag.Sort = sort;
        ViewBag.Categories = new Microsoft.AspNetCore.Mvc.Rendering.SelectList(await db.Categories.OrderBy(c => c.Name).ToListAsync(), "Id", "Name", categoryId);

        var q = db.Consultants.AsQueryable();
        if (categoryId != null) q = q.Where(c => c.CategoryId == categoryId);
        if (!string.IsNullOrWhiteSpace(search))
        {
            var s = search.Trim();
            q = q.Where(c => c.Name.Contains(s) || c.Email.Contains(s) || (c.CustomSpecialty != null && c.CustomSpecialty.Contains(s)));
        }

        var rows = await q.Select(c => new ConsultantSummaryVM
        {
            Id = c.Id,
            Name = c.Name,
            PhotoURL = c.PhotoURL,
            Specialty = c.CustomSpecialty ?? (c.Category != null ? c.Category.Name : null),
            IsActive = c.IsActive,
            IsApproved = c.IsApproved,
            Strikes = c.NoShowStrikes,
            Total = c.Appointments.Count(a => a.Date >= f && a.Date <= t && a.Payment != null),
            Completed = c.Appointments.Count(a => a.Date >= f && a.Date <= t && a.Status == AppointmentStatus.Completed),
            Cancelled = c.Appointments.Count(a => a.Date >= f && a.Date <= t && a.Payment != null &&
                (a.Status == AppointmentStatus.Cancelled || a.Status == AppointmentStatus.Rejected)),
            NoShows = c.Appointments.Count(a => a.Date >= f && a.Date <= t &&
                (a.Status == AppointmentStatus.NoShow || a.Status == AppointmentStatus.ConsultantNoShow)),
            Revenue = c.Appointments.Where(a => a.Date >= f && a.Date <= t && a.Payment != null && a.Payment.Status == PaymentStatus.Paid)
                .Sum(a => (decimal?)a.Payment!.Amount) ?? 0,
            Rating = c.Appointments.Where(a => a.Date >= f && a.Date <= t && a.Review != null).Average(a => (double?)a.Review!.Rating) ?? 0,
            Reviews = c.Appointments.Count(a => a.Date >= f && a.Date <= t && a.Review != null),
        }).ToListAsync();

        rows = sort switch
        {
            "name" => rows.OrderBy(r => r.Name).ToList(),
            "sessions" => rows.OrderByDescending(r => r.Total).ThenBy(r => r.Name).ToList(),
            "completed" => rows.OrderByDescending(r => r.Completed).ThenBy(r => r.Name).ToList(),
            "rating" => rows.OrderByDescending(r => r.Rating).ThenByDescending(r => r.Reviews).ToList(),
            _ => rows.OrderByDescending(r => r.Revenue).ThenBy(r => r.Name).ToList(),
        };
        return View(rows);
    }

    public async Task<IActionResult> ConsultantReport(int id, DateOnly? from, DateOnly? to, [FromServices] ReportService reports)
    {
        var c = await db.Consultants.FindAsync(id);
        if (c == null) return NotFound();
        var (f, t, error) = ReportService.Range(from, to);
        ViewBag.RangeError = error;
        ViewBag.Consultant = c;
        var data = await reports.BuildConsultantAsync(id, f, t);
        data.GeneratedBy = User.Identity?.Name ?? "Admin";
        return View(data);
    }

    public async Task<IActionResult> ConsultantReportPdf(int id, DateOnly? from, DateOnly? to, bool download, [FromServices] ReportService reports)
    {
        var c = await db.Consultants.FindAsync(id);
        if (c == null) return NotFound();
        var (f, t, _) = ReportService.Range(from, to);
        var data = await reports.BuildConsultantAsync(id, f, t);
        data.GeneratedBy = User.Identity?.Name ?? "Admin";
        var pdf = reports.ConsultantPdf(data);
        await audit.LogAsync(AuditActions.ReportGenerated, "Report", id, $"Consultant report for {c.Name}, {f:d MMM yyyy} - {t:d MMM yyyy}");
        var safeName = System.Text.RegularExpressions.Regex.Replace(c.Name, @"[^A-Za-z0-9]+", "_").Trim('_');
        return download
            ? File(pdf, "application/pdf", $"ExpertLink_Consultant_{safeName}_{f:yyyyMMdd}-{t:yyyyMMdd}.pdf")
            : File(pdf, "application/pdf");
    }
}

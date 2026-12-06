using ExpertLink.Data;
using ExpertLink.Models;
using ExpertLink.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Rendering;
using Microsoft.EntityFrameworkCore;

namespace ExpertLink.Controllers;

// CONSULTANT SELF-SERVICE: dashboard, profile & certificates, services,
// weekly availability, time off, reviews.
[Authorize(Roles = "Consultant")]
public class ConsultantController(AppDbContext db, Helper hp, NotificationService ns, AuditService audit) : Controller
{
    private int Me => User.GetUserId();

    // =======================================================================
    // Dashboard
    // =======================================================================
    public async Task<IActionResult> Dashboard()
    {
        var me = await db.Consultants.Include(c => c.Services).Include(c => c.Availabilities)
            .FirstOrDefaultAsync(c => c.Id == Me);
        if (me == null) return RedirectToAction("Login", "Account");

        var today = DateOnly.FromDateTime(DateTime.Now);
        var mine = db.Appointments.Include(a => a.Client).Include(a => a.Service).Where(a => a.ConsultantId == Me);

        ViewBag.Today = await mine.Where(a => a.Date == today &&
                (a.Status == AppointmentStatus.Confirmed || a.Status == AppointmentStatus.CheckedIn || a.Status == AppointmentStatus.Completed))
            .OrderBy(a => a.StartTime).ToListAsync();
        ViewBag.PendingList = await mine.Where(a => a.Status == AppointmentStatus.Pending && a.Payment != null)
            .OrderBy(a => a.Date).ThenBy(a => a.StartTime).Take(5).ToListAsync();
        ViewBag.Upcoming = await mine.CountAsync(a => a.Date > today && a.Status == AppointmentStatus.Confirmed);
        ViewBag.Completed = await mine.CountAsync(a => a.Status == AppointmentStatus.Completed);
        ViewBag.Earnings = await mine.Where(a => a.Status == AppointmentStatus.Completed && a.Date.Month == today.Month && a.Date.Year == today.Year)
            .SumAsync(a => (decimal?)a.Fee) ?? 0;
        ViewBag.Rating = await db.Reviews.Where(r => r.Appointment.ConsultantId == Me).AverageAsync(r => (double?)r.Rating) ?? 0;

        // Setup checklist for new consultants
        ViewBag.NeedsProfile = string.IsNullOrWhiteSpace(me.Bio);
        ViewBag.NeedsServices = !me.Services.Any(s => s.IsActive);
        ViewBag.NeedsAvailability = me.Availabilities.Count == 0;
        ViewBag.HasInstantService = me.Services.Any(s => s.IsActive && s.AllowInstant && s.AllowOnline);
        ViewBag.InstantNow = await mine.Where(a => a.IsInstant && a.Status == AppointmentStatus.Confirmed && a.Date == today && a.ConsultantJoinedAt == null && a.Payment != null)
            .OrderByDescending(a => a.CreatedAt).ToListAsync();
        return View(me);
    }

    // =======================================================================
    // Profile (with map location) + certificate photos
    // =======================================================================
    public async Task<IActionResult> Profile()
    {
        var c = await db.Consultants.Include(x => x.Certificates).FirstOrDefaultAsync(x => x.Id == Me);
        if (c == null) return RedirectToAction("Login", "Account");

        await ProfileLists(c);
        return View(new ConsultantProfileVM
        {
            Email = c.Email, PhotoURL = c.PhotoURL, Name = c.Name, Phone = c.Phone ?? "",
            Title = c.Title ?? "", Bio = c.Bio ?? "", Qualification = c.Qualification ?? "",
            YearsExperience = c.YearsExperience, CategoryId = c.CategoryId, CustomSpecialty = c.CustomSpecialty,
            OfficeAddress = c.OfficeAddress, Latitude = c.Latitude, Longitude = c.Longitude,
            PhotoStatus = c.PhotoStatus, PhotoRejectReason = c.PhotoRejectReason
        });
    }

    private async Task ProfileLists(Consultant c)
    {
        ViewBag.Categories = await Specialty.ListAsync(db, c.CategoryId);
        ViewBag.OthersId = (await Specialty.GetOrCreateOthersAsync(db)).Id;
        ViewBag.Certificates = c.Certificates.OrderByDescending(x => x.UploadedAt).ToList();
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> Profile(ConsultantProfileVM vm)
    {
        var c = await db.Consultants.Include(x => x.Certificates).FirstOrDefaultAsync(x => x.Id == Me);
        if (c == null) return RedirectToAction("Login", "Account");

        if (vm.Photo != null)
        {
            var err = hp.ValidatePhoto(vm.Photo);
            if (err != "") ModelState.AddModelError("Photo", err);
        }
        if ((vm.Latitude == null) != (vm.Longitude == null))
            ModelState.AddModelError("Latitude", "Please pick a location on the map (both latitude and longitude are needed).");
        var (custom, catError, customError) = await Specialty.CheckAsync(db, vm.CategoryId, vm.CustomSpecialty, c.CategoryId);
        if (catError != null) ModelState.AddModelError("CategoryId", catError);
        if (customError != null) ModelState.AddModelError("CustomSpecialty", customError);

        if (!ModelState.IsValid)
        {
            await ProfileLists(c);
            vm.Email = c.Email;
            vm.PhotoURL = c.PhotoURL;
            vm.PhotoStatus = c.PhotoStatus;
            vm.PhotoRejectReason = c.PhotoRejectReason;
            return View(vm);
        }

        c.Name = vm.Name.Trim();
        c.Phone = vm.Phone;
        c.Title = vm.Title.Trim();
        c.Bio = vm.Bio.Trim();
        c.Qualification = vm.Qualification.Trim();
        c.YearsExperience = vm.YearsExperience!.Value;
        c.CategoryId = vm.CategoryId;
        c.CustomSpecialty = custom;
        c.OfficeAddress = vm.OfficeAddress?.Trim();
        c.Latitude = vm.Latitude;
        c.Longitude = vm.Longitude;
        bool newPhoto = vm.Photo != null;
        if (newPhoto)
        {
            hp.DeletePhoto(c.PhotoURL);
            c.PhotoURL = hp.SavePhoto(vm.Photo!, "users");
            // A new photo has to be verified again by the admin
            c.PhotoStatus = PhotoStatus.Pending;
            c.PhotoRejectReason = null;
        }
        await db.SaveChangesAsync();
        await hp.RefreshSignIn(c);

        if (newPhoto)
        {
            await ns.NotifyAdminsAsync($"**{c.Name}** changed their profile photo · please verify it", $"/Admin/UserDetail/{c.Id}");
            await audit.LogAsync(AuditActions.ProfileUpdated, "User", c.Id, "New profile photo uploaded (pending verification)");
        }
        TempData["Info"] = newPhoto ? "Profile updated. Your new photo will be checked by the admin." : "Profile updated.";
        return RedirectToAction("Profile");
    }

    // Multiple photos uploaded in one form submission (drag & drop supported in the view)
    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> UploadCertificates(List<IFormFile> photos, string? caption)
    {
        const int MaxPhotos = 10;
        var count = await db.CertificatePhotos.CountAsync(x => x.ConsultantId == Me);

        if (photos == null || photos.Count == 0)
        {
            TempData["Error"] = "Please choose at least one photo.";
            return RedirectToAction("Profile");
        }
        if (count + photos.Count > MaxPhotos)
        {
            TempData["Error"] = $"You can upload at most {MaxPhotos} certificate photos ({MaxPhotos - count} remaining).";
            return RedirectToAction("Profile");
        }
        if (caption?.Length > 100) caption = caption[..100];

        var errors = new List<string>();
        int saved = 0;
        foreach (var f in photos)
        {
            var err = hp.ValidatePhoto(f);
            if (err != "") { errors.Add($"{f.FileName}: {err}"); continue; }
            db.CertificatePhotos.Add(new CertificatePhoto
            {
                ConsultantId = Me,
                PhotoURL = hp.SavePhoto(f, "certificates", 1200, 900, square: false),
                Caption = string.IsNullOrWhiteSpace(caption) ? Truncate(Path.GetFileNameWithoutExtension(f.FileName), 100) : caption.Trim(),
            });
            saved++;
        }
        await db.SaveChangesAsync();

        TempData["Info"] = $"{saved} photo(s) uploaded.";
        if (errors.Count > 0) TempData["Error"] = string.Join(" | ", errors);
        return RedirectToAction("Profile");
    }

    private static string Truncate(string s, int max) => s.Length <= max ? s : s[..max];

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> DeleteCertificate(int id)
    {
        var p = await db.CertificatePhotos.FirstOrDefaultAsync(x => x.Id == id && x.ConsultantId == Me);
        if (p == null) return NotFound();
        hp.DeletePhoto(p.PhotoURL);
        db.CertificatePhotos.Remove(p);
        await db.SaveChangesAsync();
        TempData["Info"] = "Photo deleted.";
        return RedirectToAction("Profile");
    }

    // =======================================================================
    // Services (consultation packages)
    // =======================================================================
    public async Task<IActionResult> Services()
    {
        var list = await db.Services.Where(s => s.ConsultantId == Me)
            .Select(s => new { Service = s, Bookings = s.Appointments.Count })
            .OrderByDescending(x => x.Service.IsActive).ThenBy(x => x.Service.Name)
            .ToListAsync();
        ViewBag.Bookings = list.ToDictionary(x => x.Service.Id, x => x.Bookings);
        return View(list.Select(x => x.Service).ToList());
    }

    public IActionResult CreateService() => View("ServiceForm", new ServiceVM());

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> CreateService(ServiceVM vm)
    {
        if (await db.Services.AnyAsync(s => s.ConsultantId == Me && s.Name == vm.Name.Trim()))
            ModelState.AddModelError("Name", "You already have a service with this name.");
        if (!ModelState.IsValid) return View("ServiceForm", vm);

        db.Services.Add(new Service
        {
            ConsultantId = Me, Name = vm.Name.Trim(), Description = vm.Description?.Trim(),
            DurationMinutes = vm.DurationMinutes!.Value, Fee = vm.Fee!.Value,
            AllowOnline = vm.AllowOnline, AllowInPerson = vm.AllowInPerson, IsActive = vm.IsActive,
            AllowInstant = vm.AllowInstant
        });
        await db.SaveChangesAsync();
        TempData["Info"] = "Service created.";
        return RedirectToAction("Services");
    }

    public async Task<IActionResult> EditService(int id)
    {
        var s = await db.Services.FirstOrDefaultAsync(x => x.Id == id && x.ConsultantId == Me);
        if (s == null) return NotFound();
        return View("ServiceForm", new ServiceVM
        {
            Id = s.Id, Name = s.Name, Description = s.Description, DurationMinutes = s.DurationMinutes,
            Fee = s.Fee, AllowOnline = s.AllowOnline, AllowInPerson = s.AllowInPerson, IsActive = s.IsActive,
            AllowInstant = s.AllowInstant
        });
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> EditService(ServiceVM vm)
    {
        var s = await db.Services.FirstOrDefaultAsync(x => x.Id == vm.Id && x.ConsultantId == Me);
        if (s == null) return NotFound();
        if (await db.Services.AnyAsync(x => x.ConsultantId == Me && x.Name == vm.Name.Trim() && x.Id != vm.Id))
            ModelState.AddModelError("Name", "You already have a service with this name.");
        if (!ModelState.IsValid) return View("ServiceForm", vm);

        // Fee / duration changes only affect new bookings (existing appointments keep their own Fee/EndTime)
        s.Name = vm.Name.Trim();
        s.Description = vm.Description?.Trim();
        s.DurationMinutes = vm.DurationMinutes!.Value;
        s.Fee = vm.Fee!.Value;
        s.AllowOnline = vm.AllowOnline;
        s.AllowInPerson = vm.AllowInPerson;
        s.IsActive = vm.IsActive;
        s.AllowInstant = vm.AllowInstant;
        await db.SaveChangesAsync();
        TempData["Info"] = "Service updated.";
        return RedirectToAction("Services");
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> DeleteService(int id)
    {
        var s = await db.Services.Include(x => x.Appointments).FirstOrDefaultAsync(x => x.Id == id && x.ConsultantId == Me);
        if (s == null) return NotFound();
        if (s.Appointments.Count > 0)
        {
            s.IsActive = false;   // keep history, just hide it
            TempData["Info"] = "This service has booking history, so it was deactivated instead of deleted.";
        }
        else
        {
            db.Services.Remove(s);
            TempData["Info"] = "Service deleted.";
        }
        await db.SaveChangesAsync();
        return RedirectToAction("Services");
    }

    // =======================================================================
    // Weekly availability (batch insert / update / delete of rows)
    // =======================================================================
    public async Task<IActionResult> Availability()
    {
        var rows = await db.Availabilities.Where(a => a.ConsultantId == Me)
            .OrderBy(a => a.Day).ThenBy(a => a.StartTime)
            .Select(a => new AvailabilityRowVM { Day = a.Day, StartTime = a.StartTime, EndTime = a.EndTime })
            .ToListAsync();
        // Show Monday first
        rows = rows.OrderBy(r => ((int)r.Day + 6) % 7).ThenBy(r => r.StartTime).ToList();
        var buffer = await db.Consultants.Where(c => c.Id == Me).Select(c => c.BufferMinutes).FirstOrDefaultAsync();
        return View(new AvailabilityVM { Rows = rows, BufferMinutes = buffer });
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> Availability(AvailabilityVM vm)
    {
        vm.Rows ??= [];
        // Overlap check per day
        foreach (var g in vm.Rows.Where(r => r.StartTime != null && r.EndTime != null).GroupBy(r => r.Day))
        {
            var sorted = g.OrderBy(r => r.StartTime).ToList();
            for (int i = 1; i < sorted.Count; i++)
                if (sorted[i].StartTime < sorted[i - 1].EndTime)
                    ModelState.AddModelError("", $"{g.Key}: time ranges {sorted[i - 1].StartTime:HH:mm}-{sorted[i - 1].EndTime:HH:mm} and {sorted[i].StartTime:HH:mm}-{sorted[i].EndTime:HH:mm} overlap.");
        }
        if (!AvailabilityVM.BufferChoices.Contains(vm.BufferMinutes))
            ModelState.AddModelError(nameof(vm.BufferMinutes), "Please choose a valid buffer time.");
        if (!ModelState.IsValid) return View(vm);

        db.Availabilities.RemoveRange(db.Availabilities.Where(a => a.ConsultantId == Me));
        foreach (var r in vm.Rows)
            db.Availabilities.Add(new Availability { ConsultantId = Me, Day = r.Day, StartTime = r.StartTime!.Value, EndTime = r.EndTime!.Value });
        // Buffer time only changes the slots offered for NEW bookings; existing bookings stay as they are
        var me = await db.Consultants.FirstAsync(c => c.Id == Me);
        me.BufferMinutes = vm.BufferMinutes;
        await db.SaveChangesAsync();

        TempData["Info"] = $"Weekly schedule saved ({vm.Rows.Count} time range(s), {(vm.BufferMinutes == 0 ? "no buffer" : $"{vm.BufferMinutes}-minute buffer")} between bookings). Existing appointments are not affected.";
        return RedirectToAction("Availability");
    }

    // =======================================================================
    // Time off (leave dates)
    // =======================================================================
    public async Task<IActionResult> TimeOff()
    {
        await TimeOffList();
        return View(new TimeOffVM());
    }

    private async Task TimeOffList()
    {
        var today = DateOnly.FromDateTime(DateTime.Now);
        ViewBag.List = await db.TimeOffs.Where(t => t.ConsultantId == Me && t.Date >= today)
            .OrderBy(t => t.Date).ThenBy(t => t.StartTime).ToListAsync();
    }

    // Time off for a whole day, or for an exact time range on that day
    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> TimeOff(TimeOffVM vm)
    {
        var active = new List<AppointmentStatus> { AppointmentStatus.Pending, AppointmentStatus.Confirmed, AppointmentStatus.CheckedIn };
        List<Appointment> affected = [];
        if (vm.Date != null && ModelState.IsValid)
        {
            var existing = await db.TimeOffs.Where(t => t.ConsultantId == Me && t.Date == vm.Date).ToListAsync();
            if (existing.Any(x => x.IsWholeDay))
                ModelState.AddModelError("Date", "This whole date is already marked as time off.");
            else if (vm.WholeDay)
            {
                var clash = await db.Appointments.CountAsync(a => a.ConsultantId == Me && a.Date == vm.Date && a.Payment != null && active.Contains(a.Status));
                if (clash > 0)
                    ModelState.AddModelError("Date", $"You have {clash} active appointment(s) on this date. Please reject or complete them first, or block only a time range.");
            }
            else
            {
                var overlap = existing.FirstOrDefault(x => vm.StartTime < x.EndTime && vm.EndTime > x.StartTime);
                if (overlap != null)
                    ModelState.AddModelError("StartTime", $"This overlaps your time off {overlap.StartTime!.Value.Time12()} - {overlap.EndTime!.Value.Time12()} on the same date.");
                else
                {
                    // Bookings inside the range are NOT cancelled: the consultant is warned and decides what to do
                    affected = await db.Appointments.Include(a => a.Client).Include(a => a.Service)
                        .Where(a => a.ConsultantId == Me && a.Date == vm.Date && a.Payment != null && active.Contains(a.Status) &&
                                    a.StartTime < vm.EndTime && a.EndTime > vm.StartTime)
                        .OrderBy(a => a.StartTime).ToListAsync();
                }
            }
        }
        if (!ModelState.IsValid)
        {
            await TimeOffList();
            return View(vm);
        }

        var off = new TimeOff
        {
            ConsultantId = Me,
            Date = vm.Date!.Value,
            StartTime = vm.WholeDay ? null : vm.StartTime,
            EndTime = vm.WholeDay ? null : vm.EndTime,
            Reason = vm.Reason?.Trim()
        };
        db.TimeOffs.Add(off);
        await db.SaveChangesAsync();

        TempData["Info"] = vm.WholeDay
            ? $"{vm.Date:dddd, d MMM yyyy} marked as time off."
            : $"{vm.Date:dddd, d MMM yyyy}, {vm.StartTime!.Value.Time12()} - {vm.EndTime!.Value.Time12()} marked as time off. Clients can no longer book this time.";
        if (affected.Count > 0)
        {
            TempData["Error"] = $"Warning: {affected.Count} existing booking(s) fall inside this time off and were NOT cancelled. " +
                "Please contact the client(s), reject or ask them to reschedule: " +
                string.Join("; ", affected.Select(a => $"{a.Reference} {a.StartTime.Time12()}-{a.EndTime.Time12()} {a.Client.Name} ({a.Status.Text()})"));
            TempData["AffectedIds"] = string.Join(",", affected.Select(a => a.Id));
        }
        return RedirectToAction("TimeOff");
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> DeleteTimeOff(int id)
    {
        var t = await db.TimeOffs.FirstOrDefaultAsync(x => x.Id == id && x.ConsultantId == Me);
        if (t != null)
        {
            db.TimeOffs.Remove(t);
            await db.SaveChangesAsync();
            TempData["Info"] = "Time off removed.";
        }
        return RedirectToAction("TimeOff");
    }

    // =======================================================================
    // "Take instant sessions" switch (Pay & Consult Now)
    // =======================================================================
    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> ToggleInstant(bool on)
    {
        var c = await db.Consultants.FirstOrDefaultAsync(x => x.Id == Me);
        if (c == null) return RedirectToAction("Login", "Account");
        if (on && !c.IsApproved)
        {
            TempData["Error"] = "Your account must be approved before you can take instant sessions.";
            return RedirectToAction("Dashboard");
        }
        if (on && !await db.Services.AnyAsync(s => s.ConsultantId == Me && s.IsActive && s.AllowInstant && s.AllowOnline))
        {
            TempData["Error"] = "Enable \"Pay & Consult Now\" on at least one active online service first (Services > Edit).";
            return RedirectToAction("Dashboard");
        }
        c.AcceptingInstant = on;
        await db.SaveChangesAsync();
        TempData["Info"] = on
            ? "You are now taking instant sessions. Clients can pay and start a session with you right away - keep this page open to see new requests."
            : "Instant sessions are switched off.";
        return RedirectToAction("Dashboard");
    }

    // =======================================================================
    // Reviews & replies
    // =======================================================================
    public async Task<IActionResult> Reviews()
    {
        var list = await db.Reviews.Include(r => r.Appointment).ThenInclude(a => a.Client)
            .Include(r => r.Appointment).ThenInclude(a => a.Service)
            .Where(r => r.Appointment.ConsultantId == Me)
            .OrderByDescending(r => r.CreatedAt).ToListAsync();
        return View(list);
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> Reply(ReplyVM vm)
    {
        var r = await db.Reviews.Include(x => x.Appointment)
            .FirstOrDefaultAsync(x => x.AppointmentId == vm.AppointmentId && x.Appointment.ConsultantId == Me);
        if (r == null) return NotFound();
        if (!ModelState.IsValid)
        {
            TempData["Error"] = "Reply cannot be empty and must be at most 500 characters.";
            return RedirectToAction("Reviews");
        }
        r.Reply = vm.Reply.Trim();
        await db.SaveChangesAsync();
        await ns.NotifyAsync(r.Appointment.ClientId, $"**{User.Identity!.Name}** replied to your review", $"/Consultants/Details/{Me}#reviews");
        TempData["Info"] = "Reply posted.";
        return RedirectToAction("Reviews");
    }

    // =======================================================================
    // Performance report: on-screen preview + PDF (QuestPDF)
    // =======================================================================
    public async Task<IActionResult> Report(DateOnly? from, DateOnly? to, [FromServices] ReportService reports)
    {
        var (f, t, error) = ReportService.Range(from, to);
        ViewBag.RangeError = error;
        var data = await reports.BuildConsultantAsync(Me, f, t);
        return View(data);
    }

    public async Task<IActionResult> ReportPdf(DateOnly? from, DateOnly? to, bool download, [FromServices] ReportService reports)
    {
        var (f, t, _) = ReportService.Range(from, to);
        var data = await reports.BuildConsultantAsync(Me, f, t);
        var pdf = reports.ConsultantPdf(data);
        await audit.LogAsync(AuditActions.ReportGenerated, "Report", null, $"My performance report {f:d MMM yyyy} - {t:d MMM yyyy}");
        return download
            ? File(pdf, "application/pdf", $"ExpertLink_My_Report_{f:yyyyMMdd}-{t:yyyyMMdd}.pdf")
            : File(pdf, "application/pdf");   // opens in the browser's PDF viewer
    }
}

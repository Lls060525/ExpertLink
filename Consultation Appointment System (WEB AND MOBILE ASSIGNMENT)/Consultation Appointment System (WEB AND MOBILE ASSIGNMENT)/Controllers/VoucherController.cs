using ExpertLink.Data;
using ExpertLink.Models;
using ExpertLink.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace ExpertLink.Controllers;

// VOUCHER MAINTENANCE (Admin): create / edit / activate / delete promotion codes,
// with redemption statistics. Clients redeem them on the payment page.
[Authorize(Roles = "Admin")]
public class VoucherController(AppDbContext db, AuditService audit) : Controller
{
    public class Row
    {
        public Voucher V { get; set; } = null!;
        public int Used { get; set; }
        public decimal Given { get; set; }
        public string Status { get; set; } = "";
        public string Badge { get; set; } = "";
    }

    private static (string, string) StatusOf(Voucher v, int used, DateOnly today) =>
        !v.IsActive ? ("Inactive", "text-bg-secondary")
        : v.EndDate < today ? ("Expired", "text-bg-dark")
        : v.UsageLimit != null && used >= v.UsageLimit ? ("Fully redeemed", "text-bg-warning")
        : v.StartDate > today ? ("Scheduled", "text-bg-info")
        : ("Active", "text-bg-success");

    public async Task<IActionResult> Index(string? search, string? status, int page = 1)
    {
        var today = DateOnly.FromDateTime(DateTime.Now);
        var q = db.Vouchers.AsQueryable();
        if (!string.IsNullOrWhiteSpace(search))
        {
            var s = search.Trim();
            q = q.Where(v => v.Code.Contains(s) || (v.Description != null && v.Description.Contains(s)));
        }

        var rows = (await q.OrderByDescending(v => v.CreatedAt)
                .Select(v => new
                {
                    V = v,
                    Used = v.Payments.Count(p => p.Status == PaymentStatus.Paid),
                    Given = v.Payments.Where(p => p.Status == PaymentStatus.Paid).Sum(p => (decimal?)p.Discount) ?? 0
                }).ToListAsync())
            .Select(x =>
            {
                var (st, badge) = StatusOf(x.V, x.Used, today);
                return new Row { V = x.V, Used = x.Used, Given = x.Given, Status = st, Badge = badge };
            }).ToList();

        ViewBag.TotalGiven = rows.Sum(r => r.Given);
        ViewBag.TotalUsed = rows.Sum(r => r.Used);
        ViewBag.ActiveCount = rows.Count(r => r.Status == "Active");
        if (!string.IsNullOrWhiteSpace(status)) rows = rows.Where(r => r.Status == status).ToList();

        ViewBag.Search = search;
        ViewBag.Status = status;
        const int size = 10;
        page = Math.Max(1, page);
        var result = new PagedList<Row> { Items = rows.Skip((page - 1) * size).Take(size).ToList(), Page = page, PageSize = size, TotalCount = rows.Count };
        return View(result);
    }

    // Remote validation: is the code unique? (ignores the voucher being edited)
    [AcceptVerbs("GET", "POST")]
    public async Task<IActionResult> CheckCode(string code, int id)
    {
        code = VoucherService.Normalize(code);
        return Json(!await db.Vouchers.AnyAsync(v => v.Code == code && v.Id != id));
    }

    public IActionResult Create() => View(new VoucherVM
    {
        StartDate = DateOnly.FromDateTime(DateTime.Now),
        EndDate = DateOnly.FromDateTime(DateTime.Now).AddMonths(1),
    });

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> Create(VoucherVM vm)
    {
        var code = VoucherService.Normalize(vm.Code);
        if (await db.Vouchers.AnyAsync(v => v.Code == code))
            ModelState.AddModelError("Code", "This voucher code already exists.");
        CheckDates(vm, null, null);
        if (!ModelState.IsValid) return View(vm);

        var v = new Voucher { Code = code };
        Copy(vm, v);
        db.Vouchers.Add(v);
        await db.SaveChangesAsync();
        await audit.LogAsync(AuditActions.VoucherCreated, "Voucher", v.Id, $"{v.Code}: {v.ValueText}, until {v.EndDate:d MMM yyyy}");
        TempData["Info"] = $"Voucher {v.Code} created.";
        return RedirectToAction("Index");
    }

    public async Task<IActionResult> Edit(int id)
    {
        var v = await db.Vouchers.FindAsync(id);
        if (v == null) return NotFound();
        ViewBag.Used = await db.Payments.CountAsync(p => p.VoucherId == id && p.Status == PaymentStatus.Paid);
        SetOriginalDates(v);
        return View(new VoucherVM
        {
            Id = v.Id, Code = v.Code, Description = v.Description, Type = v.Type, Value = v.Value, MinSpend = v.MinSpend,
            MaxDiscount = v.MaxDiscount, StartDate = v.StartDate, EndDate = v.EndDate, UsageLimit = v.UsageLimit,
            PerClientLimit = v.PerClientLimit, IsActive = v.IsActive,
        });
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> Edit(VoucherVM vm)
    {
        var v = await db.Vouchers.FindAsync(vm.Id);
        if (v == null) return NotFound();
        var code = VoucherService.Normalize(vm.Code);
        if (await db.Vouchers.AnyAsync(x => x.Code == code && x.Id != vm.Id))
            ModelState.AddModelError("Code", "This voucher code already exists.");
        var used = await db.Payments.CountAsync(p => p.VoucherId == v.Id && p.Status == PaymentStatus.Paid);
        if (vm.UsageLimit != null && vm.UsageLimit < used)
            ModelState.AddModelError("UsageLimit", $"Already used {used} time(s) - the limit cannot be lower than that.");
        CheckDates(vm, v.StartDate, v.EndDate);
        if (!ModelState.IsValid) { ViewBag.Used = used; SetOriginalDates(v); return View(vm); }

        v.Code = code;
        Copy(vm, v);
        await db.SaveChangesAsync();
        await audit.LogAsync(AuditActions.VoucherUpdated, "Voucher", v.Id, $"{v.Code}: {v.ValueText}, until {v.EndDate:d MMM yyyy}, {(v.IsActive ? "active" : "inactive")}");
        TempData["Info"] = $"Voucher {v.Code} updated.";
        return RedirectToAction("Index");
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> Toggle(int id)
    {
        var v = await db.Vouchers.FindAsync(id);
        if (v == null) return NotFound();
        v.IsActive = !v.IsActive;
        await db.SaveChangesAsync();
        await audit.LogAsync(AuditActions.VoucherUpdated, "Voucher", v.Id, $"{v.Code} {(v.IsActive ? "activated" : "deactivated")}");
        TempData["Info"] = $"Voucher {v.Code} {(v.IsActive ? "activated" : "deactivated")}.";
        return RedirectToAction("Index");
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> Delete(int id)
    {
        var v = await db.Vouchers.FindAsync(id);
        if (v == null) return NotFound();
        if (await db.Payments.AnyAsync(p => p.VoucherId == id))
        {
            TempData["Error"] = $"{v.Code} has been used in payments, so it cannot be deleted. Deactivate it instead.";
            return RedirectToAction("Index");
        }
        db.Vouchers.Remove(v);
        await db.SaveChangesAsync();
        await audit.LogAsync(AuditActions.VoucherDeleted, "Voucher", id, v.Code);
        TempData["Info"] = $"Voucher {v.Code} deleted.";
        return RedirectToAction("Index");
    }

    // Start / end date must not be earlier than today (today itself is fine).
    // When editing, a date that is already in the past may be kept as long as it is not changed.
    private void CheckDates(VoucherVM vm, DateOnly? originalStart, DateOnly? originalEnd)
    {
        var today = DateOnly.FromDateTime(DateTime.Now);
        if (vm.StartDate != null && vm.StartDate < today && vm.StartDate != originalStart)
            ModelState.AddModelError(nameof(vm.StartDate), "Start date cannot be earlier than today.");
        if (vm.EndDate != null && vm.EndDate < today && vm.EndDate != originalEnd)
            ModelState.AddModelError(nameof(vm.EndDate), "End date cannot be earlier than today.");
    }

    private void SetOriginalDates(Voucher v)
    {
        ViewBag.OriginalStart = v.StartDate?.ToString("yyyy-MM-dd");
        ViewBag.OriginalEnd = v.EndDate.ToString("yyyy-MM-dd");
    }

    private static void Copy(VoucherVM vm, Voucher v)
    {
        v.Description = string.IsNullOrWhiteSpace(vm.Description) ? null : vm.Description.Trim();
        v.Type = vm.Type;
        v.Value = vm.Value!.Value;
        v.MinSpend = vm.MinSpend;
        v.MaxDiscount = vm.Type == DiscountType.Percent ? vm.MaxDiscount : null;
        v.StartDate = vm.StartDate;
        v.EndDate = vm.EndDate!.Value;
        v.UsageLimit = vm.UsageLimit;
        v.PerClientLimit = vm.PerClientLimit;
        v.IsActive = vm.IsActive;
    }
}

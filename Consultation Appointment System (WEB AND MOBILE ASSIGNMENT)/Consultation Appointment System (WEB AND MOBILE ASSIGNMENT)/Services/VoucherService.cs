using ExpertLink.Data;
using ExpertLink.Models;
using Microsoft.EntityFrameworkCore;

namespace ExpertLink.Services;

// One voucher card on the payment page
public record VoucherOption(Voucher Voucher, decimal Discount, bool Eligible, string? Reason, int? Left);

public record VoucherResult(Voucher? Voucher, decimal Discount, string? Error)
{
    public bool Ok => Error == null;
}

// All voucher rules in one place (used by the AJAX "Apply" button AND re-checked on payment)
public class VoucherService(AppDbContext db)
{
    public const decimal MinPayable = StripeService.MinAmount;   // a voucher cannot go below Stripe's minimum charge

    public static string Normalize(string? code) => (code ?? "").Trim().ToUpperInvariant();

    // Redemptions that count: paid payments only (a refund gives the use back)
    public IQueryable<Payment> Redemptions(int voucherId) =>
        db.Payments.Where(p => p.VoucherId == voucherId && p.Status == PaymentStatus.Paid);

    public async Task<VoucherResult> CheckAsync(string? code, decimal fee, int clientId)
    {
        code = Normalize(code);
        if (code.Length == 0) return new(null, 0, "Please enter a voucher code.");

        var v = await db.Vouchers.FirstOrDefaultAsync(x => x.Code == code);
        var today = DateOnly.FromDateTime(DateTime.Now);

        if (v == null || !v.IsActive) return new(null, 0, "This voucher code is not valid.");
        if (v.StartDate != null && v.StartDate > today) return new(null, 0, $"This voucher can only be used from {v.StartDate:d MMM yyyy}.");
        if (v.EndDate < today) return new(null, 0, $"This voucher expired on {v.EndDate:d MMM yyyy}.");
        if (fee < v.MinSpend) return new(null, 0, $"This voucher needs a minimum spend of {Helper.Money(v.MinSpend)}.");

        if (v.UsageLimit != null && await Redemptions(v.Id).CountAsync() >= v.UsageLimit)
            return new(null, 0, "Sorry, this voucher has been fully redeemed.");
        if (await Redemptions(v.Id).CountAsync(p => p.Appointment.ClientId == clientId) >= v.PerClientLimit)
            return new(null, 0, v.PerClientLimit == 1 ? "You have already used this voucher." : $"You can only use this voucher {v.PerClientLimit} times.");

        var discount = Compute(v, fee);
        if (discount <= 0) return new(null, 0, $"This voucher cannot be used on a {Helper.Money(fee)} booking.");
        return new(v, discount, null);
    }

    // Vouchers to show on the payment page: currently valid ones the client has not used up,
    // usable ones first (biggest saving first), then ones that need a higher spend.
    public async Task<List<VoucherOption>> AvailableAsync(int clientId, decimal fee)
    {
        var today = DateOnly.FromDateTime(DateTime.Now);
        var rows = await db.Vouchers
            .Where(v => v.IsActive && (v.StartDate == null || v.StartDate <= today) && v.EndDate >= today)
            .Select(v => new
            {
                V = v,
                Used = v.Payments.Count(p => p.Status == PaymentStatus.Paid),
                Mine = v.Payments.Count(p => p.Status == PaymentStatus.Paid && p.Appointment.ClientId == clientId)
            })
            .ToListAsync();

        var list = new List<VoucherOption>();
        foreach (var r in rows)
        {
            if (r.V.UsageLimit != null && r.Used >= r.V.UsageLimit) continue;   // fully redeemed
            if (r.Mine >= r.V.PerClientLimit) continue;                          // this client used it up
            int? left = r.V.UsageLimit == null ? null : r.V.UsageLimit - r.Used;
            var discount = Compute(r.V, fee);
            string? reason = fee < r.V.MinSpend ? $"Spend {Helper.Money(r.V.MinSpend - fee)} more to use this voucher"
                           : discount <= 0 ? "Not available for this booking"
                           : null;
            list.Add(new VoucherOption(r.V, reason == null ? discount : 0, reason == null, reason, left));
        }
        return list.OrderByDescending(o => o.Eligible).ThenByDescending(o => o.Discount).ThenBy(o => o.Voucher.EndDate).ToList();
    }

    public static decimal Compute(Voucher v, decimal fee)
    {
        var d = v.Type == DiscountType.Percent ? Math.Round(fee * v.Value / 100m, 2) : v.Value;
        if (v.MaxDiscount != null) d = Math.Min(d, v.MaxDiscount.Value);
        return Math.Max(0, Math.Min(d, fee - MinPayable));
    }
}

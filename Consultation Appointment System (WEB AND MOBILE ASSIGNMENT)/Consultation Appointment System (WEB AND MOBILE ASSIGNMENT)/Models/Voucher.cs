using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;
using Microsoft.EntityFrameworkCore;

namespace ExpertLink.Models;

public enum DiscountType
{
    [Display(Name = "Percentage (%)")]
    Percent,
    [Display(Name = "Fixed amount (RM)")]
    Fixed
}

// Promotion / voucher code created by the admin and redeemed by clients at payment.
// The discount is funded by the platform: the consultant still earns the full fee.
[Index(nameof(Code), IsUnique = true)]
public class Voucher
{
    [Key]
    public int Id { get; set; }

    [Required, MaxLength(20)]
    public string Code { get; set; } = "";          // stored in UPPER CASE

    [MaxLength(100)]
    public string? Description { get; set; }

    public DiscountType Type { get; set; }

    [Column(TypeName = "decimal(8,2)")]
    public decimal Value { get; set; }               // 10 = 10% or RM 10

    [Column(TypeName = "decimal(8,2)")]
    public decimal MinSpend { get; set; }            // 0 = no minimum

    [Column(TypeName = "decimal(8,2)")]
    public decimal? MaxDiscount { get; set; }        // cap for percentage vouchers

    public DateOnly? StartDate { get; set; }
    public DateOnly EndDate { get; set; }

    public int? UsageLimit { get; set; }             // total redemptions, null = unlimited
    public int PerClientLimit { get; set; } = 1;

    public bool IsActive { get; set; } = true;
    public DateTime CreatedAt { get; set; } = DateTime.Now;

    public List<Payment> Payments { get; set; } = [];

    [NotMapped]
    public string ValueText => Type == DiscountType.Percent
        ? $"{Value:0.##}% off" + (MaxDiscount != null ? $" (max RM {MaxDiscount:0.00})" : "")
        : $"RM {Value:0.00} off";
}

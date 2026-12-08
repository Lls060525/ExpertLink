using System.ComponentModel.DataAnnotations;
using Microsoft.AspNetCore.Mvc;

namespace ExpertLink.Models;

public class VoucherVM : IValidatableObject
{
    public int Id { get; set; }

    [Required(ErrorMessage = "Code is required.")]
    [RegularExpression("^[A-Za-z0-9]{4,20}$", ErrorMessage = "Code must be 4-20 letters or digits, no spaces.")]
    [Remote("CheckCode", "Voucher", AdditionalFields = nameof(Id), ErrorMessage = "This voucher code already exists.")]
    [Display(Name = "Voucher Code")]
    public string Code { get; set; } = "";

    [MaxLength(100), Display(Name = "Description (shown to clients)")]
    public string? Description { get; set; }

    [Display(Name = "Discount Type")]
    public DiscountType Type { get; set; } = DiscountType.Percent;

    [Required(ErrorMessage = "Discount value is required.")]
    [Range(0.01, 10000, ErrorMessage = "Discount value must be more than 0.")]
    [Display(Name = "Discount Value")]
    public decimal? Value { get; set; }

    [Range(0, 10000, ErrorMessage = "Minimum spend must be between RM 0 and RM 10,000.")]
    [Display(Name = "Minimum Spend (RM)")]
    public decimal MinSpend { get; set; }

    [Range(1, 10000, ErrorMessage = "Maximum discount must be at least RM 1.")]
    [Display(Name = "Maximum Discount (RM)")]
    public decimal? MaxDiscount { get; set; }

    [Display(Name = "Start Date")]
    public DateOnly? StartDate { get; set; }

    [Required(ErrorMessage = "End date is required.")]
    [Display(Name = "End Date")]
    public DateOnly? EndDate { get; set; }

    [Range(1, 100000, ErrorMessage = "Usage limit must be between 1 and 100,000.")]
    [Display(Name = "Total Usage Limit")]
    public int? UsageLimit { get; set; }

    [Range(1, 100, ErrorMessage = "Per-client limit must be between 1 and 100.")]
    [Display(Name = "Uses per Client")]
    public int PerClientLimit { get; set; } = 1;

    [Display(Name = "Active")]
    public bool IsActive { get; set; } = true;

    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
    {
        if (Type == DiscountType.Percent && Value > 100)
            yield return new ValidationResult("A percentage discount cannot be more than 100%.", [nameof(Value)]);
        if (Type == DiscountType.Fixed && MaxDiscount != null)
            yield return new ValidationResult("Maximum discount only applies to percentage vouchers.", [nameof(MaxDiscount)]);
        if (StartDate != null && EndDate != null && EndDate < StartDate)
            yield return new ValidationResult("End date must be on or after the start date.", [nameof(EndDate)]);
        // One client can never use a voucher more times than it can be used in total
        if (UsageLimit != null && PerClientLimit > UsageLimit)
            yield return new ValidationResult($"Uses per client ({PerClientLimit}) cannot be more than the total usage limit ({UsageLimit}).", [nameof(PerClientLimit)]);
        // "not earlier than today" for Start / End date is checked in VoucherController,
        // because when editing, an unchanged past date has to be allowed.
    }
}

using System.ComponentModel.DataAnnotations;
using Microsoft.AspNetCore.Mvc.ModelBinding;

namespace ExpertLink.Models;

public class ConsultantProfileVM
{
    public string? Email { get; set; }
    public string? PhotoURL { get; set; }

    [Required, MaxLength(100)]
    [RegularExpression(@"^[A-Za-z][A-Za-z @'.\-\/]*$", ErrorMessage = "Name may only contain letters, spaces and . ' - / @")]
    public string Name { get; set; } = "";

    [Required, MaxLength(15)]
    [RegularExpression(@"^01\d-?\d{7,8}$", ErrorMessage = "Phone must be in the format 01X-XXXXXXX.")]
    public string Phone { get; set; } = "";

    [Required, MaxLength(100), Display(Name = "Professional Title")]
    public string Title { get; set; } = "";

    [Required, MaxLength(1000), MinLength(30, ErrorMessage = "Bio should be at least 30 characters.")]
    public string Bio { get; set; } = "";

    [Required, MaxLength(200)]
    public string Qualification { get; set; } = "";

    [Required(ErrorMessage = "Please enter your years of experience.")]
    [Range(1, 60, ErrorMessage = "Years of experience must be between 1 and 60."), Display(Name = "Years of Experience")]
    public int? YearsExperience { get; set; }

    [Required(ErrorMessage = "Please select your specialty."), Display(Name = "Specialty")]
    public int? CategoryId { get; set; }

    [MaxLength(50), Display(Name = "Your Specialty")]
    [RegularExpression(@"^[A-Za-z0-9][A-Za-z0-9 &,.'()\-\/]*$", ErrorMessage = "Specialty may only contain letters, digits, spaces and & , . ' ( ) - /")]
    public string? CustomSpecialty { get; set; }

    // Shown on the profile page (admin verification of the photo)
    public PhotoStatus PhotoStatus { get; set; }
    public string? PhotoRejectReason { get; set; }

    [MaxLength(200), Display(Name = "Office Address")]
    public string? OfficeAddress { get; set; }

    [Range(-90, 90)]
    public double? Latitude { get; set; }

    [Range(-180, 180)]
    public double? Longitude { get; set; }

    [Display(Name = "New Photo"), MaxFileSize(2)]
    public IFormFile? Photo { get; set; }
}

public class ServiceVM : IValidatableObject
{
    public int Id { get; set; }

    [Required, MaxLength(100), Display(Name = "Service Name")]
    public string Name { get; set; } = "";

    [MaxLength(500)]
    public string? Description { get; set; }

    [Required, Range(Service.MinInstantMinutes, Service.MaxMinutes), Display(Name = "Duration (minutes)")]
    public int? DurationMinutes { get; set; } = 60;

    [Required, Range(typeof(decimal), "0", "10000", ErrorMessage = "Fee must be between RM 0 and RM 10,000."), Display(Name = "Fee (RM)")]
    [DataType(DataType.Currency)]
    public decimal? Fee { get; set; }

    [Display(Name = "Online (video call)")]
    public bool AllowOnline { get; set; } = true;

    [Display(Name = "In-Person (office)")]
    public bool AllowInPerson { get; set; } = true;

    [Display(Name = "Active")]
    public bool IsActive { get; set; } = true;

    [Display(Name = "Offer as \"Pay & Consult Now\" (instant online session)")]
    public bool AllowInstant { get; set; }

    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
    {
        if (!AllowOnline && !AllowInPerson)
            yield return new ValidationResult("Select at least one consultation mode.", [nameof(AllowOnline)]);
        if (DurationMinutes % 15 != 0)
            yield return new ValidationResult("Duration must be in multiples of 15 minutes.", [nameof(DurationMinutes)]);
        if (!AllowInstant && DurationMinutes < Service.MinMinutes)
            yield return new ValidationResult($"A normal (scheduled) session must be at least {Service.MinMinutes} minutes. Only \"Pay & Consult Now\" services can be shorter.", [nameof(DurationMinutes)]);
        if (AllowInstant && !AllowOnline)
            yield return new ValidationResult("\"Pay & Consult Now\" sessions take place online, so the Online mode must be enabled.", [nameof(AllowInstant)]);
    }
}

public class AvailabilityRowVM : IValidatableObject
{
    public const int MinHours = 3;   // each available time range must be at least 3 hours long

    public DayOfWeek Day { get; set; }

    [Required, Display(Name = "Start")]
    public TimeOnly? StartTime { get; set; }

    [Required, Display(Name = "End")]
    public TimeOnly? EndTime { get; set; }

    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
    {
        if (StartTime != null && EndTime != null)
        {
            if (EndTime <= StartTime)
                yield return new ValidationResult($"{Day} {StartTime:h:mm tt} - {EndTime:h:mm tt}: end time must be later than start time.", [nameof(EndTime)]);
            else if (EndTime.Value - StartTime.Value < TimeSpan.FromHours(MinHours))
                yield return new ValidationResult($"{Day} {StartTime:h:mm tt} - {EndTime:h:mm tt}: each time range must be at least {MinHours} hours long.", [nameof(EndTime)]);
        }
    }
}

public class AvailabilityVM
{
    public static readonly int[] BufferChoices = [0, 5, 10, 15, 30, 60];

    public List<AvailabilityRowVM> Rows { get; set; } = [];

    // Gap required between bookings (only affects new bookings)
    [Display(Name = "Buffer time between bookings")]
    public int BufferMinutes { get; set; }
}

public class TimeOffVM : IValidatableObject
{
    [Required, FutureDate(365), Display(Name = "Date")]
    public DateOnly? Date { get; set; }

    // true = the whole day; false = only StartTime - EndTime on that date
    [Display(Name = "Whole day")]
    public bool WholeDay { get; set; } = true;

    [Display(Name = "From")]
    public TimeOnly? StartTime { get; set; }

    [Display(Name = "To")]
    public TimeOnly? EndTime { get; set; }

    [MaxLength(200)]
    public string? Reason { get; set; }

    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
    {
        if (WholeDay) yield break;
        if (StartTime == null) yield return new ValidationResult("Please enter the start time.", [nameof(StartTime)]);
        if (EndTime == null) yield return new ValidationResult("Please enter the end time.", [nameof(EndTime)]);
        if (StartTime != null && EndTime != null && EndTime <= StartTime)
            yield return new ValidationResult("End time must be later than the start time.", [nameof(EndTime)]);
        if (StartTime != null && Date != null && Date == DateOnly.FromDateTime(DateTime.Now) && EndTime != null && EndTime <= TimeOnly.FromDateTime(DateTime.Now))
            yield return new ValidationResult("This time range has already passed.", [nameof(EndTime)]);
    }
}

// Card data for the public consultant directory (projection)
public class ConsultantCardVM
{
    public int Id { get; set; }
    public string Name { get; set; } = "";
    public string? Title { get; set; }
    public string? PhotoURL { get; set; }
    public string? Category { get; set; }
    public string? CategoryIcon { get; set; }
    public int YearsExperience { get; set; }
    public double Rating { get; set; }
    public int ReviewCount { get; set; }
    public decimal? MinFee { get; set; }
    public bool Online { get; set; }
    public bool InPerson { get; set; }
}

public class ConsultantSearchVM
{
    public string? Search { get; set; }
    public int? CategoryId { get; set; }
    public string? Mode { get; set; }
    public decimal? MaxFee { get; set; }
    public string Sort { get; set; } = "rating";
    public int Page { get; set; } = 1;
    [BindNever]
    public PagedList<ConsultantCardVM>? Result { get; set; }
}

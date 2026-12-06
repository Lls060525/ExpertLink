using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;
using Microsoft.EntityFrameworkCore;

namespace ExpertLink.Models;

// ---------------------------------------------------------------------------
// User hierarchy (Table-Per-Hierarchy: one "Users" table with a Discriminator)
// ---------------------------------------------------------------------------
[Index(nameof(Email), IsUnique = true)]
public abstract class User
{
    [Key]
    public int Id { get; set; }

    [Required, MaxLength(100)]
    public string Email { get; set; } = "";

    [Required, MaxLength(100)]
    public string Hash { get; set; } = "";

    [Required, MaxLength(100)]
    public string Name { get; set; } = "";

    [MaxLength(15)]
    public string? Phone { get; set; }

    [MaxLength(100)]
    public string? PhotoURL { get; set; }

    public bool IsActive { get; set; } = true;

    public bool EmailVerified { get; set; }

    // Temporary login blocking
    public int FailedLoginCount { get; set; }
    public DateTime? LockoutEnd { get; set; }

    // User preference
    [Required, MaxLength(10)]
    public string Theme { get; set; } = "light";

    public DateTime CreatedAt { get; set; } = DateTime.Now;

    [NotMapped]
    public string Role => GetType().Name;   // "Admin", "Consultant" or "Client"

    public List<Notification> Notifications { get; set; } = [];
    public List<UserToken> Tokens { get; set; } = [];
}

public class Admin : User
{
}

public class Client : User
{
    [InverseProperty("Client")]
    public List<Appointment> Appointments { get; set; } = [];

    [InverseProperty("Client")]
    public List<Favourite> Favourites { get; set; } = [];
}

public class Consultant : User
{
    [MaxLength(100)]
    public string? Title { get; set; }

    [MaxLength(1000)]
    public string? Bio { get; set; }

    [MaxLength(200)]
    public string? Qualification { get; set; }

    [Range(1, 60)]
    public int YearsExperience { get; set; } = 1;

    public int? CategoryId { get; set; }
    public Category? Category { get; set; }

    // Free-text specialty typed by the consultant when "Others" is picked in the specialty list
    [MaxLength(50)]
    public string? CustomSpecialty { get; set; }

    [MaxLength(200)]
    public string? OfficeAddress { get; set; }

    [Range(-90, 90)]
    public double? Latitude { get; set; }

    [Range(-180, 180)]
    public double? Longitude { get; set; }

    public bool IsApproved { get; set; }

    // Admin verification of the profile photo (must show a real human face).
    // Reset to Pending whenever the consultant uploads a new photo.
    public PhotoStatus PhotoStatus { get; set; } = PhotoStatus.Pending;

    [MaxLength(300)]
    public string? PhotoRejectReason { get; set; }

    // Online sessions the consultant failed to join (reported by clients).
    // 2 strikes -> warning, 3 strikes -> flagged for admin review.
    public int NoShowStrikes { get; set; }
    public bool FlaggedForReview { get; set; }

    // "Take instant sessions" switch (Pay & Consult Now)
    public bool AcceptingInstant { get; set; }

    // Gap (minutes) required between this consultant's bookings: 0, 5, 10, 15, 30 or 60
    public int BufferMinutes { get; set; }

    [NotMapped]
    public string? SpecialtyName => !string.IsNullOrWhiteSpace(CustomSpecialty) ? CustomSpecialty : Category?.Name;

    public List<Service> Services { get; set; } = [];
    public List<Availability> Availabilities { get; set; } = [];
    public List<TimeOff> TimeOffs { get; set; } = [];
    public List<CertificatePhoto> Certificates { get; set; } = [];

    [InverseProperty("Consultant")]
    public List<Appointment> Appointments { get; set; } = [];

    // Clients who saved this consultant as a favourite
    [InverseProperty("Consultant")]
    public List<Favourite> FavouritedBy { get; set; } = [];
}

public enum PhotoStatus
{
    Pending,
    Approved,
    Rejected
}

using System.ComponentModel.DataAnnotations;
using Microsoft.EntityFrameworkCore;

namespace ExpertLink.Models;

// Audit trail: who did what, and when. Rows are only ever added, never edited.
// UserId is a plain column (not a foreign key) so the history is kept as written,
// even if the user's name or account changes later.
[Index(nameof(CreatedAt))]
[Index(nameof(Action))]
public class AuditLog
{
    [Key]
    public int Id { get; set; }

    public DateTime CreatedAt { get; set; } = DateTime.Now;

    public int? UserId { get; set; }

    [Required, MaxLength(100)]
    public string UserName { get; set; } = "";

    [Required, MaxLength(20)]
    public string Role { get; set; } = "";

    [Required, MaxLength(40)]
    public string Action { get; set; } = "";

    [MaxLength(30)]
    public string? Entity { get; set; }        // e.g. "User", "Appointment", "Category"

    [MaxLength(30)]
    public string? EntityId { get; set; }

    [MaxLength(500)]
    public string? Details { get; set; }

    [MaxLength(45)]
    public string? IpAddress { get; set; }
}

// Action names used in the log (kept in one place so filters and colours stay consistent)
public static class AuditActions
{
    // Security
    public const string Login = "Login";
    public const string LoginFailed = "Login Failed";
    public const string LoginBlocked = "Login Blocked";
    public const string AccountLocked = "Account Locked";
    public const string Logout = "Logout";
    public const string Registered = "Registered";
    public const string EmailVerified = "Email Verified";
    public const string PasswordResetRequested = "Password Reset Requested";
    public const string PasswordReset = "Password Reset";
    public const string PasswordChanged = "Password Changed";
    public const string ProfileUpdated = "Profile Updated";

    // User maintenance (admin)
    public const string UserActivated = "User Activated";
    public const string UserDeactivated = "User Deactivated";
    public const string UserUnlocked = "User Unlocked";
    public const string UserCreated = "User Created";
    public const string ConsultantApproved = "Consultant Approved";
    public const string ConsultantRejected = "Consultant Rejected";
    public const string PhotoApproved = "Photo Approved";
    public const string PhotoRejected = "Photo Rejected";
    public const string ConsultantWarned = "Consultant Warned";
    public const string StrikesReset = "No-Show Strikes Reset";

    // Categories (admin)
    public const string CategoryCreated = "Category Created";
    public const string CategoryUpdated = "Category Updated";
    public const string CategoryDeleted = "Category Deleted";
    public const string CategoryBatchDeleted = "Categories Batch Deleted";
    public const string CategoryBatchStatus = "Categories Batch Status";
    public const string CategoryImported = "Categories Imported";

    // Bookings and payments
    public const string AppointmentBooked = "Appointment Booked";
    public const string PaymentMade = "Payment Made";
    public const string AppointmentRescheduled = "Appointment Rescheduled";
    public const string AppointmentCancelled = "Appointment Cancelled";
    public const string AppointmentConfirmed = "Appointment Confirmed";
    public const string AppointmentRejected = "Appointment Rejected";
    public const string AppointmentCompleted = "Appointment Completed";
    public const string AppointmentNoShow = "Appointment No-Show";
    public const string CheckedIn = "Checked In";
    public const string ReviewPosted = "Review Posted";
    public const string ReviewDeleted = "Review Deleted";
    public const string SessionJoined = "Session Joined";
    public const string ConsultantNoShow = "Consultant No-Show";
    public const string InstantSessionStarted = "Instant Session Started";

    // Session problem reports
    public const string ProblemReported = "Problem Reported";
    public const string ReportUpdated = "Problem Report Updated";

    // Reports
    public const string ReportGenerated = "Report Generated";
    public const string DataExported = "Data Exported";

    // Vouchers
    public const string VoucherCreated = "Voucher Created";
    public const string VoucherUpdated = "Voucher Updated";
    public const string VoucherDeleted = "Voucher Deleted";

    // Background jobs
    public const string ReminderSent = "Reminder Sent";

    public static readonly string[] All =
    [
        Login, LoginFailed, LoginBlocked, AccountLocked, Logout, Registered, EmailVerified,
        PasswordResetRequested, PasswordReset, PasswordChanged, ProfileUpdated,
        UserActivated, UserDeactivated, UserUnlocked, UserCreated, ConsultantApproved, ConsultantRejected,
        PhotoApproved, PhotoRejected, ConsultantWarned, StrikesReset,
        CategoryCreated, CategoryUpdated, CategoryDeleted, CategoryBatchDeleted, CategoryBatchStatus, CategoryImported,
        AppointmentBooked, PaymentMade, AppointmentRescheduled, AppointmentCancelled, AppointmentConfirmed,
        AppointmentRejected, AppointmentCompleted, AppointmentNoShow, CheckedIn, ReviewPosted, ReviewDeleted,
        SessionJoined, ConsultantNoShow, InstantSessionStarted, ProblemReported, ReportUpdated,
        ReportGenerated, DataExported, ReminderSent, VoucherCreated, VoucherUpdated, VoucherDeleted
    ];

    // Bootstrap badge colour for an action
    public static string Badge(string action) => action switch
    {
        LoginFailed or LoginBlocked or AccountLocked or UserDeactivated or ConsultantRejected
            or CategoryDeleted or CategoryBatchDeleted or ReviewDeleted or AppointmentRejected
            or AppointmentCancelled or AppointmentNoShow or VoucherDeleted
            or PhotoRejected or ConsultantNoShow or ConsultantWarned or ProblemReported => "text-bg-danger",
        Login or Logout => "text-bg-secondary",
        PasswordResetRequested or PasswordReset or PasswordChanged or UserUnlocked => "text-bg-warning",
        PaymentMade or AppointmentCompleted or ConsultantApproved or UserActivated or CheckedIn
            or PhotoApproved or StrikesReset or SessionJoined or InstantSessionStarted => "text-bg-success",
        ReportGenerated or DataExported => "text-bg-info",
        ReminderSent => "text-bg-light border",
        _ => "text-bg-primary"
    };
}

using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;
using Microsoft.EntityFrameworkCore;

namespace ExpertLink.Models;

public enum ReportStatus
{
    Open,
    Resolved,
    Dismissed
}

// A problem reported by a client about an appointment (e.g. the consultant did not show up).
// Reviewed by the admin on the "Session Reports" page.
public class SessionReport
{
    [Key]
    public int Id { get; set; }

    public int AppointmentId { get; set; }
    public Appointment Appointment { get; set; } = null!;

    public int ReporterId { get; set; }
    [DeleteBehavior(DeleteBehavior.Restrict)]
    public User Reporter { get; set; } = null!;

    [Required, MaxLength(1000)]
    public string Reason { get; set; } = "";

    public ReportStatus Status { get; set; } = ReportStatus.Open;

    [MaxLength(500)]
    public string? AdminNote { get; set; }

    public DateTime CreatedAt { get; set; } = DateTime.Now;

    public DateTime? ResolvedAt { get; set; }

    // Human-friendly reference, e.g. RPT-00012
    [NotMapped]
    public string Reference => FormatReference(Id);

    public const string Prefix = "RPT-";
    public static string FormatReference(int id) => Prefix + id.ToString("D5");
}

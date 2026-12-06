using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace ExpertLink.Models;

// A consultation package offered by a consultant (e.g. "60-min Tax Planning Session")
public class Service
{
    [Key]
    public int Id { get; set; }

    public int ConsultantId { get; set; }
    public Consultant Consultant { get; set; } = null!;

    [Required, MaxLength(100)]
    public string Name { get; set; } = "";

    [MaxLength(500)]
    public string? Description { get; set; }

    // Normal services: 60 - 240 minutes. "Pay & Consult Now" (instant) services may be as short as 15 minutes.
    public const int MinMinutes = 60;
    public const int MinInstantMinutes = 15;
    public const int MaxMinutes = 240;

    [Range(15, 240)]
    public int DurationMinutes { get; set; } = 60;

    [Column(TypeName = "decimal(8,2)")]
    public decimal Fee { get; set; }

    public bool AllowOnline { get; set; } = true;
    public bool AllowInPerson { get; set; } = true;

    public bool IsActive { get; set; } = true;

    // Offered as "Pay & Consult Now": client pays and starts an online session immediately
    public bool AllowInstant { get; set; }

    // Can it be booked as a normal scheduled session? (instant-only services shorter than 1 hour cannot)
    [NotMapped]
    public bool Schedulable => DurationMinutes >= MinMinutes;

    public List<Appointment> Appointments { get; set; } = [];
}

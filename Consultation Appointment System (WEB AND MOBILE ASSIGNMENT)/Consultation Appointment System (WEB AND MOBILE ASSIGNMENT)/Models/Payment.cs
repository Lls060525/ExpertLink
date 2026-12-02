using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;
using Microsoft.EntityFrameworkCore;

namespace ExpertLink.Models;

public enum PaymentStatus
{
    Paid,
    Refunded
}

// One-to-one with Appointment (shared primary key)
public class Payment
{
    [Key, ForeignKey(nameof(Appointment))]
    public int AppointmentId { get; set; }
    public Appointment Appointment { get; set; } = null!;

    [Column(TypeName = "decimal(8,2)")]
    public decimal Amount { get; set; }               // amount actually paid (fee - discount)

    // Voucher redeemed for this payment (optional)
    public int? VoucherId { get; set; }
    [DeleteBehavior(DeleteBehavior.Restrict)]
    public Voucher? Voucher { get; set; }

    [Column(TypeName = "decimal(8,2)")]
    public decimal Discount { get; set; }

    [Required, MaxLength(20)]
    public string Method { get; set; } = "Card";   // Card / FPX / E-Wallet (simulated) or Stripe

    [Required, MaxLength(30)]
    public string ReferenceNo { get; set; } = "";

    [MaxLength(4)]
    public string? CardLast4 { get; set; }

    public PaymentStatus Status { get; set; } = PaymentStatus.Paid;

    public DateTime PaidAt { get; set; } = DateTime.Now;

    public DateTime? RefundedAt { get; set; }

    // Stripe PaymentIntent id (pi_...), used to issue refunds through the Stripe API
    [MaxLength(100)]
    public string? StripePaymentIntentId { get; set; }
}

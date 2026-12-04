using System.ComponentModel.DataAnnotations.Schema;
using Microsoft.EntityFrameworkCore;

namespace ExpertLink.Models;

// A client's saved ("favourite") consultant. Composite primary key: one row per client + consultant.
[PrimaryKey(nameof(ClientId), nameof(ConsultantId))]
public class Favourite
{
    public int ClientId { get; set; }
    [ForeignKey(nameof(ClientId)), DeleteBehavior(DeleteBehavior.Restrict)]
    public Client Client { get; set; } = null!;

    public int ConsultantId { get; set; }
    [ForeignKey(nameof(ConsultantId)), DeleteBehavior(DeleteBehavior.Restrict)]
    public Consultant Consultant { get; set; } = null!;

    public DateTime CreatedAt { get; set; } = DateTime.Now;
}

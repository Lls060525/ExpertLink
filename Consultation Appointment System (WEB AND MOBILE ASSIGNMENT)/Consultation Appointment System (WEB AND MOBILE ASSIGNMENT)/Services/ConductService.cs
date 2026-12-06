using System.Net;
using ExpertLink.Data;
using ExpertLink.Models;

namespace ExpertLink.Services;

// Consultant no-show strikes:
//   each confirmed consultant no-show = 1 strike
//   2 strikes -> warning (notification + e-mail)
//   3 strikes -> flagged for admin review (admin can warn, reset strikes or deactivate)
public class ConductService(AppDbContext db, NotificationService ns, EmailService email)
{
    public const int WarnAt = 2;
    public const int FlagAt = 3;

    public async Task AddStrikeAsync(Consultant c, Appointment a)
    {
        c.NoShowStrikes++;
        if (c.NoShowStrikes >= FlagAt) c.FlaggedForReview = true;
        await db.SaveChangesAsync();

        await ns.NotifyAsync(c.Id, $"**No-show strike {c.NoShowStrikes}** · you did not join {a.Reference}, the client was fully refunded", $"/Appointment/Details/{a.Id}");

        if (c.NoShowStrikes == WarnAt)
        {
            await SendWarningAsync(c, $"You now have {WarnAt} no-show strikes. One more and your account will be flagged for review by the ExpertLink admin.");
        }
        else if (c.NoShowStrikes >= FlagAt)
        {
            await SendWarningAsync(c, $"You now have {c.NoShowStrikes} no-show strikes, so your account has been flagged for review by the ExpertLink admin. Your account may be deactivated.");
            await ns.NotifyAdminsAsync($"**{c.Name}** reached {c.NoShowStrikes} no-show strikes · review needed", $"/Admin/UserDetail/{c.Id}");
        }
    }

    public async Task SendWarningAsync(Consultant c, string text)
    {
        await ns.NotifyAsync(c.Id, $"**Warning from ExpertLink** · {text}", "/Consultant/Dashboard");
        email.Send(c.Email, "Warning: missed sessions on ExpertLink",
            EmailService.Template("Missed sessions warning",
                $"<p>Hi {WebUtility.HtmlEncode(c.Name)},</p><p>{WebUtility.HtmlEncode(text)}</p>" +
                "<p>Clients pay for your time. Please join your online sessions on time, or reject / reschedule bookings you cannot attend so the client is refunded in advance. You can also switch off <b>Take instant sessions</b> when you are not available.</p>"));
    }
}

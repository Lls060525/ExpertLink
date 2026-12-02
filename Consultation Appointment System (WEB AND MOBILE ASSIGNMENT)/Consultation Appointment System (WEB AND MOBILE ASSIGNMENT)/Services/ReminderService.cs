using System.Net;
using ExpertLink.Data;
using ExpertLink.Models;
using Microsoft.EntityFrameworkCore;

namespace ExpertLink.Services;

// =============================================================================
// Background service (IHostedService) that runs every minute while the web app
// is running and e-mails CLIENTS a reminder before each CONFIRMED appointment:
//   - about 24 hours before the session  (Reminder24Sent)
//   - about 1 hour before the session    (Reminder1Sent)
// The two flags on Appointment make sure each reminder is only sent once,
// even if the app restarts. A reschedule resets them.
// =============================================================================
public class ReminderService(IServiceScopeFactory scopes, IConfiguration cf, ILogger<ReminderService> log) : BackgroundService
{
    // Address used for links in the e-mails. Set from the latest web request in
    // Program.cs (so it also works through Dev Tunnels); falls back to App:BaseUrl.
    public static string? BaseUrl;

    private static readonly TimeSpan Interval = TimeSpan.FromMinutes(1);

    protected override async Task ExecuteAsync(CancellationToken stop)
    {
        try { await Task.Delay(TimeSpan.FromSeconds(15), stop); }   // let the app finish starting
        catch (OperationCanceledException) { return; }

        using var timer = new PeriodicTimer(Interval);
        do
        {
            try
            {
                await SendDueRemindersAsync(stop);
            }
            catch (OperationCanceledException) { break; }
            catch (Exception ex)
            {
                // e.g. database not migrated yet - try again next minute
                log.LogWarning(ex, "Reminder check failed");
            }
        }
        while (await timer.WaitForNextTickAsync(stop).ConfigureAwait(false));
    }

    private async Task SendDueRemindersAsync(CancellationToken stop)
    {
        using var scope = scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var email = scope.ServiceProvider.GetRequiredService<EmailService>();
        var ns = scope.ServiceProvider.GetRequiredService<NotificationService>();

        var now = DateTime.Now;
        var today = DateOnly.FromDateTime(now);
        var lastDay = DateOnly.FromDateTime(now.AddHours(24));

        // Narrow down in SQL by date, then check the exact time in memory
        var list = await db.Appointments
            .Include(a => a.Client).Include(a => a.Consultant).Include(a => a.Service)
            .Where(a => a.Status == AppointmentStatus.Confirmed && !a.Reminder1Sent && a.Date >= today && a.Date <= lastDay)
            .ToListAsync(stop);

        foreach (var a in list)
        {
            var left = a.StartDateTime - now;
            if (left <= TimeSpan.Zero) continue;

            bool oneHour;
            if (left <= TimeSpan.FromHours(1))
            {
                oneHour = true;
                a.Reminder1Sent = true;
                a.Reminder24Sent = true;   // too late for the 24 h one
            }
            else if (left <= TimeSpan.FromHours(24) && !a.Reminder24Sent)
            {
                oneHour = false;
                a.Reminder24Sent = true;
            }
            else continue;

            var when = oneHour
                ? $"in {Math.Max(1, (int)Math.Round(left.TotalMinutes))} minutes"
                : (a.Date == today ? "today" : "tomorrow") + $" at {a.StartTime.Time12()}";

            var sent = email.Send(a.Client.Email, $"Reminder: your session {when} - {a.Reference}", BuildEmail(a, when));
            await ns.NotifyAsync(a.ClientId, $"Reminder: your session with {a.Consultant.Name} starts {when}.", $"/Appointment/Details/{a.Id}");

            db.AuditLogs.Add(new AuditLog
            {
                CreatedAt = DateTime.Now,
                UserName = "System",
                Role = "System",
                Action = AuditActions.ReminderSent,
                Entity = "Appointment",
                EntityId = a.Id.ToString(),
                Details = $"{(oneHour ? "1-hour" : "24-hour")} reminder to {a.Client.Name} ({a.Client.Email})" + (sent ? "" : " - saved to MailDrop"),
            });

            await db.SaveChangesAsync(stop);   // save one by one so nothing is sent twice
            log.LogInformation("Sent {Kind} reminder for {Ref}", oneHour ? "1h" : "24h", a.Reference);
        }
    }

    private string BuildEmail(Appointment a, string when)
    {
        var baseUrl = (BaseUrl ?? cf["App:BaseUrl"] ?? "https://localhost:7064").TrimEnd('/');
        var details = $"{baseUrl}/Appointment/Details/{a.Id}";
        var calendar = $"{baseUrl}/Appointment/Calendar/{a.Id}";
        string H(string? s) => WebUtility.HtmlEncode(s ?? "");

        var where = a.Mode == ConsultationMode.Online
            ? (a.MeetingLink != null
                ? $"Online - <a href='{H(a.MeetingLink)}'>{H(a.MeetingLink)}</a>"
                : "Online - the meeting link will appear on your appointment page")
            : $"{H(a.Consultant.OfficeAddress ?? "Consultant's office")}<br><small>Please show your QR e-ticket at the reception when you arrive.</small>";

        var body = $@"<p>Hi {H(a.Client.Name)},</p>
<p>This is a friendly reminder that your consultation starts <b>{H(when)}</b>.</p>
<table style='border-collapse:collapse;width:100%;font-size:14px'>
  <tr><td style='padding:6px 0;color:#64748b;width:120px'>Booking</td><td><b>{a.Reference}</b></td></tr>
  <tr><td style='padding:6px 0;color:#64748b'>Service</td><td>{H(a.Service.Name)}</td></tr>
  <tr><td style='padding:6px 0;color:#64748b'>Consultant</td><td>{H(a.Consultant.Name)}</td></tr>
  <tr><td style='padding:6px 0;color:#64748b'>Date &amp; time</td><td>{a.Date:dddd, d MMM yyyy}, {a.StartTime.Time12()} - {a.EndTime.Time12()}</td></tr>
  <tr><td style='padding:6px 0;color:#64748b;vertical-align:top'>Where</td><td>{where}</td></tr>
</table>
<p style='font-size:13px'><a href='{calendar}'>Add to my calendar (.ics)</a></p>";

        return EmailService.Template("Appointment reminder", body, "View Appointment", details);
    }
}

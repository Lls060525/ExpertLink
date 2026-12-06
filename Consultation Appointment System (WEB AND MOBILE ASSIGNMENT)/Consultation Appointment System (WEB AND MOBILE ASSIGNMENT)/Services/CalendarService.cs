using System.Net;
using System.Text;
using ExpertLink.Data;
using ExpertLink.Models;

namespace ExpertLink.Services;

// ===========================================================================
// iCalendar (.ics) invites
//   - every appointment keeps the SAME UID ({reference}@expertlink), so a calendar
//     app treats a new file as an update of the existing event, not a duplicate
//   - Appointment.CalendarSequence is increased on every change (confirm,
//     reschedule, cancel) and written as SEQUENCE, so the newest version wins
//   - e-mailed invites use METHOD:REQUEST (or METHOD:CANCEL when cancelled),
//     the "Add to calendar" download uses METHOD:PUBLISH
// ===========================================================================
public class CalendarService(AppDbContext db, EmailService email, ILogger<CalendarService> log)
{
    public enum Change { Confirmed, Rescheduled, Cancelled }

    private static string Esc(string? s) => (s ?? "").Replace("\\", "\\\\").Replace(";", "\\;").Replace(",", "\\,").Replace("\r", "").Replace("\n", "\\n");
    private static string Utc(DateTime d) => d.ToUniversalTime().ToString("yyyyMMdd'T'HHmmss'Z'");

    // Lines longer than 75 octets must be folded (RFC 5545 section 3.1)
    private static string Fold(string line)
    {
        if (Encoding.UTF8.GetByteCount(line) <= 75) return line;
        var sb = new StringBuilder();
        int bytes = 0;
        foreach (var ch in line)
        {
            int n = Encoding.UTF8.GetByteCount(ch.ToString());
            if (bytes + n > 74) { sb.Append("\r\n "); bytes = 1; }
            sb.Append(ch);
            bytes += n;
        }
        return sb.ToString();
    }

    public static string Uid(Appointment a) => $"{a.Reference}@expertlink";

    // a must include Client, Consultant and Service
    public static byte[] Build(Appointment a, bool forConsultant, string method, string url, string organizerEmail)
    {
        bool cancelled = a.Status is AppointmentStatus.Cancelled or AppointmentStatus.Rejected or AppointmentStatus.ConsultantNoShow;
        var other = forConsultant ? a.Client.Name : a.Consultant.Name;
        var location = a.Mode == ConsultationMode.Online
            ? a.MeetingLink ?? "Online (link on the ExpertLink appointment page)"
            : a.Consultant.OfficeAddress ?? "Consultant's office";
        var desc = $"ExpertLink booking {a.Reference}\n{a.Service.Name} with {other} ({a.Mode.Text()})" +
                   (a.Sessions > 1 ? $"\n{a.Sessions} sessions back-to-back" : "") +
                   (a.Concern != null ? $"\nConcern: {a.Concern}" : "") +
                   (cancelled && a.CancelReason != null ? $"\nCancelled: {a.CancelReason}" : "") + $"\n{url}";
        var attendee = forConsultant ? a.Consultant : (User)a.Client;

        var lines = new List<string>
        {
            "BEGIN:VCALENDAR", "VERSION:2.0", "PRODID:-//ExpertLink//Consultation Appointment System//EN",
            "CALSCALE:GREGORIAN", $"METHOD:{method}",
            "BEGIN:VEVENT",
            $"UID:{Uid(a)}",
            $"SEQUENCE:{a.CalendarSequence}",
            $"DTSTAMP:{Utc(DateTime.Now)}",
            $"DTSTART:{Utc(a.StartDateTime)}",
            $"DTEND:{Utc(a.EndDateTime)}",
            $"SUMMARY:{Esc((cancelled ? "CANCELLED: " : "") + $"{a.Service.Name} with {other}")}",
            $"LOCATION:{Esc(location)}",
            $"DESCRIPTION:{Esc(desc)}",
            $"URL:{url}",
            $"STATUS:{(cancelled ? "CANCELLED" : a.Status == AppointmentStatus.Pending ? "TENTATIVE" : "CONFIRMED")}",
        };
        if (method != "PUBLISH")
        {
            lines.Add($"ORGANIZER;CN={Esc("ExpertLink")}:mailto:{organizerEmail}");
            lines.Add($"ATTENDEE;CN={Esc(attendee.Name)};ROLE=REQ-PARTICIPANT;PARTSTAT=ACCEPTED;RSVP=FALSE:mailto:{attendee.Email}");
        }
        if (!cancelled)
            lines.AddRange(["BEGIN:VALARM", "ACTION:DISPLAY", "DESCRIPTION:ExpertLink session in 1 hour", "TRIGGER:-PT1H", "END:VALARM"]);
        lines.AddRange(["END:VEVENT", "END:VCALENDAR"]);

        return Encoding.UTF8.GetBytes(string.Join("\r\n", lines.Select(Fold)) + "\r\n");
    }

    // Increases the SEQUENCE and e-mails the updated invite to the client and the consultant.
    // a must include Client, Consultant, Service and Payment. Unpaid bookings never had an invite.
    public async Task SendUpdateAsync(Appointment a, Change change)
    {
        if (a.Payment == null) return;
        try
        {
            a.CalendarSequence++;
            await db.SaveChangesAsync();

            var url = $"{(ReminderService.BaseUrl ?? "https://localhost:7064").TrimEnd('/')}/Appointment/Details/{a.Id}";
            var method = change == Change.Cancelled ? "CANCEL" : "REQUEST";
            var (subject, heading) = change switch
            {
                Change.Confirmed => ($"Calendar invite: {a.Reference} confirmed", "Your session is confirmed"),
                Change.Rescheduled => ($"Calendar update: {a.Reference} moved to {a.Date:d MMM}, {a.StartTime.Time12()}", "Your session has a new time"),
                _ => ($"Calendar update: {a.Reference} cancelled", "Your session has been cancelled"),
            };
            var when = $"{a.Date:dddd, d MMM yyyy}, {a.StartTime.Time12()} - {a.EndTime.Time12()}";

            foreach (var (user, forConsultant) in new (User, bool)[] { (a.Client, false), (a.Consultant, true) })
            {
                var other = forConsultant ? a.Client.Name : a.Consultant.Name;
                var body = EmailService.Template(heading,
                    $"<p>Hi {WebUtility.HtmlEncode(user.Name)},</p>" +
                    $"<p><b>{WebUtility.HtmlEncode(a.Service.Name)}</b> with <b>{WebUtility.HtmlEncode(other)}</b> ({a.Reference})<br>{when} · {a.Mode.Text()}</p>" +
                    "<p>The attached calendar file updates the event that is already in your calendar app (Outlook, Google Calendar, Apple Calendar). Open it if your calendar did not update automatically.</p>",
                    "View Appointment", url);
                var ics = Build(a, forConsultant, method, url, email.FromAddress);
                email.Send(user.Email, subject, body,
                    new EmailService.Attachment($"{a.Reference}.ics", ics, $"text/calendar; method={method}; charset=UTF-8"));
            }
        }
        catch (Exception ex)
        {
            // A calendar e-mail must never break the booking action itself
            log.LogWarning(ex, "Could not send calendar update for appointment {Id}", a.Id);
        }
    }
}

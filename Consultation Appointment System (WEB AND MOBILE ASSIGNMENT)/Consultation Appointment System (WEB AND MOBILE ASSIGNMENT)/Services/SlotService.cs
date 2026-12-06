using ExpertLink.Data;
using ExpertLink.Models;
using Microsoft.EntityFrameworkCore;

namespace ExpertLink.Services;

// Calculates bookable time slots from the consultant's weekly availability,
// time off (whole days or time ranges), existing appointments and the
// consultant's buffer time between bookings.
public class SlotService(AppDbContext db)
{
    public const int SlotStepMinutes = 30;
    public const int MinLeadHours = 2;          // cannot book less than 2 hours ahead
    public const int MaxDaysAhead = 60;
    public const int UnpaidExpiryMinutes = 30;
    public const int InstantUnpaidMinutes = 10; // "Pay & Consult Now" must be paid quickly

    // Statuses that occupy a time slot
    // (a List, not an array, so that .Contains() in EF queries binds to List<T>.Contains)
    public static readonly List<AppointmentStatus> Blocking =
        [AppointmentStatus.Pending, AppointmentStatus.Confirmed, AppointmentStatus.CheckedIn, AppointmentStatus.Completed];

    // Auto-cancel bookings that were never paid (releases the slot)
    public async Task ExpireUnpaidAsync()
    {
        var cutoff = DateTime.Now.AddMinutes(-UnpaidExpiryMinutes);
        var instantCutoff = DateTime.Now.AddMinutes(-InstantUnpaidMinutes);
        var list = await db.Appointments
            .Where(a => a.Status == AppointmentStatus.Pending && a.Payment == null &&
                        (a.CreatedAt < cutoff || (a.IsInstant && a.CreatedAt < instantCutoff)))
            .ToListAsync();
        foreach (var a in list)
        {
            a.Status = AppointmentStatus.Cancelled;
            a.CancelReason = $"Auto-cancelled: payment not completed within {(a.IsInstant ? InstantUnpaidMinutes : UnpaidExpiryMinutes)} minutes.";
        }
        if (list.Count > 0) await db.SaveChangesAsync();
    }

    private static int Min(TimeOnly t) => t.Hour * 60 + t.Minute;

    // An existing booking of the SAME consultant needs `buffer` free minutes before and after a new booking.
    // The client's own bookings with other consultants, breaks and time off get no buffer.
    private record Busy(int Start, int End, bool SameConsultant);

    private static bool Clashes(IEnumerable<Busy> busy, int start, int end, int buffer) =>
        busy.Any(b => b.SameConsultant
            ? start < b.End + buffer && end + buffer > b.Start
            : start < b.End && end > b.Start);

    private async Task<(bool WholeDayOff, List<TimeOff> Ranges)> TimeOffAsync(int consultantId, DateOnly date)
    {
        var list = await db.TimeOffs.Where(t => t.ConsultantId == consultantId && t.Date == date).ToListAsync();
        return (list.Any(t => t.IsWholeDay), list.Where(t => !t.IsWholeDay).ToList());
    }

    private async Task<List<Busy>> BusyAsync(int consultantId, int clientId, DateOnly date, int excludeAppointmentId)
    {
        var list = await db.Appointments
            .Where(a => a.Date == date && Blocking.Contains(a.Status) && a.Id != excludeAppointmentId &&
                        (a.ConsultantId == consultantId || a.ClientId == clientId))
            .Select(a => new { a.StartTime, a.EndTime, a.ConsultantId })
            .ToListAsync();
        // a booking that ends exactly at midnight has EndTime 00:00 -> treat it as 24:00
        return list.Select(a => new Busy(Min(a.StartTime), a.EndTime <= a.StartTime ? 24 * 60 : Min(a.EndTime), a.ConsultantId == consultantId)).ToList();
    }

    // sessions = number of back-to-back sessions (1 or 2): the slot is one continuous block
    public async Task<List<SlotVM>> GetSlotsAsync(Service service, DateOnly date, int clientId, int excludeAppointmentId = 0, int sessions = 1)
    {
        var result = new List<SlotVM>();
        var today = DateOnly.FromDateTime(DateTime.Now);
        if (date < today || date > today.AddDays(MaxDaysAhead)) return result;

        var (wholeDay, offRanges) = await TimeOffAsync(service.ConsultantId, date);
        if (wholeDay) return result;

        var day = date.DayOfWeek;
        var windows = await db.Availabilities
            .Where(a => a.ConsultantId == service.ConsultantId && a.Day == day)
            .OrderBy(a => a.StartTime)
            .ToListAsync();

        // Appointments that block: the consultant's, plus the client's own (no double booking)
        var busy = await BusyAsync(service.ConsultantId, clientId, date, excludeAppointmentId);
        var buffer = await db.Consultants.Where(c => c.Id == service.ConsultantId).Select(c => c.BufferMinutes).FirstOrDefaultAsync();

        var earliest = DateTime.Now.AddHours(MinLeadHours);
        var length = service.DurationMinutes * Math.Clamp(sessions, 1, BookVM.MaxSessions);

        foreach (var w in windows)
        {
            var start = w.StartTime;
            while (true)
            {
                var end = start.AddMinutes(length);
                if (end <= start || end > w.EndTime) break;   // (end <= start) guards midnight wrap

                int s = Min(start), e = Min(end);
                bool taken = Clashes(busy, s, e, buffer);
                bool off = offRanges.Any(t => s < Min(t.EndTime!.Value) && e > Min(t.StartTime!.Value));
                bool tooSoon = date.ToDateTime(start) < earliest;

                result.Add(new SlotVM
                {
                    Start = start.ToString("HH:mm"),
                    End = end.ToString("HH:mm"),
                    Label = start.ToString("h:mm tt"),
                    Available = !taken && !off && !tooSoon
                });

                var next = start.AddMinutes(SlotStepMinutes);
                if (next <= start) break;
                start = next;
            }
        }
        return result;
    }

    public async Task<bool> IsSlotAvailableAsync(Service service, DateOnly date, TimeOnly start, int clientId, int excludeAppointmentId = 0, int sessions = 1)
    {
        var slots = await GetSlotsAsync(service, date, clientId, excludeAppointmentId, sessions);
        return slots.Any(s => s.Start == start.ToString("HH:mm") && s.Available);
    }

    // "Pay & Consult Now": are the consultant and the client both free from `from` for the service length?
    // (weekly hours do not apply, the consultant's "Take instant sessions" switch does)
    public async Task<string?> InstantBlockerAsync(Service service, int clientId, DateTime from, int excludeAppointmentId = 0)
    {
        var date = DateOnly.FromDateTime(from);
        var start = TimeOnly.FromDateTime(from);
        var end = start.AddMinutes(service.DurationMinutes);
        if (end <= start) return "This session would run past midnight. Please book a scheduled session instead.";

        var (wholeDay, offRanges) = await TimeOffAsync(service.ConsultantId, date);
        int s = Min(start), e = s + service.DurationMinutes;
        if (wholeDay || offRanges.Any(t => s < Min(t.EndTime!.Value) && e > Min(t.StartTime!.Value)))
            return "The consultant is on leave right now.";

        var busy = await BusyAsync(service.ConsultantId, clientId, date, excludeAppointmentId);
        var buffer = await db.Consultants.Where(c => c.Id == service.ConsultantId).Select(c => c.BufferMinutes).FirstOrDefaultAsync();
        if (busy.Any(b => !b.SameConsultant && s < b.End && e > b.Start))
            return "You already have another session at this time.";
        if (Clashes(busy.Where(b => b.SameConsultant), s, e, buffer))
            return "The consultant is in another session right now. Please try again later or book a scheduled session.";
        return null;
    }
}

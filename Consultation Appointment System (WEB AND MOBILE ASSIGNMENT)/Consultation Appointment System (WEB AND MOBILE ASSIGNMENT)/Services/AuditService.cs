using System.Security.Claims;
using ExpertLink.Data;
using ExpertLink.Models;

namespace ExpertLink.Services;

// Writes one row to the AuditLogs table. Never throws: a logging problem must not
// stop the user's action. Passwords, card numbers and tokens are never logged.
public class AuditService(AppDbContext db, IHttpContextAccessor ct, ILogger<AuditService> log)
{
    // actor: pass the user when they are not signed in yet (login, registration,
    // password reset); otherwise the signed-in user is used.
    public async Task LogAsync(string action, string? entity = null, object? entityId = null, string? details = null, User? actor = null)
    {
        var http = ct.HttpContext;
        var principal = http?.User;
        bool signedIn = principal?.Identity?.IsAuthenticated == true;

        var entry = new AuditLog
        {
            CreatedAt = DateTime.Now,
            UserId = actor?.Id ?? (signedIn ? (int?)principal!.GetUserId() : null),
            UserName = Cut(actor?.Name ?? (signedIn ? principal!.Identity!.Name : null) ?? "Guest", 100)!,
            Role = Cut(actor?.Role ?? (signedIn ? principal!.FindFirstValue(ClaimTypes.Role) : null) ?? "Guest", 20)!,
            Action = Cut(action, 40)!,
            Entity = Cut(entity, 30),
            EntityId = Cut(entityId?.ToString(), 30),
            Details = Cut(details, 500),
            IpAddress = Cut(http?.Connection.RemoteIpAddress?.ToString(), 45),
        };

        try
        {
            db.AuditLogs.Add(entry);
            await db.SaveChangesAsync();
        }
        catch (Exception ex)
        {
            db.Entry(entry).State = Microsoft.EntityFrameworkCore.EntityState.Detached;
            log.LogWarning(ex, "Could not write audit log entry {Action}", action);
        }
    }

    private static string? Cut(string? s, int max) => s == null ? null : s.Length <= max ? s : s[..max];
}

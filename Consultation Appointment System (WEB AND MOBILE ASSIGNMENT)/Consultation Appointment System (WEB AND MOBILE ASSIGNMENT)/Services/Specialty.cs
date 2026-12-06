using ExpertLink.Data;
using ExpertLink.Models;
using Microsoft.AspNetCore.Mvc.Rendering;
using Microsoft.EntityFrameworkCore;

namespace ExpertLink.Services;

// Specialty drop-down with an "Others" option: a consultant who picks it types
// their own specialty (stored in Consultant.CustomSpecialty) and is linked to
// the "Others" category so directory filters still work.
public static class Specialty
{
    public const string OthersName = "Others";

    public static async Task<Category> GetOrCreateOthersAsync(AppDbContext db)
    {
        var c = await db.Categories.FirstOrDefaultAsync(x => x.Name == OthersName);
        if (c != null) return c;
        c = new Category { Name = OthersName, Icon = "bi-three-dots", Description = "Specialties not listed above (typed by the consultant)", IsActive = true };
        db.Categories.Add(c);
        await db.SaveChangesAsync();
        return c;
    }

    // Active categories (plus the consultant's current one) with "Others" always last
    public static async Task<List<SelectListItem>> ListAsync(AppDbContext db, int? currentId = null)
    {
        var others = await GetOrCreateOthersAsync(db);
        var list = await db.Categories
            .Where(c => (c.IsActive || c.Id == currentId) && c.Id != others.Id)
            .OrderBy(c => c.Name)
            .Select(c => new SelectListItem(c.Name, c.Id.ToString()))
            .ToListAsync();
        list.Add(new SelectListItem("Others (please specify)", others.Id.ToString()));
        return list;
    }

    // Validates the CategoryId / CustomSpecialty pair. Returns the cleaned custom text (null unless "Others").
    public static async Task<(string? Custom, string? CategoryError, string? CustomError)> CheckAsync(AppDbContext db, int? categoryId, string? custom, int? currentId = null)
    {
        if (categoryId == null) return (null, null, null);   // [Required] reports it
        var others = await GetOrCreateOthersAsync(db);
        if (categoryId == others.Id)
        {
            custom = custom?.Trim();
            if (string.IsNullOrWhiteSpace(custom)) return (null, null, "Please type your specialty.");
            if (string.Equals(custom, OthersName, StringComparison.OrdinalIgnoreCase))
                return (null, null, "Please type your actual specialty, not \"Others\".");
            return (custom, null, null);
        }
        bool ok = await db.Categories.AnyAsync(c => c.Id == categoryId && (c.IsActive || c.Id == currentId));
        return (null, ok ? null : "Invalid specialty.", null);
    }
}

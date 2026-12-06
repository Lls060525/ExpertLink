using ExpertLink.Data;
using ExpertLink.Models;
using ExpertLink.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace ExpertLink.Controllers;

// FAVOURITE CONSULTANTS (Client): save / unsave with the heart button, "My Favourites" page.
[Authorize(Roles = "Client")]
public class FavouritesController(AppDbContext db) : Controller
{
    private int Me => User.GetUserId();

    public async Task<IActionResult> Index(string? sort)
    {
        var q = db.Favourites.Where(f => f.ClientId == Me && f.Consultant.IsActive && f.Consultant.IsApproved);
        q = sort switch
        {
            "name" => q.OrderBy(f => f.Consultant.Name),
            "rating" => q.OrderByDescending(f => f.Consultant.Appointments.Where(a => a.Review != null).Average(a => (double?)a.Review!.Rating) ?? 0),
            _ => q.OrderByDescending(f => f.CreatedAt),
        };
        ViewBag.Sort = sort ?? "recent";
        var list = await q.Select(f => new FavouriteRowVM
        {
            SavedAt = f.CreatedAt,
            Card = new ConsultantCardVM
            {
                Id = f.Consultant.Id,
                Name = f.Consultant.Name,
                Title = f.Consultant.Title,
                PhotoURL = f.Consultant.PhotoStatus == PhotoStatus.Approved ? f.Consultant.PhotoURL : null,
                Category = f.Consultant.CustomSpecialty ?? f.Consultant.Category!.Name,
                CategoryIcon = f.Consultant.Category.Icon,
                YearsExperience = f.Consultant.YearsExperience,
                Rating = f.Consultant.Appointments.Where(a => a.Review != null).Average(a => (double?)a.Review!.Rating) ?? 0,
                ReviewCount = f.Consultant.Appointments.Count(a => a.Review != null),
                MinFee = f.Consultant.Services.Where(s => s.IsActive).Min(s => (decimal?)s.Fee),
                Online = f.Consultant.Services.Any(s => s.IsActive && s.AllowOnline),
                InPerson = f.Consultant.Services.Any(s => s.IsActive && s.AllowInPerson),
            },
            BookedBefore = f.Consultant.Appointments.Any(a => a.ClientId == Me && a.Status == AppointmentStatus.Completed),
        }).ToListAsync();
        return View(list);
    }

    // Heart button (AJAX). Returns the new state and how many clients saved this consultant.
    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> Toggle(int id)
    {
        if (!await db.Consultants.AnyAsync(c => c.Id == id && c.IsApproved && c.IsActive)) return NotFound();
        var fav = await db.Favourites.FindAsync(Me, id);
        if (fav == null) db.Favourites.Add(new Favourite { ClientId = Me, ConsultantId = id });
        else db.Favourites.Remove(fav);
        await db.SaveChangesAsync();

        var saved = fav == null;
        var count = await db.Favourites.CountAsync(f => f.ConsultantId == id);
        if (Request.Headers.XRequestedWith == "XMLHttpRequest")
            return Json(new { saved, count });
        TempData["Info"] = saved ? "Saved to your favourites." : "Removed from your favourites.";
        return Redirect(Request.Headers.Referer.ToString() is { Length: > 0 } back ? back : Url.Action("Index")!);
    }

    public class FavouriteRowVM
    {
        public ConsultantCardVM Card { get; set; } = null!;
        public DateTime SavedAt { get; set; }
        public bool BookedBefore { get; set; }
    }
}

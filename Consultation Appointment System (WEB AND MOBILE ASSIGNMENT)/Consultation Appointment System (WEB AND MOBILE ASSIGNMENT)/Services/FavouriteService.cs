using System.Security.Claims;
using ExpertLink.Data;
using Microsoft.EntityFrameworkCore;

namespace ExpertLink.Services;

// The signed-in client's favourite consultant ids, loaded once per request
// (consultant cards on a page all ask for it, so it is cached).
public class FavouriteService(AppDbContext db, IHttpContextAccessor ct)
{
    private HashSet<int>? ids;

    public async Task<HashSet<int>> IdsAsync()
    {
        if (ids != null) return ids;
        var user = ct.HttpContext?.User;
        if (user?.IsInRole("Client") != true) return ids = [];
        var me = user.GetUserId();
        return ids = (await db.Favourites.Where(f => f.ClientId == me).Select(f => f.ConsultantId).ToListAsync()).ToHashSet();
    }
}

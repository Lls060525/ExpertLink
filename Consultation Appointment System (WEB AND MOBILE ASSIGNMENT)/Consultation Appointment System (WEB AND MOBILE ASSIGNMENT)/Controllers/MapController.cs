using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace ExpertLink.Controllers;

// ---------------------------------------------------------------------------
// MAP PROXY: the server downloads OpenStreetMap tiles and address searches
// (Nominatim) with a proper User-Agent, and caches tiles on disk (TileCache/).
// The browser only talks to our own site, so the maps keep working behind a
// tunnel / proxy and OpenStreetMap's volunteer servers are not overloaded
// (as required by the OSM tile usage policy).
// ---------------------------------------------------------------------------
[AllowAnonymous]
public class MapController(IHttpClientFactory http, IWebHostEnvironment en, ILogger<MapController> log) : Controller
{
    private static readonly TimeSpan CacheAge = TimeSpan.FromDays(7);

    // GET /map/tile/{z}/{x}/{y}.png
    [HttpGet("map/tile/{z:int}/{x:int}/{y:int}.png")]
    [ResponseCache(Duration = 604800, Location = ResponseCacheLocation.Any)]
    public async Task<IActionResult> Tile(int z, int x, int y)
    {
        if (z < 0 || z > 19) return NotFound();
        int max = 1 << z;
        if (x < 0 || y < 0 || x >= max || y >= max) return NotFound();

        var path = Path.Combine(en.ContentRootPath, "TileCache", z.ToString(), x.ToString(), y + ".png");
        if (System.IO.File.Exists(path) && DateTime.Now - System.IO.File.GetLastWriteTime(path) < CacheAge)
            return PhysicalFile(path, "image/png");

        try
        {
            using var resp = await http.CreateClient("osm").GetAsync($"https://tile.openstreetmap.org/{z}/{x}/{y}.png");
            if (!resp.IsSuccessStatusCode)
            {
                log.LogWarning("OSM tile {Z}/{X}/{Y} returned {Status}", z, x, y, (int)resp.StatusCode);
                return System.IO.File.Exists(path) ? PhysicalFile(path, "image/png") : StatusCode((int)resp.StatusCode);
            }
            var bytes = await resp.Content.ReadAsByteArrayAsync();
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            await System.IO.File.WriteAllBytesAsync(path, bytes);
            return File(bytes, "image/png");
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            log.LogWarning(ex, "OSM tile {Z}/{X}/{Y} failed", z, x, y);
            return System.IO.File.Exists(path) ? PhysicalFile(path, "image/png") : StatusCode(502);
        }
    }

    // GET /map/search?q=...   (address -> coordinates, Malaysia only)
    [HttpGet("map/search")]
    public async Task<IActionResult> Search(string? q)
    {
        q = (q ?? "").Trim();
        if (q.Length < 3 || q.Length > 200) return Json(Array.Empty<object>());
        try
        {
            var url = "https://nominatim.openstreetmap.org/search?format=json&limit=1&countrycodes=my&q=" + Uri.EscapeDataString(q);
            var json = await http.CreateClient("osm").GetStringAsync(url);
            return Content(json, "application/json");
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            log.LogWarning(ex, "Nominatim search failed");
            return StatusCode(502);
        }
    }

    // GET /map/reverse?lat=..&lon=..   (coordinates -> address, Malaysia only)
    // Called by the consultant profile map when the pin is placed / dragged.
    // Returns { ok, address } or { ok: false, message }.
    public const int AddressMaxLength = 200;   // = Consultant.OfficeAddress [MaxLength]

    [HttpGet("map/reverse")]
    public async Task<IActionResult> Reverse(double? lat, double? lon)
    {
        if (lat == null || lon == null || double.IsNaN(lat.Value) || double.IsNaN(lon.Value))
            return BadRequest(new { ok = false, message = "Missing coordinates." });
        // Rough bounding box of Malaysia (Peninsular + Sabah/Sarawak), checked before calling Nominatim
        if (lat < 0.8 || lat > 7.5 || lon < 99.5 || lon > 119.5)
            return Json(new { ok = false, message = "Please choose a location in Malaysia." });

        try
        {
            var inv = System.Globalization.CultureInfo.InvariantCulture;
            var url = $"https://nominatim.openstreetmap.org/reverse?format=jsonv2&zoom=18&addressdetails=1&accept-language=en" +
                      $"&lat={lat.Value.ToString("F6", inv)}&lon={lon.Value.ToString("F6", inv)}";
            var json = await http.CreateClient("osm").GetStringAsync(url);
            using var doc = System.Text.Json.JsonDocument.Parse(json);
            var root = doc.RootElement;

            if (root.TryGetProperty("error", out _))
                return Json(new { ok = false, message = "No address was found at this point. Please type the address." });

            var country = root.TryGetProperty("address", out var a) && a.TryGetProperty("country_code", out var cc) ? cc.GetString() : null;
            if (!string.Equals(country, "my", StringComparison.OrdinalIgnoreCase))
                return Json(new { ok = false, message = "Please choose a location in Malaysia." });

            var address = root.TryGetProperty("display_name", out var dn) ? dn.GetString() : null;
            if (string.IsNullOrWhiteSpace(address))
                return Json(new { ok = false, message = "No address was found at this point. Please type the address." });

            // Drop the trailing ", Malaysia" (all addresses are in Malaysia) and cap the length
            address = System.Text.RegularExpressions.Regex.Replace(address.Trim(), @",\s*Malaysia$", "");
            if (address.Length > AddressMaxLength)
            {
                var cut = address[..AddressMaxLength];
                var comma = cut.LastIndexOf(',');
                address = comma > AddressMaxLength / 2 ? cut[..comma] : cut.TrimEnd();
            }
            return Json(new { ok = true, address });
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or System.Text.Json.JsonException)
        {
            log.LogWarning(ex, "Nominatim reverse geocoding failed");
            return StatusCode(502, new { ok = false, message = "Address lookup is unavailable right now. Please type the address." });
        }
    }
}

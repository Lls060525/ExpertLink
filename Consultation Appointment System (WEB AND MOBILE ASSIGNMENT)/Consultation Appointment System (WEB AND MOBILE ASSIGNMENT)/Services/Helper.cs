using System.Security.Claims;
using System.Text.RegularExpressions;
using ExpertLink.Models;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Identity;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.Formats.Jpeg;
using SixLabors.ImageSharp.Processing;

namespace ExpertLink.Services;

// General helper: password hashing, cookie sign-in/out, photo upload, theme.
public class Helper(IWebHostEnvironment en, IHttpContextAccessor ct)
{
    // ===================================================================
    // Password hashing (PBKDF2 via PasswordHasher - NOT the Identity framework)
    // ===================================================================
    private readonly PasswordHasher<object> ph = new();

    public string HashPassword(string password) => ph.HashPassword(0, password);

    public bool VerifyPassword(string hash, string password) =>
        ph.VerifyHashedPassword(0, hash, password) != PasswordVerificationResult.Failed;

    // ===================================================================
    // Manual cookie authentication
    // ===================================================================
    public async Task SignIn(User u, bool rememberMe)
    {
        var claims = new List<Claim>
        {
            new(ClaimTypes.NameIdentifier, u.Id.ToString()),
            new(ClaimTypes.Name, u.Name),
            new(ClaimTypes.Email, u.Email),
            new(ClaimTypes.Role, u.Role),
            new("Photo", u.PhotoURL ?? ""),
        };
        var identity = new ClaimsIdentity(claims, CookieAuthenticationDefaults.AuthenticationScheme);
        var principal = new ClaimsPrincipal(identity);
        var props = new AuthenticationProperties { IsPersistent = rememberMe };
        await ct.HttpContext!.SignInAsync(CookieAuthenticationDefaults.AuthenticationScheme, principal, props);
    }

    // Re-issue the cookie after the profile (name / photo) changed
    public async Task RefreshSignIn(User u)
    {
        var auth = await ct.HttpContext!.AuthenticateAsync(CookieAuthenticationDefaults.AuthenticationScheme);
        await SignIn(u, auth.Properties?.IsPersistent ?? false);
    }

    public async Task SignOut()
    {
        await ct.HttpContext!.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
    }

    // ===================================================================
    // User preference: theme (light / dark) stored in DB + cookie
    // ===================================================================
    public void SetThemeCookie(string theme)
    {
        ct.HttpContext!.Response.Cookies.Append("theme", theme == "dark" ? "dark" : "light",
            new CookieOptions { Expires = DateTimeOffset.Now.AddYears(1), IsEssential = true, HttpOnly = false });
    }

    // ===================================================================
    // Photo upload (validated + resized with ImageSharp)
    // ===================================================================
    public string ValidatePhoto(IFormFile f)
    {
        var reType = new Regex(@"^image\/(jpeg|png|webp)$", RegexOptions.IgnoreCase);
        var reName = new Regex(@"^.+\.(jpeg|jpg|png|webp)$", RegexOptions.IgnoreCase);

        if (!reType.IsMatch(f.ContentType) || !reName.IsMatch(f.FileName))
            return "Only JPG, PNG or WEBP photos are allowed.";
        if (f.Length > 2 * 1024 * 1024)
            return "Photo size must not exceed 2 MB.";
        return "";
    }

    // square = true  -> cropped square avatar (e.g. 400x400)
    // square = false -> keeps aspect ratio, fits within width x height
    public string SavePhoto(IFormFile f, string folder, int width = 400, int height = 400, bool square = true)
    {
        var dir = Path.Combine(en.WebRootPath, "uploads", folder);
        Directory.CreateDirectory(dir);

        var file = Guid.NewGuid().ToString("n") + ".jpg";
        var path = Path.Combine(dir, file);

        var options = new ResizeOptions
        {
            Size = new Size(width, height),
            Mode = square ? ResizeMode.Crop : ResizeMode.Max,
        };

        using var stream = f.OpenReadStream();
        using var img = Image.Load(stream);
        img.Mutate(x => x.AutoOrient().Resize(options));
        img.Save(path, new JpegEncoder { Quality = 85 });

        return $"/uploads/{folder}/{file}";
    }

    // -------------------------------------------------------------------
    // Temporary photo: when a registration form fails validation, the photo the
    // user already chose is saved here so it is not lost when the form reloads.
    // -------------------------------------------------------------------
    private static readonly Regex TempName = new(@"^[a-f0-9]{32}\.jpg$");

    public string SaveTempPhoto(IFormFile f)
    {
        CleanTempPhotos();
        var url = SavePhoto(f, "temp");
        return Path.GetFileName(url);
    }

    public bool TempPhotoExists(string? name) =>
        name != null && TempName.IsMatch(name) && File.Exists(Path.Combine(en.WebRootPath, "uploads", "temp", name));

    public static string? TempPhotoUrl(string? name) =>
        name != null && TempName.IsMatch(name) ? $"/uploads/temp/{name}" : null;

    // Moves a temporary photo into its final folder and returns the new URL
    public string? PromoteTempPhoto(string? name, string folder)
    {
        if (!TempPhotoExists(name)) return null;
        var dir = Path.Combine(en.WebRootPath, "uploads", folder);
        Directory.CreateDirectory(dir);
        File.Move(Path.Combine(en.WebRootPath, "uploads", "temp", name!), Path.Combine(dir, name!));
        return $"/uploads/{folder}/{name}";
    }

    // Temporary photos older than one day are never going to be used
    private void CleanTempPhotos()
    {
        try
        {
            var dir = new DirectoryInfo(Path.Combine(en.WebRootPath, "uploads", "temp"));
            if (!dir.Exists) return;
            foreach (var f in dir.GetFiles("*.jpg").Where(f => f.LastWriteTime < DateTime.Now.AddDays(-1)))
                f.Delete();
        }
        catch (IOException) { }
    }

    public void DeletePhoto(string? url)
    {
        if (string.IsNullOrEmpty(url) || !url.StartsWith("/uploads/")) return;
        var path = Path.Combine(en.WebRootPath, url.TrimStart('/').Replace('/', Path.DirectorySeparatorChar));
        if (File.Exists(path)) File.Delete(path);
    }

    // ===================================================================
    // Misc
    // ===================================================================
    public static string Avatar(string? url) => string.IsNullOrEmpty(url) ? "/images/avatar.svg" : url;

    public static string Money(decimal amount) => "RM " + amount.ToString("N2");

    // Notification text: **Name** is shown in bold (everything is HTML-encoded first, so it is safe)
    public static string NotifHtml(string? message) =>
        Regex.Replace(System.Net.WebUtility.HtmlEncode(message ?? ""), @"\*\*(.+?)\*\*", "<b class=\"notif-name\">$1</b>");

    // Amount in words for official receipts, e.g. 120.50 -> "Ringgit Malaysia One Hundred Twenty and Sen Fifty Only"
    public static string MoneyInWords(decimal amount)
    {
        amount = Math.Round(Math.Abs(amount), 2);
        long ringgit = (long)Math.Floor(amount);
        int sen = (int)((amount - ringgit) * 100);
        var text = "Ringgit Malaysia " + (ringgit == 0 ? "Zero" : Words(ringgit));
        if (sen > 0) text += " and Sen " + Words(sen);
        return text + " Only";
    }

    private static readonly string[] Ones = ["", "One", "Two", "Three", "Four", "Five", "Six", "Seven", "Eight", "Nine", "Ten",
        "Eleven", "Twelve", "Thirteen", "Fourteen", "Fifteen", "Sixteen", "Seventeen", "Eighteen", "Nineteen"];
    private static readonly string[] Tens = ["", "", "Twenty", "Thirty", "Forty", "Fifty", "Sixty", "Seventy", "Eighty", "Ninety"];

    private static string Words(long n)
    {
        if (n < 20) return Ones[n];
        if (n < 100) return Tens[n / 10] + (n % 10 > 0 ? " " + Ones[n % 10] : "");
        if (n < 1000) return Ones[n / 100] + " Hundred" + (n % 100 > 0 ? " " + Words(n % 100) : "");
        if (n < 1_000_000) return Words(n / 1000) + " Thousand" + (n % 1000 > 0 ? " " + Words(n % 1000) : "");
        return Words(n / 1_000_000) + " Million" + (n % 1_000_000 > 0 ? " " + Words(n % 1_000_000) : "");
    }
}

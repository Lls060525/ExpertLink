using ExpertLink.Data;
using ExpertLink.Hubs;
using ExpertLink.Services;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.EntityFrameworkCore;

var builder = WebApplication.CreateBuilder(args);

// Private settings (e.g. Gmail App Password) - this file is git-ignored
builder.Configuration.AddJsonFile("appsettings.Local.json", optional: true, reloadOnChange: true);

// ---------------------------------------------------------------------------
// MVC + SignalR
// ---------------------------------------------------------------------------
builder.Services.AddControllersWithViews();
builder.Services.AddSignalR();
builder.Services.AddHttpContextAccessor();

// HttpClient for the OpenStreetMap tile / address-search proxy (MapController).
// OSM requires a User-Agent that identifies the application.
builder.Services.AddHttpClient("osm", c =>
{
    c.DefaultRequestHeaders.UserAgent.ParseAdd("ExpertLink/1.0 (BMIT2023 student assignment)");
    c.Timeout = TimeSpan.FromSeconds(10);
});

// Behind a tunnel / proxy (e.g. Visual Studio Dev Tunnels): use the public host name
// so generated links (Stripe return URL, e-mail verification, password reset) work.
builder.Services.Configure<ForwardedHeadersOptions>(o =>
{
    o.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto | ForwardedHeaders.XForwardedHost;
    o.KnownNetworks.Clear();
    o.KnownProxies.Clear();
});

// Session (used by captcha + failed login counter)
builder.Services.AddDistributedMemoryCache();
builder.Services.AddSession(o =>
{
    o.IdleTimeout = TimeSpan.FromMinutes(20);
    o.Cookie.HttpOnly = true;
    o.Cookie.IsEssential = true;
});

// ---------------------------------------------------------------------------
// Data layer: EF Core + SQL Server Express (file-based .mdf in the project folder)
// ---------------------------------------------------------------------------
// The database name is made unique per project folder, so copies of the project
// (e.g. a teammate's clone) never clash inside LocalDB.
var dbName = "ExpertLink_" + Convert.ToHexString(
    System.Security.Cryptography.SHA1.HashData(System.Text.Encoding.UTF8.GetBytes(builder.Environment.ContentRootPath.ToLowerInvariant())))[..8];
var connectionString = new Microsoft.Data.SqlClient.SqlConnectionStringBuilder(
    builder.Configuration.GetConnectionString("DefaultConnection")!
        .Replace("|DataDirectory|", builder.Environment.ContentRootPath))
{
    InitialCatalog = dbName
}.ConnectionString;
builder.Services.AddDbContext<AppDbContext>(o =>
    o.UseSqlServer(connectionString, sql => sql.UseQuerySplittingBehavior(QuerySplittingBehavior.SplitQuery)));

// ---------------------------------------------------------------------------
// Security: manual cookie-based authentication (NO ASP.NET Core Identity)
// ---------------------------------------------------------------------------
builder.Services.AddAuthentication(CookieAuthenticationDefaults.AuthenticationScheme)
    .AddCookie(o =>
    {
        o.LoginPath = "/Account/Login";
        o.LogoutPath = "/Account/Logout";
        o.AccessDeniedPath = "/Account/AccessDenied";
        o.ExpireTimeSpan = TimeSpan.FromHours(8);
        o.SlidingExpiration = true;
        o.Cookie.Name = "ExpertLink.Auth";
        o.Cookie.HttpOnly = true;
    });
builder.Services.AddAuthorization();

// ---------------------------------------------------------------------------
// Application services
// ---------------------------------------------------------------------------
builder.Services.AddScoped<Helper>();
builder.Services.AddScoped<EmailService>();
builder.Services.AddScoped<SlotService>();
builder.Services.AddScoped<StripeService>();
builder.Services.AddScoped<ReportService>();
builder.Services.AddScoped<AuditService>();
builder.Services.AddScoped<FavouriteService>();
builder.Services.AddScoped<VoucherService>();
builder.Services.AddScoped<CalendarService>();
builder.Services.AddScoped<ConductService>();
builder.Services.AddHostedService<ReminderService>();   // e-mail reminders (runs every minute)
builder.Services.AddScoped<NotificationService>();
builder.Services.AddSingleton<CaptchaService>();

// PDF reports (QuestPDF) - free Community licence for students / small businesses
QuestPDF.Settings.License = QuestPDF.Infrastructure.LicenseType.Community;

var app = builder.Build();

// Apply migrations and insert sample data (only if a migration has been created)
using (var scope = app.Services.CreateScope())
{
    var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
    if (db.Database.GetMigrations().Any())
    {
        db.Database.Migrate();
        var hp = scope.ServiceProvider.GetRequiredService<Helper>();
        DbSeeder.Seed(db, hp);
        DbSeeder.SeedVouchers(db);
    }
}

app.UseForwardedHeaders();
// Remember the site address for links in background e-mails (reminders)
app.Use((ctx, next) =>
{
    ReminderService.BaseUrl = $"{ctx.Request.Scheme}://{ctx.Request.Host}{ctx.Request.PathBase}";
    return next();
});

// AJAX pages (consultant directory, admin user list) load only part of a page into the same
// address (history.replaceState). Without this, pressing the browser's Back button can show
// that cached bare fragment (no layout, no CSS) instead of the full page.
//  - Vary: X-Requested-With -> the full page and the AJAX fragment are different cache entries
//  - AJAX fragments are never stored in the browser cache
app.Use((ctx, next) =>
{
    var ajax = ctx.Request.Headers.XRequestedWith == "XMLHttpRequest";
    ctx.Response.OnStarting(() =>
    {
        ctx.Response.Headers.Append("Vary", "X-Requested-With");
        if (ajax) ctx.Response.Headers.CacheControl = "no-store, no-cache, must-revalidate";
        return Task.CompletedTask;
    });
    return next();
});

if (!app.Environment.IsDevelopment())
{
    app.UseExceptionHandler("/Home/Error");
    app.UseHsts();
}
app.UseStatusCodePagesWithReExecute("/Home/Status/{0}");

app.UseHttpsRedirection();
app.UseRequestLocalization("en-US");
app.UseStaticFiles();          // serves runtime-uploaded photos under wwwroot/uploads
app.UseRouting();

app.UseSession();
app.UseAuthentication();
app.UseAuthorization();

app.MapStaticAssets();
app.MapControllerRoute(
    name: "default",
    pattern: "{controller=Home}/{action=Index}/{id?}")
    .WithStaticAssets();
app.MapHub<AppHub>("/hub");

app.Run();

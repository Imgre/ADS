using System.Net;
using System.Text;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;
using Web.Data;
using Web.Security;
using Web.Services;

var builder = WebApplication.CreateBuilder(args);
var trustLoopbackProxyHeaders = builder.Configuration.GetValue<bool>("ReverseProxy:TrustLoopbackProxyHeaders");
if (trustLoopbackProxyHeaders)
{
    builder.Services.Configure<ForwardedHeadersOptions>(options =>
    {
        options.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;
        options.ForwardLimit = 1;
        options.KnownIPNetworks.Clear();
        options.KnownProxies.Clear();
        options.KnownProxies.Add(IPAddress.Loopback);
        options.KnownProxies.Add(IPAddress.IPv6Loopback);
        options.KnownProxies.Add(IPAddress.Loopback.MapToIPv6());
    });
}

var dataProtectionPath = builder.Configuration["DataProtection:KeyRingPath"];
if (!string.IsNullOrWhiteSpace(dataProtectionPath))
{
    var absoluteKeyRingPath = Path.GetFullPath(dataProtectionPath, builder.Environment.ContentRootPath);
    Directory.CreateDirectory(absoluteKeyRingPath);
    builder.Services.AddDataProtection()
        .PersistKeysToFileSystem(new DirectoryInfo(absoluteKeyRingPath))
        .SetApplicationName("AmbulanceDecisionSupport");
}

var analyticsApiKey = builder.Configuration["AnalyticsApi:ApiKey"];
if (string.IsNullOrWhiteSpace(analyticsApiKey) || Encoding.UTF8.GetByteCount(analyticsApiKey) < 32)
{
    throw new InvalidOperationException(
        "Set AnalyticsApi__ApiKey to a random secret of at least 32 bytes before starting the application.");
}

var authDatabasePath = Path.GetFullPath(
    builder.Configuration["Authentication:DatabasePath"] ?? "App_Data/auth.db",
    builder.Environment.ContentRootPath);
Directory.CreateDirectory(Path.GetDirectoryName(authDatabasePath)!);

builder.Services.AddControllersWithViews(options =>
    options.Filters.Add(new Microsoft.AspNetCore.Mvc.AutoValidateAntiforgeryTokenAttribute()));
builder.Services.AddAntiforgery(options =>
{
    options.Cookie.Name = builder.Environment.IsDevelopment()
        ? ".AspNetCore.Antiforgery"
        : "__Host-Dispatch.Antiforgery";
    options.Cookie.HttpOnly = true;
    options.Cookie.SameSite = SameSiteMode.Strict;
    options.Cookie.Path = "/";
    options.Cookie.Domain = null;
    options.Cookie.SecurePolicy = builder.Environment.IsDevelopment()
        ? CookieSecurePolicy.SameAsRequest
        : CookieSecurePolicy.Always;
});
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddSingleton<SqliteConnectionFactory>();
builder.Services.AddSingleton<DbInitializer>();
builder.Services.AddSingleton<DispatchRepository>();
builder.Services.AddSingleton<AnalyticsRepository>();
builder.Services.AddSingleton<DashboardRepository>();
builder.Services.AddSingleton<DatabaseExplorerService>();
builder.Services.AddSingleton<ArchitectureStatusService>();
builder.Services.AddHttpClient("architecture-health", client =>
    client.Timeout = TimeSpan.FromSeconds(2));
if (builder.Environment.IsDevelopment() && builder.Configuration.GetValue<bool>("AnalyticsApi:StartLocalProcess"))
    builder.Services.AddHostedService<LocalAnalyticsProcess>();

builder.Services.AddDbContext<AuthDbContext>(options =>
    options.UseSqlite($"Data Source={authDatabasePath};Foreign Keys=True"));
builder.Services.AddIdentity<IdentityUser, IdentityRole>(options =>
    {
        options.User.RequireUniqueEmail = false;
        options.Password.RequiredLength = 12;
        options.Password.RequireDigit = true;
        options.Password.RequireLowercase = true;
        options.Password.RequireUppercase = true;
        options.Password.RequireNonAlphanumeric = true;
        options.Lockout.AllowedForNewUsers = true;
        options.Lockout.MaxFailedAccessAttempts = 5;
        options.Lockout.DefaultLockoutTimeSpan = TimeSpan.FromMinutes(15);
        options.SignIn.RequireConfirmedAccount = false;
    })
    .AddEntityFrameworkStores<AuthDbContext>()
    .AddDefaultTokenProviders();

builder.Services.ConfigureApplicationCookie(options =>
{
    options.LoginPath = "/Account/Login";
    options.AccessDeniedPath = "/Account/AccessDenied";
    options.ExpireTimeSpan = TimeSpan.FromMinutes(30);
    options.SlidingExpiration = false;
    options.Cookie.HttpOnly = true;
    options.Cookie.SameSite = SameSiteMode.Lax;
    options.Cookie.Path = "/";
    options.Cookie.Domain = null;
    options.Cookie.SecurePolicy = builder.Environment.IsDevelopment()
        ? CookieSecurePolicy.SameAsRequest
        : CookieSecurePolicy.Always;
    options.Cookie.Name = builder.Environment.IsDevelopment()
        ? ".AspNetCore.Identity.Application"
        : "__Host-Dispatch.Auth";
});

builder.Services.AddAuthorization(options =>
{
    options.FallbackPolicy = new AuthorizationPolicyBuilder()
        .RequireAuthenticatedUser()
        .Build();
    options.AddPolicy(AppPolicies.CanDispatch, policy =>
        policy.RequireRole(AppRoles.Dispatcher, AppRoles.Administrator));
    options.AddPolicy(AppPolicies.AdministratorOnly, policy =>
        policy.RequireRole(AppRoles.Administrator));
});

builder.Services.AddRateLimiter(options =>
{
    options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    options.AddPolicy("login", context => RateLimitPartition.GetFixedWindowLimiter(
        context.Connection.RemoteIpAddress?.ToString() ?? "unknown",
        _ => new FixedWindowRateLimiterOptions
        {
            PermitLimit = 10,
            Window = TimeSpan.FromMinutes(1),
            QueueLimit = 0,
            AutoReplenishment = true
        }));
});

builder.Services.AddScoped<IdentityDatabaseInitializer>();
builder.Services.AddScoped<AuditLogService>();
builder.Services.AddScoped<UserAdministrationService>();
builder.Services.Configure<SecurityStampValidatorOptions>(options =>
    options.ValidationInterval = TimeSpan.FromMinutes(5));
builder.Services.AddHttpClient<AnalyticsApiClient>(client =>
{
    var baseUrl = builder.Configuration["AnalyticsApi:BaseUrl"] ?? "http://127.0.0.1:8000";
    if (!Uri.TryCreate(baseUrl, UriKind.Absolute, out var address) ||
        address.Scheme != Uri.UriSchemeHttp || !address.IsLoopback)
    {
        throw new InvalidOperationException(
            "AnalyticsApi:BaseUrl must use HTTP on a loopback address. Publish the Python API only through a private network boundary.");
    }

    client.BaseAddress = new Uri(address.ToString().TrimEnd('/') + "/");
    client.Timeout = TimeSpan.FromSeconds(builder.Configuration.GetValue("AnalyticsApi:TimeoutSeconds", 30));
    client.DefaultRequestHeaders.Add("X-Analytics-Api-Key", analyticsApiKey);
});

var app = builder.Build();
app.Services.GetRequiredService<DbInitializer>().Initialize();
await using (var scope = app.Services.CreateAsyncScope())
{
    await scope.ServiceProvider.GetRequiredService<IdentityDatabaseInitializer>().InitializeAsync();
}

// Only trust forwarded scheme/client-address headers when the local reverse proxy
// connects over loopback. X-Forwarded-Host is deliberately not enabled.
if (trustLoopbackProxyHeaders)
    app.UseForwardedHeaders();

app.Use(async (context, next) =>
{
    var headers = context.Response.Headers;
    headers.TryAdd("X-Content-Type-Options", "nosniff");
    headers.TryAdd("X-Frame-Options", "DENY");
    headers.TryAdd("Referrer-Policy", "strict-origin-when-cross-origin");
    headers.TryAdd("Permissions-Policy", "camera=(), microphone=(), geolocation=()");
    headers.TryAdd("Cross-Origin-Opener-Policy", "same-origin");
    headers.TryAdd("X-Permitted-Cross-Domain-Policies", "none");
    headers.TryAdd("Content-Security-Policy",
        "default-src 'self'; base-uri 'self'; form-action 'self'; frame-ancestors 'none'; " +
        "object-src 'none'; script-src 'self'; style-src 'self' 'unsafe-inline'; img-src 'self' data:; font-src 'self'; connect-src 'self'");

    if (context.Request.Path.StartsWithSegments("/Admin") || context.Request.Path.StartsWithSegments("/Account"))
        headers["Cache-Control"] = "no-store, no-cache, max-age=0";

    await next();
});

if (!app.Environment.IsDevelopment())
{
    app.UseExceptionHandler("/Home/Error");
    app.UseHsts();
    app.UseHttpsRedirection();
}

app.UseStaticFiles();
app.UseRouting();
app.UseRateLimiter();
app.UseAuthentication();
app.UseMiddleware<AccountSecurityMiddleware>();
app.UseAuthorization();
app.MapGet("/health/live", () => Results.Json(new { status = "ok", service = "ads-web" }))
    .AllowAnonymous();
app.MapControllerRoute("default", "{controller=Home}/{action=Index}/{id?}");
app.Run();

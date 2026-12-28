using System.Security.Claims;
using System.Text;
using System.Text.Encodings.Web;
using System.Threading.RateLimiting;
using Fido2NetLib;
using Journal.Auth;
using Journal.Data;
using Journal.Models;
using Journal.Services;
using Journal.Services.Ai;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.IdentityModel.Tokens;

var builder = WebApplication.CreateBuilder(args);
var config = builder.Configuration;

// ── Secrets: refuse to start with missing or placeholder values ──────────────
var jwtKey = config["Jwt:Key"] ?? "";
if (jwtKey.Contains("change_me", StringComparison.OrdinalIgnoreCase) || Encoding.UTF8.GetByteCount(jwtKey) < 32)
    throw new InvalidOperationException("Jwt:Key (JWT_KEY) is unset, a placeholder, or shorter than 32 bytes. Generate one with: openssl rand -base64 48");
var encryption = new EncryptionService(config);   // validates ENCRYPTION_KEY
builder.Services.AddSingleton(encryption);

// ── Database & identity ──────────────────────────────────────────────────────
builder.Services.AddDbContext<AppDbContext>(o => o.UseNpgsql(config.GetConnectionString("Default")));
builder.Services.AddIdentityCore<ApplicationUser>(o =>
    {
        o.Password.RequiredLength = 12;
        o.Password.RequireDigit = false;
        o.Password.RequireLowercase = false;
        o.Password.RequireUppercase = false;
        o.Password.RequireNonAlphanumeric = false;
        o.Password.RequiredUniqueChars = 5;
        o.Lockout.MaxFailedAccessAttempts = 8;
        o.Lockout.DefaultLockoutTimeSpan = TimeSpan.FromMinutes(15);
        o.Lockout.AllowedForNewUsers = true;
        o.User.RequireUniqueEmail = false;
        o.User.AllowedUserNameCharacters = "abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789._-";
    })
    .AddRoles<IdentityRole>()
    .AddEntityFrameworkStores<AppDbContext>()
    .AddUserStore<ProtectedUserStore>()
    .AddSignInManager()
    .AddDefaultTokenProviders();
// Data protection only guards the short-lived sign-in step cookie. Keys are kept in
// a volume (when set) so a restart doesn't interrupt someone halfway through signing in.
var dataProtection = Microsoft.AspNetCore.DataProtection.DataProtectionBuilderExtensions.SetApplicationName(builder.Services.AddDataProtection(), "Journal");
if (config["DataProtection:KeysPath"] is { Length: > 0 } keysPath)
    Microsoft.AspNetCore.DataProtection.DataProtectionBuilderExtensions.PersistKeysToFileSystem(dataProtection, new DirectoryInfo(keysPath));
// Keys are written encrypted with the master key, never in plain form.
builder.Services.Configure<Microsoft.AspNetCore.DataProtection.KeyManagement.KeyManagementOptions>(o =>
    o.XmlEncryptor = new Journal.Auth.MasterKeyXmlEncryptor(encryption));

// ── JWT (15-minute access tokens; revoked by a security-stamp change) ────────
builder.Services.AddAuthentication(o =>
    {
        o.DefaultAuthenticateScheme = JwtBearerDefaults.AuthenticationScheme;
        o.DefaultChallengeScheme = JwtBearerDefaults.AuthenticationScheme;
        o.DefaultScheme = JwtBearerDefaults.AuthenticationScheme;
    })
    .AddJwtBearer(o =>
    {
        o.MapInboundClaims = true;
        o.TokenValidationParameters = new TokenValidationParameters
        {
            ValidateIssuer = true, ValidIssuer = JwtService.Issuer,
            ValidateAudience = true, ValidAudience = JwtService.Audience,
            ValidateIssuerSigningKey = true, IssuerSigningKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(jwtKey)),
            ValidateLifetime = true, ClockSkew = TimeSpan.FromSeconds(30),
        };
        o.Events = new JwtBearerEvents
        {
            // Password changes, "sign out everywhere" and factor removals change the
            // stamp, so access tokens issued before them stop working at once.
            OnTokenValidated = async ctx =>
            {
                var userId = ctx.Principal?.FindFirstValue(ClaimTypes.NameIdentifier);
                var stamp = ctx.Principal?.FindFirstValue("sst");
                if (userId is null) { ctx.Fail("No user."); return; }
                var cache = ctx.HttpContext.RequestServices.GetRequiredService<IMemoryCache>();
                var current = await cache.GetOrCreateAsync($"sst:{userId}", async e =>
                {
                    e.AbsoluteExpirationRelativeToNow = TimeSpan.FromSeconds(20);
                    var db = ctx.HttpContext.RequestServices.GetRequiredService<AppDbContext>();
                    return await db.Users.Where(u => u.Id == userId).Select(u => u.SecurityStamp).FirstOrDefaultAsync() ?? "\0missing";
                });
                if (current != stamp) ctx.Fail("Session ended.");
            },
        };
    });
builder.Services.AddAuthorization();
builder.Services.AddMemoryCache();

// ── Reverse proxy (nginx) — trust X-Forwarded-* only from private networks ──
builder.Services.Configure<ForwardedHeadersOptions>(o =>
{
    o.ForwardedHeaders = Microsoft.AspNetCore.HttpOverrides.ForwardedHeaders.XForwardedFor | Microsoft.AspNetCore.HttpOverrides.ForwardedHeaders.XForwardedProto;
    o.KnownNetworks.Clear();
    o.KnownProxies.Clear();
    foreach (var (ip, len) in new[] { ("10.0.0.0", 8), ("172.16.0.0", 12), ("192.168.0.0", 16), ("127.0.0.0", 8) })
        o.KnownNetworks.Add(new Microsoft.AspNetCore.HttpOverrides.IPNetwork(System.Net.IPAddress.Parse(ip), len));
});

// ── Rate limits ───────────────────────────────────────────────────────────────
builder.Services.AddRateLimiter(o =>
{
    o.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    o.OnRejected = async (ctx, ct) =>
    {
        ctx.HttpContext.Response.ContentType = "application/json";
        await ctx.HttpContext.Response.WriteAsync("{\"message\":\"Too many requests. Please wait a minute and try again.\"}", ct);
    };
    RateLimitPartition<string> PerIp(HttpContext http, string policy, int perMinute) =>
        RateLimitPartition.GetFixedWindowLimiter($"{policy}:{http.Connection.RemoteIpAddress}",
            _ => new FixedWindowRateLimiterOptions { PermitLimit = perMinute, Window = TimeSpan.FromMinutes(1), QueueLimit = 0 });
    RateLimitPartition<string> PerUser(HttpContext http, string policy, int perMinute) =>
        RateLimitPartition.GetFixedWindowLimiter($"{policy}:{http.User.FindFirstValue(ClaimTypes.NameIdentifier) ?? http.Connection.RemoteIpAddress?.ToString()}",
            _ => new FixedWindowRateLimiterOptions { PermitLimit = perMinute, Window = TimeSpan.FromMinutes(1), QueueLimit = 0 });
    o.AddPolicy("auth", http => PerIp(http, "auth", config.GetValue("RateLimiting:AuthPerMinute", 30)));
    o.AddPolicy("ai", http => PerUser(http, "ai", config.GetValue("RateLimiting:AiPerMinute", 20)));
    o.AddPolicy("export", http => PerUser(http, "export", 10));
    o.AddPolicy("email", http => PerUser(http, "email", config.GetValue("RateLimiting:EmailPerMinute", 10)));
});

// ── Server-side session: only for in-flight sign-in steps (5 minutes) ─────────
builder.Services.AddDistributedMemoryCache();
builder.Services.AddSession(o =>
{
    o.IdleTimeout = TimeSpan.FromMinutes(5);
    o.Cookie.Name = "journal_signin";
    o.Cookie.HttpOnly = true;
    o.Cookie.IsEssential = true;
    o.Cookie.SecurePolicy = CookieSecurePolicy.SameAsRequest;
    o.Cookie.SameSite = SameSiteMode.Strict;
    o.Cookie.Path = "/api";
});

// ── Passkeys: the relying party is worked out per request from APP_ORIGINS ──
builder.Services.AddSingleton<PasskeyRelyingParty>();

// ── Single sign-on (OpenID Connect, e.g. Authelia): off unless OIDC_* are set ──
builder.Services.Configure<OidcOptions>(config.GetSection("Oidc"));
builder.Services.PostConfigure<OidcOptions>(o =>
{
    // Blank settings from docker-compose mean "use the default".
    if (string.IsNullOrWhiteSpace(o.Name)) o.Name = new OidcOptions().Name;
    if (string.IsNullOrWhiteSpace(o.Scopes)) o.Scopes = new OidcOptions().Scopes;
});
builder.Services.AddSingleton<OidcClient>();
builder.Services.AddHttpClient(OidcClient.HttpClientName, c => c.Timeout = TimeSpan.FromSeconds(20));

// ── App services ──────────────────────────────────────────────────────────────
builder.Services.AddHttpContextAccessor();
builder.Services.AddSingleton(UrlEncoder.Default);
builder.Services.AddSingleton<JwtService>();
builder.Services.AddSingleton<BusyTracker>();
builder.Services.AddScoped<AuditService>();
builder.Services.AddScoped<AuthSessions>();
builder.Services.AddScoped<PasskeyService>();
builder.Services.AddScoped<TagService>();
builder.Services.AddScoped<EntryService>();
builder.Services.AddScoped<Trash>();
builder.Services.AddScoped<SectionKeeper>();
builder.Services.AddScoped<DayCombiner>();
builder.Services.AddScoped<PhotoService>();
builder.Services.AddScoped<PrivateJournals>();
builder.Services.AddScoped<PrivateJournalsFilter>();
builder.Services.AddScoped<SearchService>();
builder.Services.AddScoped<ImportService>();

builder.Services.Configure<AiOptions>(config.GetSection("Ai"));
builder.Services.AddHttpClient(AiClient.HttpClientName, (sp, c) =>
    c.Timeout = TimeSpan.FromSeconds(Math.Max(10, config.GetValue("Ai:TimeoutSeconds", 180))));
builder.Services.AddSingleton<AiLog>();
builder.Services.AddSingleton<IAiClient, AiClient>();
builder.Services.AddScoped<AiEntryProcessor>();
builder.Services.AddScoped<AiTagClassifier>();
builder.Services.AddScoped<AiAskService>();
builder.Services.AddSingleton<AiImportJobs>();
builder.Services.AddSingleton<AiAskJobs>();
builder.Services.AddHostedService<AiBackgroundService>();
builder.Services.AddHostedService<MaintenanceService>();
builder.Services.AddSingleton<BackupMonitor>();
builder.Services.AddScoped<ServerSettings>();
builder.Services.AddScoped<VoiceNoteService>();
builder.Services.AddScoped<OfflineDrafts>();
builder.Services.AddSingleton<ITranscriber, Transcriber>();
builder.Services.AddScoped<Journal.Services.Ai.AiPrompts>();
builder.Services.AddHostedService<BackupMonitorService>();
builder.Services.AddSingleton<Journal.Services.Email.IEmailSender, Journal.Services.Email.SmtpEmailSender>();
builder.Services.AddScoped<Journal.Services.Email.Reminders>();
builder.Services.AddHostedService<Journal.Services.Email.ReminderService>();

builder.Services.AddControllers(o => o.Filters.AddService<PrivateJournalsFilter>()).AddJsonOptions(o =>
    o.JsonSerializerOptions.Converters.Add(new System.Text.Json.Serialization.JsonStringEnumConverter()));

var app = builder.Build();

// ── Startup: migrate, rotate keys if asked ────────────────────────────────────
using (var scope = app.Services.CreateScope())
{
    var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
    if (db.Database.IsRelational()) db.Database.Migrate();
    await KeyRotation.RunAsync(db, encryption, app.Logger);
}
await JournalHashtagUpgrade.RunAsync(app.Services, app.Logger);

// ── Admin commands: docker compose exec api dotnet Journal.Api.dll <command> ──
if (args.Length > 0 && await AdminCommands.TryRunAsync(app.Services, args)) return;

app.UseForwardedHeaders();
app.Use(async (ctx, next) =>
{
    var h = ctx.Response.Headers;
    h.XContentTypeOptions = "nosniff";
    h["Referrer-Policy"] = "no-referrer";
    h.XFrameOptions = "DENY";
    if (ctx.Request.Path.StartsWithSegments("/api")) h.CacheControl = "no-store";
    await next();
});
app.UseSession();
app.UseAuthentication();
// After authentication, so per-user limits see who the user is (before it, they fell back to the IP address).
app.UseRateLimiter();
app.UseAuthorization();
app.MapControllers();
app.Run();

public partial class Program { }

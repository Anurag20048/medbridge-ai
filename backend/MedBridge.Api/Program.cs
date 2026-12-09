using System.Net;
using System.Security.Claims;
using System.Threading.RateLimiting;
using MedBridge;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

var builder = WebApplication.CreateBuilder(args);
var database = builder.Configuration.GetConnectionString("Store") ?? "Data Source=medbridge.db;Default Timeout=10";
builder.WebHost.ConfigureKestrel(options => options.Limits.MaxRequestBodySize = 270_000);
switch (builder.Configuration["DatabaseProvider"] ?? "Sqlite")
{
    case "Sqlite":
        builder.Services.AddDbContext<Store>(options => options.UseSqlite(database));
        break;
    case "PostgreSQL":
        var connection = builder.Configuration.GetConnectionString("Store");
        if (string.IsNullOrWhiteSpace(connection))
            throw new InvalidOperationException("Set ConnectionStrings__Store for PostgreSQL.");
        builder.Services.AddDbContext<Store, PostgresStore>(options => options.UseNpgsql(connection));
        break;
    default:
        throw new InvalidOperationException("DatabaseProvider must be Sqlite or PostgreSQL.");
}
builder.Services.AddScoped<PasswordHasher<Account>>();
builder.Services.AddHttpClient("matcher", client =>
{
    client.BaseAddress = new Uri(builder.Configuration["MatcherUrl"] ?? "http://127.0.0.1:8010/");
    client.Timeout = TimeSpan.FromSeconds(3);
}).ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false, UseProxy = false });
var route = builder.Configuration["DeliveryUrl"];
if (!string.IsNullOrWhiteSpace(route))
{
    if (string.IsNullOrWhiteSpace(builder.Configuration["DeliveryOrg"]))
        throw new InvalidOperationException("Set the organization authorized for DeliveryUrl in DeliveryOrg.");
    if (!Uri.TryCreate(route, UriKind.Absolute, out var uri) || !uri.IsLoopback ||
        uri.Scheme is not ("http" or "https") || uri.UserInfo.Length > 0)
        throw new InvalidOperationException("DeliveryUrl must be a trusted loopback HTTP(S) endpoint.");
    builder.Services.AddHttpClient("delivery", client => client.Timeout = TimeSpan.FromSeconds(3))
        .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false, UseProxy = false });
    builder.Services.AddHostedService<DeliveryWorker>();
}
builder.Services.AddHostedService<Pipeline>();
builder.Services.AddHostedService<MllpListener>();
builder.Logging.AddFilter("Microsoft.EntityFrameworkCore.Database.Command", LogLevel.Warning);
builder.Services.AddSignalR();
builder.Services.AddOpenApi();
builder.Services.AddProblemDetails();
builder.Services.AddAuthentication(CookieAuthenticationDefaults.AuthenticationScheme).AddCookie(options =>
{
    options.Cookie.Name = "MedBridge.Session";
    options.Cookie.HttpOnly = true;
    options.Cookie.SameSite = SameSiteMode.Strict;
    options.Cookie.SecurePolicy = CookieSecurePolicy.SameAsRequest;
    options.ExpireTimeSpan = TimeSpan.FromHours(2);
    options.SlidingExpiration = false;
    options.Events.OnRedirectToLogin = context => { context.Response.StatusCode = 401; return Task.CompletedTask; };
    options.Events.OnRedirectToAccessDenied = context => { context.Response.StatusCode = 403; return Task.CompletedTask; };
    options.Events.OnValidatePrincipal = async context =>
    {
        var id = context.Principal?.FindFirstValue(ClaimTypes.NameIdentifier);
        var account = await context.HttpContext.RequestServices.GetRequiredService<Store>().Accounts.FindAsync(id);
        if (account is null || !account.Active || context.Principal?.FindFirstValue("rev") != account.Revision.ToString())
            context.RejectPrincipal();
    };
});
builder.Services.AddAuthorization();
builder.Services.AddRateLimiter(options =>
{
    options.RejectionStatusCode = 429;
    options.AddPolicy("login", context => RateLimitPartition.GetFixedWindowLimiter(
        context.Connection.RemoteIpAddress ?? IPAddress.Loopback,
        _ => new FixedWindowRateLimiterOptions { PermitLimit = 15, Window = TimeSpan.FromMinutes(1) }));
});

Telemetry.Register(builder);
var app = builder.Build();
using (var scope = app.Services.CreateScope())
{
    var db = scope.ServiceProvider.GetRequiredService<Store>();
    await db.Database.MigrateAsync();
    if (db.Database.IsSqlite()) await db.Database.ExecuteSqlRawAsync("PRAGMA journal_mode=WAL;");
    await using var bootstrap = await db.BeginWriteAsync();
    var password = builder.Configuration["MEDBRIDGE_ADMIN_PASSWORD"];
    var tenantSetup = args.Contains("--add-tenant");
    var firstAccount = !await db.Accounts.AnyAsync();
    if (tenantSetup || firstAccount)
    {
        var name = tenantSetup ? builder.Configuration["MEDBRIDGE_ADMIN_NAME"] : "admin";
        var org = tenantSetup ? builder.Configuration["MEDBRIDGE_ORG"] : "synthetic-demo";
        if (password is not { Length: >= 14 and <= 128 } || !ValidIdentifier(name) || !ValidIdentifier(org))
            throw new InvalidOperationException("Set a 14–128 character MEDBRIDGE_ADMIN_PASSWORD and valid tenant identifiers for initialization.");
        if (await db.Accounts.AnyAsync(x => x.Name == name || x.Org == org))
            throw new InvalidOperationException("Username or organization is already registered.");
        var account = new Account { Name = name!, Org = org!, Role = "Administrator" };
        account.Password = scope.ServiceProvider.GetRequiredService<PasswordHasher<Account>>().HashPassword(account, password);
        db.Accounts.Add(account);
        await db.Log(account.Org, "bootstrap", "Account created", account.Id);
        await db.SaveChangesAsync();
    }
    await bootstrap.CommitAsync();
}
if (args.Contains("--initialize") || args.Contains("--add-tenant")) return;
app.UseExceptionHandler();
app.Use(async (context, next) =>
{
    context.Response.Headers["X-Content-Type-Options"] = "nosniff";
    context.Response.Headers["X-Frame-Options"] = "DENY";
    context.Response.Headers["Referrer-Policy"] = "no-referrer";
    context.Response.Headers["Cache-Control"] = "no-store";
    context.Response.Headers["X-Correlation-ID"] = context.TraceIdentifier;
    if (context.Request.Path.StartsWithSegments("/api") &&
        !HttpMethods.IsGet(context.Request.Method) && !HttpMethods.IsHead(context.Request.Method) &&
        context.Request.Headers["X-MedBridge"] != "1")
    {
        context.Response.StatusCode = 403;
        return;
    }
    await next();
});
app.UseRateLimiter();
app.UseAuthentication();
app.UseAuthorization();
app.MapGet("/health/live", () => Results.Ok(new { status = "up" }));
app.MapGet("/health/ready", async (Store db) => await db.Database.CanConnectAsync()
    ? Results.Ok(new { database = "up" }) : Results.StatusCode(503));
app.MapOpenApi().RequireAuthorization();
app.MapHub<Updates>("/updates", options => options.CloseOnAuthenticationExpiration = true).RequireAuthorization();
app.MapMedBridge();
await app.RunAsync();

static bool ValidIdentifier(string? value) => value is { Length: >= 3 and <= 50 } &&
    value.All(character => char.IsAsciiLetterLower(character) || char.IsAsciiDigit(character) || character is '-');

public partial class Program;

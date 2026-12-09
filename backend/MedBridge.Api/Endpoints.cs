using System.Globalization;
using System.Security.Claims;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace MedBridge;

public static partial class Endpoints
{
    private const string Admin = "Administrator";
    private const string Engineer = "Engineer";
    private const string Analyst = "Analyst";
    private const string Operations = "Operations";
    private static readonly string[] Roles = [Admin, Engineer, Analyst, Operations];
    private static readonly PasswordHasher<Account> DummyHasher = new();
    private static readonly Account Dummy = new();
    private static readonly string DummyHash = DummyHasher.HashPassword(Dummy, Guid.NewGuid().ToString());
    private static long Now => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
    private static string Org(ClaimsPrincipal user) => user.FindFirstValue("org")!;
    private static string Actor(ClaimsPrincipal user) => user.FindFirstValue(ClaimTypes.NameIdentifier)!;
    private static IResult Invalid(string message) => Results.Problem(message, statusCode: 400);

    public static void MapMedBridge(this WebApplication app)
    {
        var api = app.MapGroup("/api/v1");
        var secure = api.MapGroup("").RequireAuthorization();
        var admin = secure.MapGroup("").RequireAuthorization(policy => policy.RequireRole(Admin));
        var integration = secure.MapGroup("").RequireAuthorization(policy => policy.RequireRole(Admin, Engineer));
        var analyst = secure.MapGroup("").RequireAuthorization(policy => policy.RequireRole(Admin, Analyst));
        var operations = secure.MapGroup("").RequireAuthorization(policy => policy.RequireRole(Admin, Operations));

        api.MapPost("/auth/login", Login).RequireRateLimiting("login");
        secure.MapGet("/auth/me", (ClaimsPrincipal user) => new
            { name = user.Identity!.Name, role = user.FindFirstValue(ClaimTypes.Role), organization = Org(user) });
        secure.MapPost("/auth/logout", async (HttpContext http, Store db) =>
        {
            await using var transaction = await db.Database.BeginTransactionAsync();
            var account = await db.Accounts.FindAsync(Actor(http.User));
            if (account is not null) account.Revision++;
            await db.Log(Org(http.User), Actor(http.User), "Logout and session revocation", Actor(http.User));
            await db.SaveChangesAsync();
            await transaction.CommitAsync();
            await http.SignOutAsync();
            return Results.NoContent();
        });
        admin.MapGet("/users", (Store db, ClaimsPrincipal user) => db.Accounts.Where(x => x.Org == Org(user))
            .OrderBy(x => x.Name).Take(100).Select(x => new { x.Id, x.Name, x.Role, x.Active }).ToListAsync());
        admin.MapPost("/users", CreateUser);
        admin.MapPost("/users/{id}/active", SetActive);
        admin.MapGet("/audit", (Store db, ClaimsPrincipal user) => db.Audits.Where(x => x.Org == Org(user))
            .OrderByDescending(x => x.Id).Take(100).ToListAsync());
        admin.MapGet("/audit/integrity", VerifyAudit);

        integration.MapGet("/integrations", (Store db, ClaimsPrincipal user) => db.Connections.Where(x => x.Org == Org(user))
            .OrderBy(x => x.Name).Take(100).ToListAsync());
        integration.MapPost("/integrations", CreateConnection);
        integration.MapPost("/hl7", Ingest);
        integration.MapGet("/messages", ListMessages);
        integration.MapGet("/messages/{id}", MessageDetail);
        integration.MapPost("/messages/{id}/replay", Replay);
        integration.MapPost("/messages/{id}/retry-delivery", RetryDelivery);
        integration.MapGet("/fhir", (Store db, ClaimsPrincipal user, string? type) =>
            db.Resources.Where(x => x.Org == Org(user) && !x.Deleted && (type == null || x.Type == type)).OrderBy(x => x.Id).Take(100)
                .Select(x => new { x.Id, x.Type }).ToListAsync());
        FhirApi.Map(integration);

        analyst.MapGet("/quality/patients", Quality.PatientChecks);
        analyst.MapGet("/mpi", (Store db, ClaimsPrincipal user, string? search) => db.Identities
            .Where(x => x.Org == Org(user) && (search == null || x.Given.Contains(search) || x.Family.Contains(search)
                || x.External.Contains(search))).OrderBy(x => x.Family).Take(100).ToListAsync());
        analyst.MapGet("/reconciliation", async (Store db, ClaimsPrincipal user) =>
        {
            var org = Org(user);
            var rows = await (from review in db.Reviews
                join left in db.Identities on review.Left equals left.Id
                join right in db.Identities on review.Right equals right.Id
                where review.Org == org && left.Org == org && right.Org == org
                orderby review.Score descending
                select new { review.Id, review.Score, review.Evidence, review.State, left, right }).Take(100).ToListAsync();
            return rows;
        });
        analyst.MapPost("/reconciliation/{id}/{decision}", Decide);
        operations.MapGet("/reports/operations", Analytics);
        operations.MapGet("/reports/operations.csv", Export);
    }

    private static async Task<IResult> Login(HttpContext http, Store db, PasswordHasher<Account> hasher, LoginInput input)
    {
        var name = input.Name?.Trim().ToLowerInvariant() ?? "";
        if (name.Length is < 1 or > 50 || input.Password is not { Length: >= 1 and <= 128 }) return Invalid("Enter a username and password.");
        await using var transaction = await db.Database.BeginTransactionAsync();
        var account = await db.Accounts.SingleOrDefaultAsync(x => x.Name == name);
        var verification = hasher.VerifyHashedPassword(account ?? Dummy, account?.Password ?? DummyHash, input.Password);
        if (account is null || !account.Active || account.LockedUntil > Now || verification == PasswordVerificationResult.Failed)
        {
            if (account is not null)
            {
                if (account.Active && account.LockedUntil <= Now && ++account.Failures >= 5)
                {
                    account.LockedUntil = Now + 300_000;
                    account.Failures = 0;
                }
                await db.Log(account.Org, account.Id, "Login rejected", account.Id);
                await db.SaveChangesAsync();
                await transaction.CommitAsync();
            }
            return Results.Unauthorized();
        }
        account.Failures = 0;
        account.LockedUntil = 0;
        if (verification == PasswordVerificationResult.SuccessRehashNeeded) account.Password = hasher.HashPassword(account, input.Password);
        await db.Log(account.Org, account.Id, "Login", account.Id);
        await db.SaveChangesAsync();
        await transaction.CommitAsync();
        var claims = new ClaimsIdentity([new(ClaimTypes.NameIdentifier, account.Id), new(ClaimTypes.Name, account.Name),
            new(ClaimTypes.Role, account.Role), new("org", account.Org), new("rev", account.Revision.ToString())], "Cookies");
        await http.SignInAsync(new ClaimsPrincipal(claims));
        return Results.Ok(new { account.Name, account.Role, organization = account.Org });
    }

    private static async Task<IResult> CreateUser(Store db, ClaimsPrincipal user, PasswordHasher<Account> hasher, UserInput input)
    {
        var name = input.Name?.Trim().ToLowerInvariant() ?? "";
        if (!Identifier().IsMatch(name) || input.Password is not { Length: >= 14 and <= 128 } || !Roles.Contains(input.Role))
            return Invalid("Use a 3–50 character username, a 14–128 character password, and a supported role.");
        await using var transaction = await db.Database.BeginTransactionAsync();
        if (await db.Accounts.AnyAsync(x => x.Name == name)) return Results.Conflict();
        var account = new Account { Name = name, Org = Org(user), Role = input.Role! };
        account.Password = hasher.HashPassword(account, input.Password);
        db.Accounts.Add(account);
        await db.Log(account.Org, Actor(user), "Account created", account.Id);
        await db.SaveChangesAsync();
        await transaction.CommitAsync();
        return Results.Created($"/api/v1/users", new { account.Id, account.Name, account.Role, account.Active });
    }

    private static async Task<IResult> SetActive(Store db, ClaimsPrincipal user, string id, ActiveInput input)
    {
        await using var transaction = await db.Database.BeginTransactionAsync();
        var account = await db.Accounts.SingleOrDefaultAsync(x => x.Org == Org(user) && x.Id == id);
        if (account is null) return await DenyLookup(db, user, id, transaction);
        if (account.Id == Actor(user)) return Invalid("You cannot change your own account status.");
        account.Active = input.Active;
        account.Revision++;
        await db.Log(account.Org, Actor(user), input.Active ? "Account activated" : "Account deactivated", id);
        await db.SaveChangesAsync();
        await transaction.CommitAsync();
        return Results.NoContent();
    }

    private static async Task<IResult> VerifyAudit(Store db, ClaimsPrincipal user)
    {
        var chain = await db.Audits.Where(x => x.Org == Org(user)).OrderBy(x => x.Id).ToListAsync();
        var previous = "";
        foreach (var entry in chain)
        {
            if (entry.Previous != previous || entry.Hash != entry.CalculateHash())
                return Results.Ok(new { valid = false, firstInvalid = entry.Id });
            previous = entry.Hash;
        }
        return Results.Ok(new { valid = true, events = chain.Count, head = previous });
    }

    private static async Task<IResult> CreateConnection(Store db, ClaimsPrincipal user, ConnectionInput input)
    {
        var name = input.Name?.Trim() ?? "";
        if (!Identifier().IsMatch(name) || input.Kind is not ("EHR" or "Laboratory" or "Billing" or "Appointment"))
            return Invalid("Provide a source identifier and a valid system type.");
        await using var transaction = await db.Database.BeginTransactionAsync();
        if (await db.Connections.AnyAsync(x => x.Org == Org(user) && x.Name == name)) return Results.Conflict();
        var source = new Connection { Org = Org(user), Name = name, Kind = input.Kind };
        db.Connections.Add(source);
        await db.Log(source.Org, Actor(user), "Source registered", source.Id);
        await db.SaveChangesAsync();
        await transaction.CommitAsync();
        return Results.Created("/api/v1/integrations", source);
    }

    private static async Task<IResult> Ingest(Store db, ClaimsPrincipal user, IngestInput input)
    {
        return await Accept(db, Org(user), Actor(user), input);
    }

    internal static async Task<IResult> Accept(Store db, string org, string actor, IngestInput input)
    {
        if (input.Raw is not { Length: >= 1 and <= 64_000 } || string.IsNullOrWhiteSpace(input.Source))
            return Invalid("Choose a source and supply an HL7 message of up to 64,000 characters.");
        await using var transaction = await db.Database.BeginTransactionAsync();
        if (!await db.Connections.AnyAsync(x => x.Org == org && x.Id == input.Source))
        {
            await db.Log(org, actor, "Source lookup denied or missing", Audit.HashText(input.Source));
            await db.SaveChangesAsync();
            await transaction.CommitAsync();
            return Results.NotFound();
        }
        var message = new Message { Org = org, Source = input.Source, Raw = input.Raw, Checksum = Audit.HashText(input.Raw),
            Received = Now, Due = Now };
        var ack = "AA";
        try
        {
            var parsed = new Hl7(input.Raw);
            parsed.Validate();
            message.Control = parsed.Control;
            message.Type = parsed.Type;
        }
        catch (FormatException error)
        {
            message.Control = "invalid-" + message.Checksum;
            message.Type = "Invalid";
            message.State = "Dead-lettered";
            message.Error = error.Message;
            message.Completed = Now;
            ack = "AE";
        }
        var previous = await db.Messages.SingleOrDefaultAsync(x => x.Org == org && x.Source == input.Source &&
            x.Control == message.Control);
        if (previous is not null)
        {
            if (previous.Checksum != message.Checksum)
                return Results.Conflict(new { ack = Hl7.Ack(message.Control, "AR"), error = "Control ID already used for different content." });
            return Results.Json(new { previous.Id, previous.State, duplicate = true, ack = Hl7.Ack(ack == "AA" ? message.Control : "", ack) },
                statusCode: ack == "AA" ? 200 : 422);
        }
        db.Messages.Add(message);
        db.Attempts.Add(new Attempt { MessageId = message.Id, State = message.State, Error = message.Error, At = Now });
        await db.Log(org, actor, "Message " + message.State, message.Id);
        await db.SaveChangesAsync();
        await transaction.CommitAsync();
        return Results.Json(new { message.Id, message.State, message.Error, ack = Hl7.Ack(ack == "AA" ? message.Control : "", ack) },
            statusCode: ack == "AA" ? 202 : 422);
    }

    private static async Task<IResult> ListMessages(Store db, ClaimsPrincipal user, string? state, string? search, int? page)
    {
        var query = db.Messages.Where(x => x.Org == Org(user) && (state == null || x.State == state) &&
            (search == null || x.Control.Contains(search) || x.Type.Contains(search)));
        return Results.Ok(new { total = await query.CountAsync(), rows = await query.OrderByDescending(x => x.Received)
            .Skip(Math.Clamp(page ?? 0, 0, 10_000) * 30).Take(30)
            .Select(x => new { x.Id, x.Control, x.Type, x.State, x.Tries, x.Replays, x.Received, x.Completed }).ToListAsync() });
    }

    private static async Task<IResult> MessageDetail(Store db, ClaimsPrincipal user, string id)
    {
        await using var transaction = await db.Database.BeginTransactionAsync();
        var message = await db.Messages.SingleOrDefaultAsync(x => x.Org == Org(user) && x.Id == id);
        if (message is null) return await DenyLookup(db, user, id, transaction);
        var attempts = await db.Attempts.Where(x => x.MessageId == id).OrderBy(x => x.Id).ToListAsync();
        await db.Log(Org(user), Actor(user), "Message viewed", id);
        await db.SaveChangesAsync();
        await transaction.CommitAsync();
        var delivery = await db.Deliveries.Where(x => x.MessageId == id && x.Org == Org(user))
            .Select(x => new { x.State, x.Tries, x.Error }).SingleOrDefaultAsync();
        return Results.Ok(new { message, attempts, delivery });
    }

    private static async Task<IResult> Replay(Store db, ClaimsPrincipal user, string id)
    {
        await using var transaction = await db.Database.BeginTransactionAsync();
        var message = await db.Messages.SingleOrDefaultAsync(x => x.Org == Org(user) && x.Id == id);
        if (message is null) return await DenyLookup(db, user, id, transaction);
        if (message.Type == "Invalid" || message.State is not ("Transformed" or "Dead-lettered"))
            return Results.Conflict(new { error = "Only terminal, structurally valid messages can be replayed." });
        message.State = "Queued";
        message.Due = Now;
        message.Completed = null;
        message.Tries = 0;
        message.Replays++;
        message.Error = "";
        db.Attempts.Add(new Attempt { MessageId = id, State = "Replayed", At = Now });
        await db.Log(Org(user), Actor(user), "Message replayed", id);
        await db.SaveChangesAsync();
        await transaction.CommitAsync();
        return Results.Accepted();
    }

    private static async Task<IResult> RetryDelivery(Store db, ClaimsPrincipal user, string id)
    {
        await using var transaction = await db.Database.BeginTransactionAsync();
        var job = await db.Deliveries.SingleOrDefaultAsync(x => x.Org == Org(user) && x.MessageId == id);
        if (job is null) return await DenyLookup(db, user, id, transaction);
        if (job.State != "Failed") return Results.Conflict(new { error = "Only failed deliveries can be retried." });
        job.State = "Pending";
        job.Tries = 0;
        job.Due = Now;
        job.Error = "";
        await db.Log(Org(user), Actor(user), "Delivery retried", id);
        await db.SaveChangesAsync();
        await transaction.CommitAsync();
        return Results.Accepted();
    }

    private static async Task<IResult> Decide(Store db, ClaimsPrincipal user, string id, string decision)
    {
        await using var transaction = await db.Database.BeginTransactionAsync();
        var org = Org(user);
        var review = await db.Reviews.SingleOrDefaultAsync(x => x.Org == org && x.Id == id);
        if (review is null) return await DenyLookup(db, user, id, transaction);
        var left = await db.Identities.SingleAsync(x => x.Org == org && x.Id == review.Left);
        var right = await db.Identities.SingleAsync(x => x.Org == org && x.Id == review.Right);
        switch (decision, review.State)
        {
            case ("approve", "Pending"):
                if (left.LinkedTo != null || right.LinkedTo != null ||
                    await db.Identities.AnyAsync(x => x.Org == org && x.LinkedTo == right.Id))
                    return Results.Conflict(new { error = "Resolve the existing identity links first." });
                right.LinkedTo = left.Id;
                review.State = "Approved";
                break;
            case ("reject", "Pending"): review.State = "Rejected"; break;
            case ("unmerge", "Approved"):
                right.LinkedTo = null;
                review.State = "Reversed";
                break;
            default: return Results.Conflict(new { error = "This decision is unavailable for the current state." });
        }
        await db.Log(org, Actor(user), "Identity review " + review.State, id);
        await db.SaveChangesAsync();
        await transaction.CommitAsync();
        return Results.NoContent();
    }

    private static IQueryable<Message> FilterReport(Store db, ClaimsPrincipal user, long? since, long? until) =>
        db.Messages.Where(x => x.Org == Org(user) && (since == null || x.Received >= since) && (until == null || x.Received < until));

    private static async Task<IResult> Analytics(Store db, ClaimsPrincipal user, long? since, long? until)
    {
        var rows = await FilterReport(db, user, since, until).Select(x => new { x.Received, x.Completed, x.State }).ToListAsync();
        var latency = rows.Where(x => x.State == "Transformed" && x.Completed.HasValue)
            .Select(x => x.Completed!.Value - x.Received).Order().ToArray();
        long? Percentile(double p) => latency.Length == 0 ? null : latency[(int)Math.Ceiling(p * latency.Length) - 1];
        var cases = await db.Reviews.CountAsync(x => x.Org == Org(user) && x.State == "Pending");
        var deliveries = await (from delivery in db.Deliveries
            join message in FilterReport(db, user, since, until) on delivery.MessageId equals message.Id
            group delivery by delivery.State into states
            select new { state = states.Key, count = states.Count() }).ToListAsync();
        return Results.Ok(new { total = rows.Count, deliveries, transformed = latency.Length,
            failed = rows.Count(x => x.State == "Dead-lettered"), pending = rows.Count(x => x.State is "Queued" or "Retry scheduled"),
            p50 = Percentile(.50), p95 = Percentile(.95), p99 = Percentile(.99), pendingReviews = cases,
            trend = rows.GroupBy(x => DateTimeOffset.FromUnixTimeMilliseconds(x.Received).UtcDateTime.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture))
                .OrderBy(x => x.Key).Select(x => new { day = x.Key, count = x.Count() }) });
    }

    private static async Task<IResult> Export(Store db, ClaimsPrincipal user, long? since, long? until)
    {
        var rows = await FilterReport(db, user, since, until).OrderBy(x => x.Received).Take(100_000)
            .Select(x => new { x.Id, x.Type, x.State, x.Received, x.Completed }).ToListAsync();
        var csv = new StringBuilder("id,type,state,received_utc_ms,completed_utc_ms\r\n");
        foreach (var row in rows) csv.AppendLine(FormattableString.Invariant($"{row.Id},{row.Type},{row.State},{row.Received},{row.Completed}"));
        await using var transaction = await db.Database.BeginTransactionAsync();
        await db.Log(Org(user), Actor(user), "Operations CSV exported", rows.Count.ToString());
        await db.SaveChangesAsync();
        await transaction.CommitAsync();
        return Results.File(Encoding.UTF8.GetBytes(csv.ToString()), "text/csv", "medbridge-operations.csv");
    }

    private static async Task<IResult> DenyLookup(Store db, ClaimsPrincipal user, string target,
        Microsoft.EntityFrameworkCore.Storage.IDbContextTransaction transaction)
    {
        await db.Log(Org(user), Actor(user), "Scoped resource lookup denied or missing", Audit.HashText(target));
        await db.SaveChangesAsync();
        await transaction.CommitAsync();
        return Results.NotFound();
    }

    [GeneratedRegex("^[a-zA-Z0-9][a-zA-Z0-9._-]{2,49}$")]
    private static partial Regex Identifier();

    public sealed record LoginInput(string? Name, string? Password);
    public sealed record UserInput(string? Name, string? Password, string? Role);
    public sealed record ActiveInput(bool Active);
    public sealed record ConnectionInput(string? Name, string? Kind);
    public sealed record IngestInput(string? Source, string? Raw);
}

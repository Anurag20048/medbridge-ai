using System.Security.Claims;
using System.Text.Json;
using System.Text.Json.Nodes;
using Hl7.Fhir.Serialization;
using Microsoft.EntityFrameworkCore;

namespace MedBridge;

public static class FhirApi
{
    private static readonly string[] Types = ["Patient", "Practitioner", "PractitionerRole", "Organization", "Location",
        "Encounter", "Appointment", "ServiceRequest", "Observation", "DiagnosticReport", "Specimen", "Condition",
        "AllergyIntolerance", "Coverage", "Claim", "ClaimResponse", "Provenance", "AuditEvent"];
    private static readonly HashSet<string> GeneratedTypes =
        ["Patient", "Encounter", "Appointment", "ServiceRequest", "Observation", "DiagnosticReport", "Condition", "AllergyIntolerance"];

    public static void Map(RouteGroupBuilder api)
    {
        api.MapGet("/fhir/metadata", () => Fhir(new
        {
            resourceType = "CapabilityStatement", status = "active", date = "2026-12-09", kind = "instance",
            fhirVersion = "4.0.1", format = new[] { "json" },
            implementation = new { description = "MedBridge AI local FHIR endpoint" },
            rest = new[] { new { mode = "server", resource = Types.Select(type => new { type,
                interaction = new[] { "read", "vread", "history-instance", "search-type", "create", "update", "delete" }
                    .Select(code => new { code }),
                searchParam = new[] { new { name = "identifier", type = "token" },
                    new { name = "status", type = "token" }, new { name = "_id", type = "token" } } }) } }
        }));
        api.MapGet("/fhir/{type}", Search);
        api.MapGet("/fhir/{type}/{id}", Read);
        api.MapGet("/fhir/{type}/{id}/_history", History);
        api.MapGet("/fhir/{type}/{id}/_history/{version:int}", Version);
        api.MapPost("/fhir/{type}", (Store db, ClaimsPrincipal user, HttpContext http, string type, JsonElement body) =>
            Write(db, user, http, type, null, body));
        api.MapPut("/fhir/{type}/{id}", (Store db, ClaimsPrincipal user, HttpContext http, string type, string id, JsonElement body) =>
            Write(db, user, http, type, id, body));
        api.MapDelete("/fhir/{type}/{id}", Delete);
    }

    public static void Revise(Store db, Resource resource, JsonObject body, int status)
    {
        resource.Version++;
        var meta = body["meta"] as JsonObject ?? new JsonObject();
        meta["versionId"] = resource.Version.ToString();
        meta["lastUpdated"] = DateTimeOffset.UtcNow.ToString("O");
        if (body["meta"] is not JsonObject) body["meta"] = meta;
        resource.Json = body.ToJsonString();
        db.ResourceRevisions.Add(new ResourceRevision { ResourceId = resource.Id, Version = resource.Version,
            Json = resource.Json, Status = status });
    }

    private static async Task<IResult> Read(Store db, ClaimsPrincipal user, HttpContext context, string type, string id)
    {
        var resource = await db.Resources.SingleOrDefaultAsync(x => x.Id == id && x.Org == Org(user) && x.Type == type);
        if (resource is null) return Error(404, "not-found", "Resource unavailable.");
        if (resource.Deleted) return Error(410, "deleted", "The resource was logically deleted.");
        await LogRead(db, user, "FHIR read", id);
        context.Response.Headers.ETag = Tag(resource.Version);
        return Results.Text(resource.Json, "application/fhir+json");
    }

    private static async Task<IResult> Search(Store db, ClaimsPrincipal user, string type, string? identifier,
        string? status, string? _id, int? _count, int? _page)
    {
        if (!Types.Contains(type)) return Error(404, "not-supported", "Unsupported resource type.");
        var baseQuery = db.Resources.Where(x => x.Org == Org(user) && x.Type == type && !x.Deleted && (_id == null || x.Id == _id));
        var query = baseQuery.OrderBy(x => x.Id).Select(x => x.Json);
        var matches = new List<JsonElement>();
        var count = Math.Clamp(_count ?? 30, 1, 100);
        var skip = Math.Clamp(_page ?? 0, 0, 1_000) * count;
        var total = 0;
        await foreach (var json in query.AsAsyncEnumerable())
        {
            var item = JsonSerializer.Deserialize<JsonElement>(json);
            if (status is not null && (!item.TryGetProperty("status", out var present) || present.GetString() != status)) continue;
            if (identifier is not null && !HasIdentifier(item, identifier)) continue;
            if (total++ >= skip && matches.Count < count) matches.Add(item);
        }
        await LogRead(db, user, "FHIR search", type);
        return Fhir(new { resourceType = "Bundle", type = "searchset", total,
            entry = matches.Select(resource => new { resource, search = new { mode = "match" } }) });
    }

    private static bool HasIdentifier(JsonElement item, string token)
    {
        if (!item.TryGetProperty("identifier", out var identifiers) || identifiers.ValueKind != JsonValueKind.Array) return false;
        var parts = token.Split('|', 2);
        foreach (var identifier in identifiers.EnumerateArray())
            if (identifier.TryGetProperty("value", out var value) && value.GetString() == parts[^1] &&
                (parts.Length == 1 || parts[0].Length == 0 || identifier.TryGetProperty("system", out var system) && system.GetString() == parts[0]))
                return true;
        return false;
    }

    private static async Task<IResult> History(Store db, ClaimsPrincipal user, string type, string id)
    {
        if (!await db.Resources.AnyAsync(x => x.Org == Org(user) && x.Type == type && x.Id == id))
            return Error(404, "not-found", "Resource unavailable.");
        var revisions = await db.ResourceRevisions.Where(x => x.ResourceId == id).OrderByDescending(x => x.Version).Take(100).ToListAsync();
        await LogRead(db, user, "FHIR history read", id);
        return Fhir(new { resourceType = "Bundle", type = "history", entry = revisions.Select(row =>
            new { resource = JsonSerializer.Deserialize<JsonElement>(row.Json), response = new { status = row.Status.ToString(), etag = Tag(row.Version) } }) });
    }

    private static async Task<IResult> Version(Store db, ClaimsPrincipal user, string type, string id, int version)
    {
        if (!await db.Resources.AnyAsync(x => x.Org == Org(user) && x.Type == type && x.Id == id))
            return Error(404, "not-found", "Resource unavailable.");
        var revision = await db.ResourceRevisions.FindAsync(id, version);
        if (revision is null) return Error(404, "not-found", "Resource version unavailable.");
        await LogRead(db, user, "FHIR version read", id);
        return revision.Status == 410 ? Error(410, "deleted", "This version records a deletion.")
            : Results.Text(revision.Json, "application/fhir+json");
    }

    private static async Task<IResult> Write(Store db, ClaimsPrincipal user, HttpContext http, string type, string? id, JsonElement body)
    {
        if (!Types.Contains(type)) return Error(404, "not-supported", "Unsupported resource type.");
        try
        {
            var parsed = FhirJsonDeserializer.DEFAULT.DeserializeResource(body.GetRawText());
            if (parsed.TypeName != type || id is not null && parsed.Id != id)
                return Error(400, "invalid", "Resource type and update ID must match the request URL.");
        }
        catch (Exception error) when (error is DeserializationFailedException or JsonException or ArgumentException)
        {
            return Error(400, "invalid", "The request did not pass FHIR R4 SDK parsing and model validation.");
        }
        var json = JsonNode.Parse(body.GetRawText())!.AsObject();
        await using var transaction = await db.Database.BeginTransactionAsync();
        var org = Org(user);
        var resource = id is null ? null : await db.Resources.SingleOrDefaultAsync(x => x.Id == id && x.Org == org && x.Type == type);
        if (id is not null && resource is null) return Error(404, "not-found", "Resource unavailable.");
        if (resource is { Deleted: true }) return Error(410, "deleted", "This resource was logically deleted.");
        if (resource is not null && !Matches(http, resource))
            return Error(412, "conflict", "Supply the current version in If-Match.");
        if (resource is not null && IsGenerated(resource))
            return Error(409, "conflict", "Modify this message-generated resource through its source workflow.");
        foreach (var reference in References(json))
        {
            var parts = reference.Split('/');
            if (parts.Length != 2 || !await db.Resources.AnyAsync(x =>
                x.Org == org && x.Type == parts[0] && x.Id == parts[1] && !x.Deleted))
                return Error(400, "not-found", "Every reference must resolve to an active resource in this organization.");
        }
        if (resource is null)
        {
            resource = new Resource { Org = org, Type = type, Id = Guid.NewGuid().ToString("N") };
            db.Resources.Add(resource);
        }
        json["id"] = resource.Id;
        var status = id is null ? 201 : 200;
        Revise(db, resource, json, status);
        await db.Log(org, Actor(user), id is null ? "FHIR created" : "FHIR updated", resource.Id);
        await db.SaveChangesAsync();
        await transaction.CommitAsync();
        http.Response.Headers.ETag = Tag(resource.Version);
        http.Response.Headers.Location = $"/api/v1/fhir/{type}/{resource.Id}/_history/{resource.Version}";
        return Results.Text(resource.Json, "application/fhir+json", statusCode: status);
    }

    private static async Task<IResult> Delete(Store db, ClaimsPrincipal user, HttpContext http, string type, string id)
    {
        await using var transaction = await db.Database.BeginTransactionAsync();
        var resource = await db.Resources.SingleOrDefaultAsync(x => x.Id == id && x.Org == Org(user) && x.Type == type);
        if (resource is null) return Error(404, "not-found", "Resource unavailable.");
        if (resource.Deleted) return Results.NoContent();
        if (!Matches(http, resource)) return Error(412, "conflict", "Supply the current version in If-Match.");
        if (IsGenerated(resource)) return Error(409, "conflict", "Modify this message-generated resource through its source workflow.");
        var bodies = await db.Resources.Where(x => x.Org == Org(user) && !x.Deleted && x.Id != id)
            .Select(x => x.Json).ToListAsync();
        if (bodies.Any(body => References(JsonNode.Parse(body)).Contains($"{type}/{id}")))
            return Error(409, "conflict", "Another active resource references this record.");
        resource.Deleted = true;
        Revise(db, resource, JsonNode.Parse(resource.Json)!.AsObject(), 410);
        await db.Log(Org(user), Actor(user), "FHIR deleted", id);
        await db.SaveChangesAsync();
        await transaction.CommitAsync();
        return Results.NoContent();
    }

    private static IEnumerable<string> References(JsonNode? json)
    {
        if (json is JsonObject obj)
        {
            foreach (var entry in obj)
            {
                if (entry.Key == "reference" && entry.Value is JsonValue value && value.TryGetValue<string>(out var text))
                    yield return text;
                else foreach (var child in References(entry.Value)) yield return child;
            }
        }
        else if (json is JsonArray array)
            foreach (var element in array)
                foreach (var child in References(element)) yield return child;
    }

    private static bool IsGenerated(Resource resource)
    {
        if (!GeneratedTypes.Contains(resource.Type)) return false;
        var source = JsonNode.Parse(resource.Json)?["meta"]?["source"]?.GetValue<string>();
        return source?.StartsWith("urn:uuid:", StringComparison.Ordinal) == true;
    }
    private static bool Matches(HttpContext http, Resource resource) => http.Request.Headers.IfMatch == Tag(resource.Version);
    private static string Tag(int version) => $"W/\"{version}\"";
    private static string Org(ClaimsPrincipal user) => user.FindFirstValue("org")!;
    private static string Actor(ClaimsPrincipal user) => user.FindFirstValue(ClaimTypes.NameIdentifier)!;
    private static IResult Fhir(object value, int status = 200) => Results.Json(value, contentType: "application/fhir+json", statusCode: status);
    private static IResult Error(int status, string code, string diagnostics) => Fhir(new { resourceType = "OperationOutcome",
        issue = new[] { new { severity = "error", code, diagnostics } } }, status);
    private static async Task LogRead(Store db, ClaimsPrincipal user, string action, string id)
    {
        await using var transaction = await db.Database.BeginTransactionAsync();
        await db.Log(Org(user), Actor(user), action, id);
        await db.SaveChangesAsync();
        await transaction.CommitAsync();
    }
}

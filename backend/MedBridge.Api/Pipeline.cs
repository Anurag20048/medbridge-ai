using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;

namespace MedBridge;

public sealed class Updates : Hub
{
    public override async Task OnConnectedAsync()
    {
        await Groups.AddToGroupAsync(Context.ConnectionId, Context.User!.FindFirst("org")!.Value);
        await base.OnConnectedAsync();
    }
}

public sealed class Pipeline(IServiceScopeFactory scopes, ILogger<Pipeline> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stop)
    {
        while (!stop.IsCancellationRequested)
        {
            try
            {
                using var scope = scopes.CreateScope();
                var db = scope.ServiceProvider.GetRequiredService<Store>();
                var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
                var id = await db.Messages.Where(x => (x.State == "Queued" || x.State == "Retry scheduled") && x.Due <= now)
                    .OrderBy(x => x.Due).Select(x => x.Id).FirstOrDefaultAsync(stop);
                if (id is null) await Task.Delay(120, stop);
                else await Process(scope.ServiceProvider, db, id, stop);
            }
            catch (OperationCanceledException) when (stop.IsCancellationRequested) { break; }
            catch (Exception exception)
            {
                logger.LogWarning("Worker transaction failed ({Kind})", exception.GetType().Name);
                await Task.Delay(500, stop);
            }
        }
    }

    private static async Task Process(IServiceProvider services, Store db, string id, CancellationToken stop)
    {
        using var activity = Telemetry.Activities.StartActivity("transform-message", ActivityKind.Internal);
        // Fetch matching evidence before opening the write transaction. No side effects
        // are committed until the input is reloaded and its state checked again.
        var snapshot = await db.Messages.AsNoTracking().SingleAsync(x => x.Id == id, stop);
        Hl7 hl7 = new(snapshot.Raw);
        var pid = hl7.Row("PID");
        var external = hl7.Part(pid, 3);
        var birth = hl7.Part(pid, 7);
        var person = new Identity { Org = snapshot.Org, Source = snapshot.Source, External = external,
            Given = hl7.Part(pid, 5, 1), Family = hl7.Part(pid, 5), Birth = birth };
        var isAdt = hl7.Type.StartsWith("ADT", StringComparison.Ordinal);
        JsonElement[] matches = [];
        string? dependencyError = null;
        if (isAdt && birth.Length > 0)
        {
            var candidates = await db.Identities.AsNoTracking().Where(x => x.Org == snapshot.Org &&
                x.Birth == birth && x.Source != snapshot.Source).OrderBy(x => x.Id).Take(50)
                .Select(x => new { x.Id, x.Given, x.Family, x.Birth }).ToListAsync(stop);
            if (candidates.Count > 0)
            {
                try
                {
                    using var response = await services.GetRequiredService<IHttpClientFactory>().CreateClient("matcher")
                        .PostAsJsonAsync("match", new { person.Given, person.Family, person.Birth, candidates }, stop);
                    response.EnsureSuccessStatusCode();
                    matches = await response.Content.ReadFromJsonAsync<JsonElement[]>(cancellationToken: stop) ?? [];
                    var candidateIds = candidates.Select(x => x.Id).ToHashSet();
                    if (matches.Any(x => !candidateIds.Contains(x.GetProperty("id").GetString()!) ||
                        x.GetProperty("score").GetDouble() is < 0 or > 1))
                        throw new JsonException("Invalid matching response.");
                }
                catch (Exception exception) when (exception is HttpRequestException or JsonException or KeyNotFoundException
                    or InvalidOperationException || exception is OperationCanceledException && !stop.IsCancellationRequested)
                {
                    dependencyError = "Matching service unavailable.";
                }
            }
        }

        await using var transaction = await db.BeginWriteAsync(stop);
        var message = await db.Messages.SingleAsync(x => x.Id == id, stop);
        if (message.State is not ("Queued" or "Retry scheduled")) return;
        var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        message.Tries++;
        var patient = await db.Identities.SingleOrDefaultAsync(x => x.Org == message.Org &&
            x.Source == message.Source && x.External == external, stop);

        if (dependencyError is null && !isAdt && patient is null)
        {
            // Cross-source lab messages must carry an explicit assigning authority.
            var authority = hl7.Part(pid, 3, 3);
            var origin = await db.Connections.SingleOrDefaultAsync(x => x.Org == message.Org &&
                x.Name == authority, stop);
            patient = origin is null ? null : await db.Identities.SingleOrDefaultAsync(x =>
                x.Org == message.Org && x.Source == origin.Id && x.External == external, stop);
            dependencyError = patient is null ? "Patient identifier could not be resolved." : null;
        }

        if (dependencyError is null)
        {
            if (isAdt)
            {
                if (patient is null) { patient = person; db.Identities.Add(patient); }
                else if (message.Replays == 0)
                {
                    patient.Given = person.Given;
                    patient.Family = person.Family;
                    patient.Birth = person.Birth;
                }
                foreach (var match in matches.Where(x => x.GetProperty("score").GetDouble() >= 0.65))
                {
                    var pair = new[] { patient.Id, match.GetProperty("id").GetString()! };
                    Array.Sort(pair, StringComparer.Ordinal);
                    if (!await db.Reviews.AnyAsync(x => x.Org == message.Org && x.Left == pair[0] && x.Right == pair[1], stop))
                        db.Reviews.Add(new Review { Org = message.Org, Left = pair[0], Right = pair[1],
                            Score = match.GetProperty("score").GetDouble(), Evidence = match.GetRawText() });
                }
            }
            var resources = await Transform(db, message, hl7, patient!, stop);
            if (resources.Count > 0 && message.Org == services.GetRequiredService<IConfiguration>()["DeliveryOrg"] &&
                !string.IsNullOrWhiteSpace(services.GetRequiredService<IConfiguration>()["DeliveryUrl"]) &&
                await db.Deliveries.FindAsync([message.Id], stop) is null)
            {
                db.Deliveries.Add(new Delivery { MessageId = message.Id, Org = message.Org, Due = now,
                    Payload = JsonSerializer.Serialize(new { resourceType = "Bundle", type = "collection",
                        entry = resources.Select(resource => new { resource }) }) });
            }
            message.State = "Transformed";
            message.Error = "";
            message.Completed = now;
        }
        else
        {
            message.Error = dependencyError;
            message.State = message.Tries >= 4 ? "Dead-lettered" : "Retry scheduled";
            message.Due = now + (1L << message.Tries) * 500 + Random.Shared.Next(50, 250);
            if (message.State == "Dead-lettered") message.Completed = now;
        }
        db.Attempts.Add(new Attempt { MessageId = id, State = message.State, Error = message.Error, At = now });
        await db.Log(message.Org, "worker", message.State, id);
        await db.SaveChangesAsync(stop);
        await transaction.CommitAsync(stop);
        Telemetry.Record(message.State);
        activity?.SetTag("medbridge.outcome", message.State);
        await services.GetRequiredService<IHubContext<Updates>>().Clients.Group(message.Org)
            .SendAsync("status", new { id, message.State }, stop);
    }

    private static async Task<List<JsonElement>> Transform(Store db, Message message, Hl7 hl7, Identity person, CancellationToken stop)
    {
        var subject = new { reference = $"Patient/{person.Id}" };
        var source = new { source = $"urn:uuid:{Guid.ParseExact(message.Id, "N"):D}" };
        var resources = new List<JsonElement>();
        async Task Write(string type, string id, object fields)
        {
            var body = JsonSerializer.SerializeToNode(fields)!.AsObject();
            body["resourceType"] = type;
            body["id"] = id;
            body["meta"] = JsonSerializer.SerializeToNode(source);
            var existing = await db.Resources.FindAsync([id], stop);
            if (existing is null)
            {
                existing = new Resource { Id = id, Org = message.Org, Type = type };
                db.Resources.Add(existing);
            }
            if (existing.Version == 0 || message.Replays == 0 && !existing.Deleted)
                FhirApi.Revise(db, existing, Clean(body), 200);
            if (!existing.Deleted) resources.Add(JsonSerializer.Deserialize<JsonElement>(existing.Json));
        }

        if (hl7.Type.StartsWith("ADT", StringComparison.Ordinal))
        {
            await Write("Patient", person.Id, new
            {
                identifier = new[] { new { system = $"urn:medbridge:source:{person.Source}", value = person.External } },
                name = new[] { new { family = person.Family, given = new[] { person.Given } } },
                birthDate = person.Birth.Length == 8 ? $"{person.Birth[..4]}-{person.Birth[4..6]}-{person.Birth[6..]}" : null
            });
        }
        var visit = hl7.Row("PV1");
        if (visit.Length > 0 && hl7.Part(visit, 2) != "")
            await Write("Encounter", message.Id + "-enc", new { subject,
                status = hl7.Type == "ADT^A03" ? "finished" : "in-progress",
                @class = new { system = "http://terminology.hl7.org/CodeSystem/v3-ActCode",
                    code = hl7.Part(visit, 2) == "I" ? "IMP" : "AMB" } });
        var order = hl7.Row("OBR");
        if (hl7.Type == "ORM^O01")
            await Write("ServiceRequest", message.Id + "-order", new
                { subject, status = "active", intent = "order", code = Code(hl7, order, 4) });
        if (hl7.Type == "ORU^R01")
        {
            var result = new List<object>();
            foreach (var row in hl7.Rows("OBX"))
            {
                var id = message.Id + "-obs-" + result.Count;
                var fields = new System.Text.Json.Nodes.JsonObject
                {
                    ["status"] = hl7.Get(row, 11) switch { "F" => "final", "C" => "corrected", "P" => "preliminary", _ => "unknown" },
                    ["code"] = JsonSerializer.SerializeToNode(Code(hl7, row, 3)),
                    ["subject"] = JsonSerializer.SerializeToNode(subject)
                };
                var value = hl7.Part(row, 5);
                if (hl7.Get(row, 2) == "NM")
                {
                    var unit = hl7.Part(row, 6);
                    fields["valueQuantity"] = JsonSerializer.SerializeToNode(new
                        { value = decimal.Parse(value, NumberStyles.Float, CultureInfo.InvariantCulture), unit });
                }
                else fields["valueString"] = value;
                await Write("Observation", id, fields);
                result.Add(new { reference = $"Observation/{id}" });
            }
            await Write("DiagnosticReport", message.Id + "-report", new
            {
                subject, status = hl7.Get(order, 25) switch { "F" => "final", "P" => "preliminary", _ => "unknown" },
                code = Code(hl7, order, 4), result
            });
        }
        if (hl7.Type == "SIU^S12")
            await Write("Appointment", message.Id + "-appt", new { status = "proposed",
                identifier = new[] { new { value = hl7.Part(hl7.Row("SCH"), 1) } },
                participant = new[] { new { actor = subject, status = "needs-action" } } });
        await SegmentResources("AL1", "AllergyIntolerance", (row) => new { patient = subject, code = Code(hl7, row, 3) });
        await SegmentResources("DG1", "Condition", (row) => new { subject, code = Code(hl7, row, 3) });
        return resources;

        async Task SegmentResources(string segment, string type, Func<string[], object> fields)
        {
            var index = 0;
            foreach (var row in hl7.Rows(segment)) await Write(type, $"{message.Id}-{segment.ToLowerInvariant()}-{index++}", fields(row));
        }
    }

    private static System.Text.Json.Nodes.JsonObject Clean(System.Text.Json.Nodes.JsonObject body)
    {
        foreach (var field in body.ToArray())
        {
            if (field.Value is null) body.Remove(field.Key);
            else if (field.Value is System.Text.Json.Nodes.JsonObject child) Clean(child);
            else if (field.Value is System.Text.Json.Nodes.JsonArray array)
                foreach (var element in array.OfType<System.Text.Json.Nodes.JsonObject>()) Clean(element);
        }
        return body;
    }

    private static object Code(Hl7 hl7, string[] row, int field) =>
        new { coding = new[] { new { code = hl7.Part(row, field), display = hl7.Part(row, field, 1),
            system = hl7.Part(row, field, 2) == "LN" ? "http://loinc.org" :
                hl7.Part(row, field, 2) == "I10C" ? "http://hl7.org/fhir/sid/icd-10-cm" : null } } };
}

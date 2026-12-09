using System.Text;
using Microsoft.EntityFrameworkCore;

namespace MedBridge;

public sealed class DeliveryWorker(IServiceScopeFactory scopes, IHttpClientFactory clients, IConfiguration configuration,
    ILogger<DeliveryWorker> log) : BackgroundService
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
                var job = await db.Deliveries.Where(x => x.State == "Pending" && x.Due <= now)
                    .OrderBy(x => x.Due).FirstOrDefaultAsync(stop);
                if (job is null) await Task.Delay(180, stop);
                else await Send(db, job, stop);
            }
            catch (OperationCanceledException) when (stop.IsCancellationRequested) { break; }
            catch (Exception error)
            {
                log.LogWarning("Delivery worker failed ({Kind})", error.GetType().Name);
                await Task.Delay(500, stop);
            }
        }
    }

    private async Task Send(Store db, Delivery job, CancellationToken stop)
    {
        string? error = null;
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, configuration["DeliveryUrl"])
            {
                Content = new StringContent(job.Payload, Encoding.UTF8, "application/fhir+json")
            };
            request.Headers.Add("Idempotency-Key", job.MessageId);
            using var result = await clients.CreateClient("delivery").SendAsync(request, HttpCompletionOption.ResponseHeadersRead, stop);
            if (!result.IsSuccessStatusCode) error = $"Destination returned HTTP {(int)result.StatusCode}.";
        }
        catch (Exception exception) when (exception is HttpRequestException || exception is OperationCanceledException && !stop.IsCancellationRequested)
        {
            error = "Destination unavailable.";
        }
        await using var transaction = await db.Database.BeginTransactionAsync(stop);
        job.Tries++;
        job.Error = error ?? "";
        job.State = error is null ? "Delivered" : job.Tries >= 4 ? "Failed" : "Pending";
        job.Due = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() + (1L << job.Tries) * 500 + Random.Shared.Next(50, 250);
        db.Attempts.Add(new Attempt { MessageId = job.MessageId, State = error is null ? "Delivered" : "Delivery failure",
            Error = job.Error, At = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() });
        await db.Log(job.Org, "delivery-worker", error is null ? "Delivered" : "Delivery failure", job.MessageId);
        await db.SaveChangesAsync(stop);
        await transaction.CommitAsync(stop);
    }
}

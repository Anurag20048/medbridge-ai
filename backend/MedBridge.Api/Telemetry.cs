using System.Diagnostics;
using System.Diagnostics.Metrics;
using Microsoft.EntityFrameworkCore;
using OpenTelemetry.Metrics;
using OpenTelemetry.Resources;
using OpenTelemetry.Trace;

namespace MedBridge;

internal sealed class Telemetry(IServiceScopeFactory scopes, ILogger<Telemetry> logger) : BackgroundService
{
    public const string MeterName = "MedBridge.Workers";
    public static readonly ActivitySource Activities = new(MeterName);
    private static readonly Meter Meter = new(MeterName);
    private static readonly Counter<long> Outcomes = Meter.CreateCounter<long>("medbridge.message.outcomes");
    private long backlog;

    public static void Record(string outcome) => Outcomes.Add(1, new KeyValuePair<string, object?>("outcome", outcome));

    public static void Register(WebApplicationBuilder builder)
    {
        if (string.IsNullOrWhiteSpace(builder.Configuration["OTEL_EXPORTER_OTLP_ENDPOINT"])) return;
        builder.Services.AddOpenTelemetry()
            .ConfigureResource(resource => resource.AddService("medbridge-api"))
            .WithMetrics(metrics => metrics.AddAspNetCoreInstrumentation().AddHttpClientInstrumentation()
                .AddMeter(MeterName).AddOtlpExporter())
            .WithTracing(tracing => tracing.AddSource(MeterName).AddAspNetCoreInstrumentation().AddHttpClientInstrumentation().AddOtlpExporter());
        builder.Services.AddHostedService<Telemetry>();
    }

    protected override async Task ExecuteAsync(CancellationToken stop)
    {
        Meter.CreateObservableGauge("medbridge.queue.backlog", () => Interlocked.Read(ref backlog));
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(15));
        do
        {
            try
            {
                using var scope = scopes.CreateScope();
                var db = scope.ServiceProvider.GetRequiredService<Store>();
                var count = await db.Messages.LongCountAsync(x => x.State == "Queued" || x.State == "Retry scheduled", stop);
                Interlocked.Exchange(ref backlog, count);
            }
            catch (Exception error) when (!stop.IsCancellationRequested)
            {
                logger.LogWarning("Queue metrics sample failed ({Kind})", error.GetType().Name);
            }
        } while (await timer.WaitForNextTickAsync(stop));
    }
}

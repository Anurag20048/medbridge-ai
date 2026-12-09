using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;

namespace MedBridge;

public sealed class MllpListener(IServiceScopeFactory scopes, IConfiguration config, ILogger<MllpListener> log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stop)
    {
        if (!int.TryParse(config["MLLP_PORT"], out var port)) return;
        var source = config["MLLP_SOURCE"] ?? throw new InvalidOperationException("Set MLLP_SOURCE before enabling MLLP.");
        var listener = new TcpListener(IPAddress.Loopback, port);
        listener.Start(16);
        try
        {
            while (!stop.IsCancellationRequested)
            {
                using var client = await listener.AcceptTcpClientAsync(stop);
                try
                {
                    using var deadline = CancellationTokenSource.CreateLinkedTokenSource(stop);
                    deadline.CancelAfter(TimeSpan.FromSeconds(10));
                    await Receive(client.GetStream(), source, deadline.Token);
                }
                catch (Exception error) when (error is IOException or SocketException or OperationCanceledException or DecoderFallbackException)
                {
                    log.LogInformation("MLLP connection ended ({Kind})", error.GetType().Name);
                }
            }
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        finally { listener.Stop(); }
    }

    private async Task Receive(NetworkStream stream, string source, CancellationToken stop)
    {
        var buffer = new byte[4096];
        using var payload = new MemoryStream();
        var inside = false;
        var terminator = false;
        while (true)
        {
            var read = await stream.ReadAsync(buffer, stop);
            if (read == 0) return;
            for (var index = 0; index < read; index++)
            {
                var value = buffer[index];
                if (!inside)
                {
                    if (value != 0x0b) return;
                    inside = true;
                }
                else if (terminator)
                {
                    if (value != 0x0d) return;
                    var raw = new UTF8Encoding(false, true).GetString(payload.GetBuffer(), 0, (int)payload.Length);
                    var ack = await Accept(raw, source, stop);
                    await stream.WriteAsync(Encoding.UTF8.GetBytes("\u000b" + ack + "\u001c\r"), stop);
                    return;
                }
                else if (value == 0x1c) terminator = true;
                else if (payload.Length >= 256_000) return;
                else payload.WriteByte(value);
            }
        }
    }

    private async Task<string> Accept(string raw, string sourceId, CancellationToken stop)
    {
        using var scope = scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<Store>();
        var source = await db.Connections.FindAsync([sourceId], stop);
        if (source is null) return Hl7.Ack("", "AR");
        var result = await Endpoints.Accept(db, source.Org, "mllp-local", new(sourceId, raw));
        if (result is IValueHttpResult { Value: not null } value)
        {
            var body = JsonSerializer.SerializeToElement(value.Value);
            if (body.TryGetProperty("ack", out var ack)) return ack.GetString()!;
        }
        return Hl7.Ack("", "AR");
    }
}

using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace MedBridge;

public class Store(DbContextOptions options) : DbContext(options)
{
    public DbSet<Account> Accounts => Set<Account>();
    public DbSet<Connection> Connections => Set<Connection>();
    public DbSet<Message> Messages => Set<Message>();
    public DbSet<Attempt> Attempts => Set<Attempt>();
    public DbSet<ResourceRevision> ResourceRevisions => Set<ResourceRevision>();
    public DbSet<Resource> Resources => Set<Resource>();
    public DbSet<Identity> Identities => Set<Identity>();
    public DbSet<Review> Reviews => Set<Review>();
    public DbSet<Audit> Audits => Set<Audit>();
    public DbSet<Delivery> Deliveries => Set<Delivery>();

    protected override void OnModelCreating(ModelBuilder model)
    {
        model.Entity<Account>().HasIndex(x => x.Name).IsUnique();
        model.Entity<Account>().Property(x => x.Revision).IsConcurrencyToken();
        model.Entity<Connection>().HasIndex(x => new { x.Org, x.Name }).IsUnique();
        model.Entity<Message>().HasIndex(x => new { x.Org, x.Source, x.Control }).IsUnique();
        model.Entity<Message>().HasIndex(x => new { x.State, x.Due });
        model.Entity<Identity>().HasIndex(x => new { x.Org, x.Source, x.External }).IsUnique();
        model.Entity<Review>().HasIndex(x => new { x.Org, x.Left, x.Right }).IsUnique();
        model.Entity<Attempt>().HasIndex(x => x.MessageId);
        model.Entity<Delivery>().HasKey(x => x.MessageId);
        model.Entity<Delivery>().HasIndex(x => new { x.State, x.Due });
        model.Entity<Delivery>().HasOne<Message>().WithMany().HasForeignKey(x => x.MessageId);
        model.Entity<Attempt>().HasOne<Message>().WithMany().HasForeignKey(x => x.MessageId);
        model.Entity<ResourceRevision>().HasKey(x => new { x.ResourceId, x.Version });
        model.Entity<ResourceRevision>().HasOne<Resource>().WithMany().HasForeignKey(x => x.ResourceId);
        model.Entity<Resource>().HasIndex(x => new { x.Org, x.Type });
        model.Entity<Audit>().HasIndex(x => new { x.Org, x.Previous }).IsUnique();
    }

    public async Task<IDbContextTransaction> BeginWriteAsync(CancellationToken cancellation = default)
    {
        var transaction = await Database.BeginTransactionAsync(cancellation);
        if (!Database.IsNpgsql()) return transaction;
        try
        {
            // Serialize state changes and audit appends across PostgreSQL sessions.
            await Database.ExecuteSqlRawAsync("SELECT pg_advisory_xact_lock(638949771)", cancellation);
            return transaction;
        }
        catch
        {
            await transaction.DisposeAsync();
            throw;
        }
    }

    public async Task Log(string org, string actor, string action, string target)
    {
        var previous = await Audits.Where(x => x.Org == org).OrderByDescending(x => x.Id)
            .Select(x => x.Hash).FirstOrDefaultAsync() ?? "";
        var entry = new Audit { Org = org, Actor = actor, Action = action, Target = target,
            At = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(), Previous = previous };
        entry.Hash = entry.CalculateHash();
        Audits.Add(entry);
    }
}

public sealed class PostgresStore(DbContextOptions<PostgresStore> options) : Store(options);

public sealed class Account
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = "";
    public string Password { get; set; } = "";
    public string Org { get; set; } = "";
    public string Role { get; set; } = "";
    public bool Active { get; set; } = true;
    public int Revision { get; set; }
    public int Failures { get; set; }
    public long LockedUntil { get; set; }
}
public sealed class Connection
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Org { get; set; } = "";
    public string Name { get; set; } = "";
    public string Kind { get; set; } = "";
}
public sealed class Message
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Org { get; set; } = "";
    public string Source { get; set; } = "";
    public string Control { get; set; } = "";
    public string Type { get; set; } = "";
    public string Raw { get; set; } = "";
    public string Checksum { get; set; } = "";
    public string State { get; set; } = "Queued";
    public string Error { get; set; } = "";
    public int Tries { get; set; }
    public int Replays { get; set; }
    public long Received { get; set; }
    public long Due { get; set; }
    public long? Completed { get; set; }
}
public sealed class Attempt
{
    public int Id { get; set; }
    public string MessageId { get; set; } = "";
    public string State { get; set; } = "";
    public string Error { get; set; } = "";
    public long At { get; set; }
}
public sealed class Resource
{
    public string Id { get; set; } = "";
    public string Org { get; set; } = "";
    public string Type { get; set; } = "";
    public string Json { get; set; } = "";
    public int Version { get; set; }
    public bool Deleted { get; set; }
}
public sealed class ResourceRevision
{
    public string ResourceId { get; set; } = "";
    public int Version { get; set; }
    public int Status { get; set; }
    public string Json { get; set; } = "";
}
public sealed class Identity
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Org { get; set; } = "";
    public string Source { get; set; } = "";
    public string External { get; set; } = "";
    public string Given { get; set; } = "";
    public string Family { get; set; } = "";
    public string Birth { get; set; } = "";
    public string? LinkedTo { get; set; }
}
public sealed class Review
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Org { get; set; } = "";
    public string Left { get; set; } = "";
    public string Right { get; set; } = "";
    public double Score { get; set; }
    public string Evidence { get; set; } = "";
    public string State { get; set; } = "Pending";
}
public sealed class Audit
{
    public int Id { get; set; }
    public string Org { get; set; } = "";
    public string Actor { get; set; } = "";
    public string Action { get; set; } = "";
    public string Target { get; set; } = "";
    public long At { get; set; }
    public string Previous { get; set; } = "";
    public string Hash { get; set; } = "";

    public string CalculateHash() => HashText(JsonSerializer.Serialize(new
        { Org, Actor, Action, Target, At, Previous }));

    public static string HashText(string text) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)));
}

public sealed class Delivery
{
    public string MessageId { get; set; } = "";
    public string Org { get; set; } = "";
    public string Payload { get; set; } = "";
    public string State { get; set; } = "Pending";
    public int Tries { get; set; }
    public long Due { get; set; }
    public string Error { get; set; } = "";
}

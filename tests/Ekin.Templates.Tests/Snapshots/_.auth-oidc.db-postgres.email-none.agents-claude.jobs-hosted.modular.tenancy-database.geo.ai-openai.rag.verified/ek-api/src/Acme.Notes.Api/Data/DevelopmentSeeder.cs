using Microsoft.EntityFrameworkCore;

namespace Acme.Notes.Api.Data;

/// <summary>Sample data for local development. Never runs outside the Development environment.</summary>
internal sealed partial class DevelopmentSeeder(
    AppDbContext db,
    OrganizationDirectory organizations,
    TenantContext tenant,
    IConfiguration configuration,
    TimeProvider time,
    ILogger<DevelopmentSeeder> logger)
{
    public async Task SeedAsync(CancellationToken cancellationToken)
    {
        if (await db.Notes.IgnoreQueryFilters([SoftDelete.Filter, TenantFilter.Name]).AnyAsync(cancellationToken))
        {
            return;
        }

        // Accounts live in the provider, so the notes go to the subject named in configuration. The
        // default is the dev user in keycloak/realm.json; for another provider set your own sub:
        // dotnet user-secrets set DevelopmentSeed:Subject "<your sub claim>"
        var ownerId = configuration["DevelopmentSeed:Subject"];
        if (string.IsNullOrEmpty(ownerId))
        {
            LogSeedSkipped(logger);
            return;
        }

        // The notes go to the user's personal organization, the one a request that names none uses.
        tenant.Enter((await organizations.PersonalMembershipAsync(ownerId, cancellationToken)).OrganizationId);
        var now = time.GetUtcNow();
        string[] titles = ["Welcome", "Try the API reference at /scalar", "Delete this seed data when you start"];
        for (var i = titles.Length - 1; i >= 0; i--)
        {
            // Sample data with a past: every save inside AsOf is stamped with that time, the audit too.
            var createdAt = now.AddMinutes(-i);
            using (RecordMetadata.AsOf(createdAt))
            {
                db.Notes.Add(new Note
                {
                    Id = Guid.CreateVersion7(createdAt),
                    OwnerId = ownerId,
                    Title = titles[i],
                    Content = "Development seed data.",
                });
                await db.SaveChangesAsync(cancellationToken);
            }
        }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Development seed skipped: set DevelopmentSeed:Subject in user secrets to your provider's sub claim to get sample notes.")]
    private static partial void LogSeedSkipped(ILogger logger);
}

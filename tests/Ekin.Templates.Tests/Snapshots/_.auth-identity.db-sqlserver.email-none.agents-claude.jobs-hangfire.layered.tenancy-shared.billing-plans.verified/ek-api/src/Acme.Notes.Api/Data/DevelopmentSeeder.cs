using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace Acme.Notes.Api.Data;

/// <summary>Sample data for local development. Never runs outside the Development environment.</summary>
internal sealed partial class DevelopmentSeeder(
    AppDbContext db,
    UserManager<AppUser> users,
    OrganizationDirectory organizations,
    TenantContext tenant,
    IConfiguration configuration,
    TimeProvider time,
    ILogger<DevelopmentSeeder> logger)
{
    public const string UserEmail = "dev@example.com";

    public async Task SeedAsync(CancellationToken cancellationToken)
    {
        if (await db.Notes.IgnoreQueryFilters([SoftDelete.Filter, TenantFilter.Name]).AnyAsync(cancellationToken))
        {
            return;
        }

        // The password comes from user secrets: dotnet user-secrets set DevelopmentSeed:UserPassword "<password>"
        var password = configuration["DevelopmentSeed:UserPassword"];
        if (string.IsNullOrEmpty(password))
        {
            LogSeedSkipped(logger);
            return;
        }

        var user = await users.FindByEmailAsync(UserEmail);
        if (user is null)
        {
            user = new AppUser { UserName = UserEmail, Email = UserEmail, EmailConfirmed = true };
            var created = await users.CreateAsync(user, password);
            if (!created.Succeeded)
            {
                throw new InvalidOperationException(
                    $"Could not create the development user: {string.Join("; ", created.Errors.Select(error => error.Description))}");
            }

            await users.AddToRoleAsync(user, Roles.Admin);
        }

        var ownerId = user.Id;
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

    [LoggerMessage(Level = LogLevel.Information, Message = "Development seed skipped: set DevelopmentSeed:UserPassword in user secrets to create " + UserEmail + " with sample notes.")]
    private static partial void LogSeedSkipped(ILogger logger);
}

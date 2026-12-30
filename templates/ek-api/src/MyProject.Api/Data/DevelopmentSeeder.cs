#if (UseNotes)
#if (UseIdentity)
using Microsoft.AspNetCore.Identity;
#endif
using Microsoft.EntityFrameworkCore;

namespace MyProject.Api.Data;

/// <summary>Sample data for local development. Never runs outside the Development environment.</summary>
#if (UseIdentity)
internal sealed partial class DevelopmentSeeder(
    AppDbContext db,
    UserManager<AppUser> users,
#if (UseTenancy)
    OrganizationDirectory organizations,
    TenantContext tenant,
#endif
    IConfiguration configuration,
    TimeProvider time,
    ILogger<DevelopmentSeeder> logger)
#elif (UseOidc)
internal sealed partial class DevelopmentSeeder(
    AppDbContext db,
#if (UseTenancy)
    OrganizationDirectory organizations,
    TenantContext tenant,
#endif
    IConfiguration configuration,
    TimeProvider time,
    ILogger<DevelopmentSeeder> logger)
#else
internal sealed class DevelopmentSeeder(AppDbContext db, TimeProvider time)
#endif
{
#if (UseIdentity)
    public const string UserEmail = "dev@example.com";

#endif
    public async Task SeedAsync(CancellationToken cancellationToken)
    {
#if (UseTenancy)
        if (await db.Notes.IgnoreQueryFilters([SoftDelete.Filter, TenantFilter.Name]).AnyAsync(cancellationToken))
#else
        if (await db.Notes.IgnoreQueryFilters([SoftDelete.Filter]).AnyAsync(cancellationToken))
#endif
        {
            return;
        }

#if (UseIdentity)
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
#elif (UseOidc)
        // Accounts live in the provider, so the notes go to the subject named in configuration. The
        // default is the dev user in keycloak/realm.json; for another provider set your own sub:
        // dotnet user-secrets set DevelopmentSeed:Subject "<your sub claim>"
        var ownerId = configuration["DevelopmentSeed:Subject"];
        if (string.IsNullOrEmpty(ownerId))
        {
            LogSeedSkipped(logger);
            return;
        }

#endif
#if (UseTenancy)
        // The notes go to the user's personal organization, the one a request that names none uses.
        tenant.Enter((await organizations.PersonalMembershipAsync(ownerId, cancellationToken)).OrganizationId);
#endif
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
#if (UseAuth)
                    OwnerId = ownerId,
#endif
                    Title = titles[i],
                    Content = "Development seed data.",
                });
                await db.SaveChangesAsync(cancellationToken);
            }
        }
    }
#if (UseIdentity)

    [LoggerMessage(Level = LogLevel.Information, Message = "Development seed skipped: set DevelopmentSeed:UserPassword in user secrets to create " + UserEmail + " with sample notes.")]
    private static partial void LogSeedSkipped(ILogger logger);
#elif (UseOidc)

    [LoggerMessage(Level = LogLevel.Information, Message = "Development seed skipped: set DevelopmentSeed:Subject in user secrets to your provider's sub claim to get sample notes.")]
    private static partial void LogSeedSkipped(ILogger logger);
#endif
}
#else
using Microsoft.AspNetCore.Identity;

namespace MyProject.Api.Data;

/// <summary>
/// Sample data for local development. Never runs outside the Development environment, and must be
/// safe to run on every start. Add your features' sample rows here; to give a row a past, save it
/// inside <c>RecordMetadata.AsOf</c> (docs/database.md) instead of setting <c>CreatedAt</c>.
/// </summary>
internal sealed partial class DevelopmentSeeder(UserManager<AppUser> users, IConfiguration configuration, ILogger<DevelopmentSeeder> logger)
{
    public const string UserEmail = "dev@example.com";

    public async Task SeedAsync(CancellationToken cancellationToken)
    {
        // The password comes from user secrets: dotnet user-secrets set DevelopmentSeed:UserPassword "<password>"
        var password = configuration["DevelopmentSeed:UserPassword"];
        if (string.IsNullOrEmpty(password))
        {
            LogSeedSkipped(logger);
            return;
        }

        cancellationToken.ThrowIfCancellationRequested();
        if (await users.FindByEmailAsync(UserEmail) is not null)
        {
            return;
        }

        var user = new AppUser { UserName = UserEmail, Email = UserEmail, EmailConfirmed = true };
        var created = await users.CreateAsync(user, password);
        if (!created.Succeeded)
        {
            throw new InvalidOperationException(
                $"Could not create the development user: {string.Join("; ", created.Errors.Select(error => error.Description))}");
        }

        await users.AddToRoleAsync(user, Roles.Admin);
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Development seed skipped: set DevelopmentSeed:UserPassword in user secrets to create " + UserEmail + ".")]
    private static partial void LogSeedSkipped(ILogger logger);
}
#endif

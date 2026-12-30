using Microsoft.AspNetCore.Identity;

namespace Acme.Notes.Api.Data;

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

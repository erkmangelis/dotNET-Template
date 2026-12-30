using Microsoft.EntityFrameworkCore;

namespace Acme.Notes.Api.Data;

/// <summary>Sample data for local development. Never runs outside the Development environment.</summary>
internal sealed class DevelopmentSeeder(AppDbContext db, TimeProvider time)
{
    public async Task SeedAsync(CancellationToken cancellationToken)
    {
        if (await db.Notes.IgnoreQueryFilters([SoftDelete.Filter]).AnyAsync(cancellationToken))
        {
            return;
        }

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
                    Title = titles[i],
                    Content = "Development seed data.",
                });
                await db.SaveChangesAsync(cancellationToken);
            }
        }
    }
}

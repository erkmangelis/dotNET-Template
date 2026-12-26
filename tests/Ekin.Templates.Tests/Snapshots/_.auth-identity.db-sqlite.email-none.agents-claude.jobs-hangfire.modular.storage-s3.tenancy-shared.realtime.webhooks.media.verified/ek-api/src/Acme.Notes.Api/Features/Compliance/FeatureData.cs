using Microsoft.EntityFrameworkCore;

namespace Acme.Notes.Api.Features.Compliance;

/// <summary>Files' content lives in object storage: the export carries it, and deletion removes it before the records go.</summary>
internal sealed class StoredFileData(AppDbContext db, IObjectStorage storage) : IOrganizationData
{
    /// <summary>Each available file as <c>files/&lt;id&gt;</c>; <c>data/StoredFile.json</c> has its name and type.</summary>
    public async Task ExportAsync(Guid organizationId, ExportArchive archive, CancellationToken cancellationToken)
    {
        var files = await db.Files.AsNoTracking()
            .Where(file => file.Status == FileStatus.Available)
            .OrderBy(file => file.CreatedAt)
            .Select(file => file.Id)
            .ToListAsync(cancellationToken);
        foreach (var id in files)
        {
            await using var content = await storage.OpenReadAsync(ObjectKeys.Content(id), cancellationToken);
            if (content is not null)
            {
                await archive.WriteAsync($"files/{id:N}", content, cancellationToken);
            }
        }
    }

    public async Task EraseAsync(Guid organizationId, CancellationToken cancellationToken)
    {
        var files = await db.Files.AsNoTracking().Select(file => file.Id).ToListAsync(cancellationToken);
        foreach (var id in files)
        {
            await storage.DeleteAsync(ObjectKeys.Content(id), cancellationToken);
            await storage.DeleteAsync(ObjectKeys.Thumbnail(id), cancellationToken);
        }
    }
}

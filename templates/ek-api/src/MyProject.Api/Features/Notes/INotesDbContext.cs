using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;

#if (UseLayered)
namespace MyProject.Infrastructure.Notes;
#elif (UseModular)
namespace MyProject.Modules.Notes;
#else
namespace MyProject.Api.Features.Notes;
#endif

/// <summary>
/// What <see cref="EfNoteStore"/> needs from the database: the notes table and a unit of work.
/// The app's context implements it, so the store depends on this small port and not on the whole context.
/// </summary>
internal interface INotesDbContext
{
    DbSet<Note> Notes { get; }

    ChangeTracker ChangeTracker { get; }

    EntityEntry<TEntity> Entry<TEntity>(TEntity entity)
        where TEntity : class;

    Task<int> SaveChangesAsync(CancellationToken cancellationToken = default);

    /// <summary>Whether the save failed on a unique index, which differs by database.</summary>
    bool IsUniqueViolation(DbUpdateException exception);
}

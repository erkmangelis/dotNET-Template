using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Acme.Notes.Api.Data;

internal static class DatabaseErrors
{
    /// <summary>Whether the save failed because a unique index or primary key already holds the value.</summary>
    public static bool IsUniqueViolation(DbUpdateException exception) =>
        exception.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation };

    /// <summary>
    /// Whether PostgreSQL refused a text value the caller sent: a NUL character, which PostgreSQL text
    /// cannot hold, or bytes that are not valid in the database's encoding. The request is at fault (400).
    /// </summary>
    public static bool IsInvalidText(Exception exception) =>
        exception is PostgresException { SqlState: PostgresErrorCodes.CharacterNotInRepertoire or PostgresErrorCodes.UntranslatableCharacter }
        || (exception.InnerException is { } inner && IsInvalidText(inner));
}

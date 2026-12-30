using System.IO.Compression;
using System.Reflection;
using System.Security.Claims;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;

namespace MyProject.Api.Features.Compliance;

/// <summary>A ZIP archive being written to a stream: JSON documents and plain files, one entry after another.</summary>
internal sealed class ExportArchive : IAsyncDisposable
{
    private static readonly JsonSerializerOptions _json = new(JsonSerializerOptions.Web)
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() },
        // Rows are written as stored, so a [NotAudited] property (a secret's hash, a token) is left out here too.
        TypeInfoResolver = new DefaultJsonTypeInfoResolver { Modifiers = { LeaveOutNotAudited } },
    };

    private static void LeaveOutNotAudited(JsonTypeInfo type)
    {
        foreach (var property in type.Properties)
        {
            if (property.AttributeProvider?.IsDefined(typeof(NotAuditedAttribute), inherit: true) == true)
            {
                property.ShouldSerialize = static (_, _) => false;
            }
        }
    }

    private readonly ZipArchive _zip;
    private readonly AsyncOnlyStream _output;

    private ExportArchive(ZipArchive zip, AsyncOnlyStream output)
    {
        _zip = zip;
        _output = output;
    }

    /// <summary>Starts an archive on <paramref name="output"/>, which stays open.</summary>
    public static async Task<ExportArchive> CreateAsync(Stream output, CancellationToken cancellationToken)
    {
        var buffered = new AsyncOnlyStream(output);
        var zip = await ZipArchive.CreateAsync(buffered, ZipArchiveMode.Create, leaveOpen: true, entryNameEncoding: null, cancellationToken);
        return new ExportArchive(zip, buffered);
    }

    /// <summary>Writes <paramref name="value"/> as JSON. An <see cref="IAsyncEnumerable{T}"/> is written as an array as it is read.</summary>
    public async Task WriteJsonAsync<T>(string path, T value, CancellationToken cancellationToken)
    {
        var entry = _zip.CreateEntry(path, CompressionLevel.Optimal);
        await using (var stream = await entry.OpenAsync(cancellationToken))
        {
            await JsonSerializer.SerializeAsync(stream, value, _json, cancellationToken);
        }

        await _output.FlushAsync(cancellationToken);
    }

    public async Task WriteAsync(string path, Stream content, CancellationToken cancellationToken)
    {
        var entry = _zip.CreateEntry(path, CompressionLevel.Optimal);
        await using (var stream = await entry.OpenAsync(cancellationToken))
        {
            await content.CopyToAsync(stream, cancellationToken);
        }

        await _output.FlushAsync(cancellationToken);
    }

    public async ValueTask DisposeAsync()
    {
        await _zip.DisposeAsync();
        await _output.FlushAsync();
    }

    /// <summary>
    /// Holds on to synchronous writes until the next asynchronous one. Closing a ZIP entry still flushes its
    /// compressor synchronously, and ASP.NET Core refuses synchronous writes to a response.
    /// </summary>
    private sealed class AsyncOnlyStream(Stream inner) : Stream
    {
        private readonly MemoryStream _pending = new();
        private long _position;

        public override bool CanRead => false;
        public override bool CanSeek => false;
        public override bool CanWrite => true;
        public override long Length => throw new NotSupportedException();

        public override long Position
        {
            get => _position;
            set => throw new NotSupportedException();
        }

        public override void Write(byte[] buffer, int offset, int count) => Write(buffer.AsSpan(offset, count));

        public override void Write(ReadOnlySpan<byte> buffer)
        {
            _pending.Write(buffer);
            _position += buffer.Length;
        }

        public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
            WriteAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

        public override async ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
        {
            await WritePendingAsync(cancellationToken);
            await inner.WriteAsync(buffer, cancellationToken);
            _position += buffer.Length;
        }

        public override async Task FlushAsync(CancellationToken cancellationToken)
        {
            await WritePendingAsync(cancellationToken);
            await inner.FlushAsync(cancellationToken);
        }

        // Kept for the next asynchronous write or flush.
        public override void Flush()
        {
        }

        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _pending.Dispose();
            }

            base.Dispose(disposing);
        }

        private async Task WritePendingAsync(CancellationToken cancellationToken)
        {
            if (_pending.Length == 0)
            {
                return;
            }

            await inner.WriteAsync(_pending.GetBuffer().AsMemory(0, (int)_pending.Length), cancellationToken);
            _pending.SetLength(0);
        }
    }
}

/// <summary>
/// Writes what an organization or an account holds as a ZIP archive, for the right to data portability
/// (GDPR article 20, KVKK article 11). Every tenant-owned table goes in by itself, as
/// <c>data/&lt;Entity&gt;.json</c>, so a new one needs no change here; data kept elsewhere joins through
/// <see cref="IOrganizationData"/> and <see cref="IAccountData"/>. See docs/compliance.md.
/// </summary>
internal sealed class DataExport(AppDbContext db, OrganizationAuditLog audit, IServiceScopeFactory scopes, TimeProvider time)
{
    /// <summary>The version of the archive's layout. Raise it when a document changes in a way a reader would notice.</summary>
    public const int FormatVersion = 1;

    private const string OwnerProperty = "OwnerId";

    private static readonly MethodInfo _writeTable =
        typeof(DataExport).GetMethod(nameof(WriteRowsAsync), BindingFlags.NonPublic | BindingFlags.Static)!;

    /// <summary>The organization, its members, its data and its history. Call it on a scope that has not entered an organization.</summary>
    public async Task WriteOrganizationAsync(Guid organizationId, string exportedBy, Stream output, CancellationToken cancellationToken)
    {
        await using var archive = await ExportArchive.CreateAsync(output, cancellationToken);

        // The main database first: with a database per organization, a scope that entered it reads only that one.
        var organization = await db.Organizations.AsNoTracking().SingleAsync(organization => organization.Id == organizationId, cancellationToken);
        var settings = await db.OrganizationSettings.AsNoTracking().FirstOrDefaultAsync(settings => settings.OrganizationId == organizationId, cancellationToken);
        var members = await db.Memberships.AsNoTracking()
            .Where(membership => membership.OrganizationId == organizationId)
            .OrderBy(membership => membership.JoinedAt)
            .Select(membership => new MemberResponse(membership.UserId, membership.Role, membership.JoinedAt))
            .ToListAsync(cancellationToken);
        // Who was invited and when; never the token's hash.
        var invitations = await db.Invitations.AsNoTracking()
            .Where(invitation => invitation.OrganizationId == organizationId)
            .OrderBy(invitation => invitation.CreatedAt)
            .Select(invitation => new ExportedInvitation(invitation.Email, invitation.Role, invitation.InvitedBy, invitation.CreatedAt, invitation.ExpiresAt, invitation.AcceptedAt, invitation.AcceptedBy))
            .ToListAsync(cancellationToken);
        await archive.WriteJsonAsync(
            "organization.json",
            new OrganizationExport(FormatVersion, time.GetUtcNow(), exportedBy, organization.Id, organization.Name, organization.PersonalOwnerId is not null, organization.CreatedAt, TenantSettings.From(settings), members, invitations),
            cancellationToken);

        await using (var scope = scopes.CreateAsyncScope())
        {
            scope.ServiceProvider.GetRequiredService<TenantContext>().Enter(organizationId);
            var tenantDb = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            foreach (var entity in TenantOwnedTypes(tenantDb))
            {
                await WriteTableAsync(entity, tenantDb, archive, $"data/{entity.ClrType.Name}.json", ownerId: null, cancellationToken);
            }

            foreach (var data in scope.ServiceProvider.GetServices<IOrganizationData>())
            {
                await data.ExportAsync(organizationId, archive, cancellationToken);
            }
        }

        await archive.WriteJsonAsync("audit.json", audit.AllAsync(organizationId, cancellationToken).Select(AdminAuditEntryResponse.From), cancellationToken);
    }

    /// <summary>
    /// What the signed-in user holds: their account, profile, memberships and API keys, and the rows
    /// they own in each of their organizations. The rest of an organization's data belongs to it.
    /// </summary>
    public async Task WritePersonalAsync(ClaimsPrincipal user, Stream output, CancellationToken cancellationToken)
    {
        var userId = user.GetUserId();
        await using var archive = await ExportArchive.CreateAsync(output, cancellationToken);

        var profile = await db.UserProfiles.AsNoTracking().FirstOrDefaultAsync(profile => profile.UserId == userId, cancellationToken);
        var joined = await db.Memberships.AsNoTracking()
            .Where(membership => membership.UserId == userId)
            .Join(db.Organizations, membership => membership.OrganizationId, organization => organization.Id, (membership, organization) => new { organization.Id, organization.Name, membership.Role, membership.JoinedAt })
            .ToListAsync(cancellationToken);
        var memberships = joined
            .OrderBy(row => row.JoinedAt).ThenBy(row => row.Id)
            .Select(row => new ExportedMembership(row.Id, row.Name, row.Role, row.JoinedAt))
            .ToList();
        // Names, scopes and dates; never the secret's hash.
        var keys = await db.ApiKeys.AsNoTracking()
            .Where(key => key.OwnerId == userId)
            .OrderBy(key => key.CreatedAt)
            .Select(key => new ExportedApiKey(key.Id, key.Name, key.Scopes, key.CreatedAt, key.ExpiresAt, key.RevokedAt, key.LastUsedAt))
            .ToListAsync(cancellationToken);
        var deletion = await db.AccountDeletions.AsNoTracking().FirstOrDefaultAsync(deletion => deletion.UserId == userId, cancellationToken);
        await archive.WriteJsonAsync(
            "account.json",
            new AccountExport(
                FormatVersion,
                time.GetUtcNow(),
                userId,
                user.FindFirstValue(ClaimTypes.Email) ?? user.FindFirstValue("email"),
                profile is null ? null : new ProfileResponse(profile.DisplayName, profile.TimeZone, profile.Locale, profile.Theme),
                memberships,
                keys,
                deletion?.ScheduledFor),
            cancellationToken);

        foreach (var membership in memberships)
        {
            await using var scope = scopes.CreateAsyncScope();
            scope.ServiceProvider.GetRequiredService<TenantContext>().Enter(membership.OrganizationId);
            var tenantDb = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            foreach (var entity in TenantOwnedTypes(tenantDb).Where(entity => entity.FindProperty(OwnerProperty) is not null))
            {
                await WriteTableAsync(entity, tenantDb, archive, $"organizations/{membership.OrganizationId}/{entity.ClrType.Name}.json", userId, cancellationToken);
            }
        }

        await using (var scope = scopes.CreateAsyncScope())
        {
            foreach (var data in scope.ServiceProvider.GetServices<IAccountData>())
            {
                await data.ExportAsync(userId, archive, cancellationToken);
            }
        }
    }

    /// <summary>Every entity an organization owns, in a stable order.</summary>
    internal static IEnumerable<IEntityType> TenantOwnedTypes(AppDbContext context) =>
        context.Model.GetEntityTypes()
            .Where(entity => typeof(ITenantOwned).IsAssignableFrom(entity.ClrType))
            .OrderBy(entity => entity.ClrType.Name, StringComparer.Ordinal);

    private static Task WriteTableAsync(IEntityType entity, AppDbContext context, ExportArchive archive, string path, string? ownerId, CancellationToken cancellationToken) =>
        (Task)_writeTable.MakeGenericMethod(entity.ClrType).Invoke(null, [context, archive, path, ownerId, cancellationToken])!;

    /// <summary>
    /// The scope's organization's rows of one table, as stored, written while they are read. Rows that
    /// are soft-deleted stay out: to the organization they are gone.
    /// </summary>
    private static Task WriteRowsAsync<TEntity>(AppDbContext context, ExportArchive archive, string path, string? ownerId, CancellationToken cancellationToken)
        where TEntity : class
    {
        var rows = context.Set<TEntity>().AsNoTracking();
        if (ownerId is not null)
        {
            rows = rows.Where(row => EF.Property<string>(row, OwnerProperty) == ownerId);
        }

        return archive.WriteJsonAsync(path, rows.AsAsyncEnumerable(), cancellationToken);
    }
}

public sealed record ExportedInvitation(string Email, string Role, string InvitedBy, DateTimeOffset CreatedAt, DateTimeOffset ExpiresAt, DateTimeOffset? AcceptedAt, string? AcceptedBy);

/// <summary><c>organization.json</c> in an organization's export.</summary>
internal sealed record OrganizationExport(
    int FormatVersion,
    DateTimeOffset ExportedAt,
    string ExportedBy,
    Guid Id,
    string Name,
    bool Personal,
    DateTimeOffset CreatedAt,
    TenantSettings Settings,
    IReadOnlyList<MemberResponse> Members,
    IReadOnlyList<ExportedInvitation> Invitations);

public sealed record ExportedMembership(Guid OrganizationId, string Name, string Role, DateTimeOffset JoinedAt);

public sealed record ExportedApiKey(Guid Id, string Name, string[] Scopes, DateTimeOffset CreatedAt, DateTimeOffset ExpiresAt, DateTimeOffset? RevokedAt, DateTimeOffset? LastUsedAt);

/// <summary><c>account.json</c> in a personal export.</summary>
internal sealed record AccountExport(
    int FormatVersion,
    DateTimeOffset ExportedAt,
    string Id,
    string? Email,
    ProfileResponse? Profile,
    IReadOnlyList<ExportedMembership> Organizations,
    IReadOnlyList<ExportedApiKey> ApiKeys,
    DateTimeOffset? DeletionScheduledFor);

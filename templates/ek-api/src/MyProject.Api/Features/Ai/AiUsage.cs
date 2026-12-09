#if (UseAuth)
using System.Security.Claims;
#endif
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace MyProject.Api.Features.Ai;

/// <summary>
/// One call to a model: who made it, which model answered, the tokens it reported and what they cost.
/// Rows are only added, never changed, so the limits and the bill read the same history.
/// </summary>
internal sealed class AiUsageRecord
{
    public const int OperationMaxLength = 30;
    public const int ModelMaxLength = 100;

    public Guid Id { get; init; }

    /// <summary>The organization the call was made for, or null without organizations.</summary>
    public Guid? OrganizationId { get; init; }

    /// <summary>The user who made it, or null for anonymous callers and background work.</summary>
    public string? UserId { get; init; }

    /// <summary>What the call was for, from <see cref="AiOperations"/>.</summary>
    public required string Operation { get; init; }

    /// <summary>The model the provider says answered, which can be more exact than the one asked for.</summary>
    public required string Model { get; init; }

    public long InputTokens { get; init; }

    public long OutputTokens { get; init; }

    /// <summary>
    /// What it cost in millionths of the price currency. Whole numbers add up exactly on every
    /// database, which money in floating point never does.
    /// </summary>
    public long CostMicros { get; init; }

    /// <summary>The provider reported no usage (a stream cut short, a server that does not count), so the tokens are estimated from the text.</summary>
    public bool Estimated { get; init; }

    public DateTimeOffset CreatedAt { get; init; }
}

/// <summary>What calls are for. Add one when a new feature calls a model, so the usage report tells them apart.</summary>
internal static class AiOperations
{
    public const string Chat = "chat";
    public const string Summary = "summary";
#if (UseRag)
    public const string Answer = "answer";
    public const string Embedding = "embedding";
#endif
}

/// <summary>The usage table. A context of its own, with its own migrations (see <see cref="ModuleDatabase"/>).</summary>
internal sealed class AiDbContext(DbContextOptions<AiDbContext> options) : DbContext(options)
{
    public const string HistoryTable = "__EFMigrationsHistory_Ai";

    public DbSet<AiUsageRecord> Usage => Set<AiUsageRecord>();
#if (UseSqlite)

    protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder)
    {
        configurationBuilder.Properties<DateTimeOffset>().HaveConversion<UtcTicksConverter>();
    }
#endif

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<AiUsageRecord>(usage =>
        {
            usage.ToTable("AiUsage");
            usage.Property(item => item.Id).ValueGeneratedNever();
            usage.Property(item => item.UserId).HasMaxLength(450);
            usage.Property(item => item.Operation).HasMaxLength(AiUsageRecord.OperationMaxLength);
            usage.Property(item => item.Model).HasMaxLength(AiUsageRecord.ModelMaxLength);
            // One index per question the limits ask: a user's day, an organization's month, the app's month.
            usage.HasIndex(item => new { item.UserId, item.CreatedAt });
            usage.HasIndex(item => new { item.OrganizationId, item.CreatedAt });
            usage.HasIndex(item => item.CreatedAt);
        });
    }
}

internal sealed class AiDbContextFactory()
    : ModuleDbContextFactory<AiDbContext>(AiDbContext.HistoryTable, options => new AiDbContext(options));

/// <summary>
/// Who a model call is counted against, and what for. In a request it is the signed-in user (and the
/// organization the request works in); background work names its owner with <see cref="Use"/> first.
/// </summary>
#if (UseAuth && UseTenancy)
internal sealed class AiCaller(IHttpContextAccessor http, ITenantContext tenant)
#elif (UseAuth)
internal sealed class AiCaller(IHttpContextAccessor http)
#else
internal sealed class AiCaller
#endif
{
    private (string? UserId, Guid? OrganizationId)? _set;

#if (UseAuth)
    public string? UserId => _set is { } set ? set.UserId : http.HttpContext?.User.FindFirstValue(ClaimTypes.NameIdentifier);
#else
    public string? UserId => _set?.UserId;
#endif

#if (UseTenancy)
    public Guid? OrganizationId => _set is { } set ? set.OrganizationId : tenant.OrganizationId;
#else
    public Guid? OrganizationId => _set?.OrganizationId;
#endif

    /// <summary>What this scope's calls are for, from <see cref="AiOperations"/>; chat unless an endpoint says otherwise.</summary>
    public string Operation { get; set; } = AiOperations.Chat;

    /// <summary>Counts this scope's calls against <paramref name="userId"/> and <paramref name="organizationId"/>.</summary>
    public void Use(string? userId, Guid? organizationId) => _set = (userId, organizationId);
}

/// <summary>A limit stands in the way of a call. Endpoints answer it with 429 (see <see cref="AiProblems"/>).</summary>
internal sealed class AiLimitExceededException(string limit, DateTimeOffset resetsAt)
    : Exception($"The AI limit '{limit}' is reached until {resetsAt:O}.")
{
    public string Limit { get; } = limit;

    public DateTimeOffset ResetsAt { get; } = resetsAt;
}

/// <summary>Names of the limits, as a 429 answer and the usage report give them.</summary>
internal static class AiLimitNames
{
    public const string UserDaily = "user-daily-tokens";
#if (UseTenancy)
    public const string OrganizationMonthly = "organization-monthly-tokens";
#endif
    public const string MonthlyBudget = "monthly-budget";
}

/// <summary>
/// Checks the limits before a call and records what the call used after it. Every call to a model
/// goes through it, because <see cref="MeteredChatClient"/> wraps the app's <c>IChatClient</c>.
/// </summary>
/// <remarks>
/// The check reads usage already recorded, so calls running at the same moment can each pass it and
/// go over a limit together, by at most their <see cref="AiOptions.MaxOutputTokens"/> each. The
/// limits are a budget, not a hard quota; keep them below what you can afford.
/// </remarks>
internal sealed partial class AiUsageMeter(AiDbContext db, AiCaller caller, IOptions<AiOptions> options, TimeProvider time, ILogger<AiUsageMeter> logger)
{
    /// <summary>What the last call recorded in this scope used: the usage an endpoint returns with the answer.</summary>
    public AiUsageSummary? LastRecorded { get; private set; }

    /// <summary>Throws <see cref="AiLimitExceededException"/> when the caller, their organization or the app has used up a limit.</summary>
    public async Task EnsureAllowedAsync(CancellationToken cancellationToken)
    {
        var limits = options.Value.Limits;
        var now = time.GetUtcNow();
        var (day, month) = (DayStart(now), MonthStart(now));
        if (limits.TokensPerUserPerDay > 0 && caller.UserId is { } userId
            && await TokensAsync(db.Usage.Where(item => item.UserId == userId && item.CreatedAt >= day), cancellationToken) >= limits.TokensPerUserPerDay)
        {
            throw new AiLimitExceededException(AiLimitNames.UserDaily, day.AddDays(1));
        }
#if (UseTenancy)

        if (limits.TokensPerOrganizationPerMonth > 0 && caller.OrganizationId is { } organizationId
            && await TokensAsync(db.Usage.Where(item => item.OrganizationId == organizationId && item.CreatedAt >= month), cancellationToken) >= limits.TokensPerOrganizationPerMonth)
        {
            throw new AiLimitExceededException(AiLimitNames.OrganizationMonthly, month.AddMonths(1));
        }
#endif

        if (limits.MonthlyBudget > 0
            && await db.Usage.Where(item => item.CreatedAt >= month).SumAsync(item => item.CostMicros, cancellationToken) >= ToMicros(limits.MonthlyBudget))
        {
            throw new AiLimitExceededException(AiLimitNames.MonthlyBudget, month.AddMonths(1));
        }
    }

    /// <summary>Records a call that happened, priced from <see cref="AiOptions.Prices"/>, for <paramref name="operation"/> or else the caller's.</summary>
    public async Task<AiUsageSummary> RecordAsync(string model, long inputTokens, long outputTokens, bool estimated, string? operation = null)
    {
        var record = new AiUsageRecord
        {
            Id = Guid.CreateVersion7(time.GetUtcNow()),
            OrganizationId = caller.OrganizationId,
            UserId = caller.UserId,
            Operation = operation ?? caller.Operation,
            Model = model.Length > AiUsageRecord.ModelMaxLength ? model[..AiUsageRecord.ModelMaxLength] : model,
            InputTokens = inputTokens,
            OutputTokens = outputTokens,
            CostMicros = CostMicros(model, inputTokens, outputTokens),
            Estimated = estimated,
            CreatedAt = time.GetUtcNow(),
        };
        db.Usage.Add(record);
        // Recorded even when the caller has gone: the provider charged for the call either way.
        await db.SaveChangesAsync(CancellationToken.None);
        db.Entry(record).State = EntityState.Detached;
        LastRecorded = new AiUsageSummary(record.Model, record.InputTokens, record.OutputTokens, FromMicros(record.CostMicros), record.Estimated);
        return LastRecorded;
    }

    /// <summary>The caller's use today and the app's this month, against the limits.</summary>
    public async Task<AiUsageReport> ReportAsync(CancellationToken cancellationToken)
    {
        var limits = options.Value.Limits;
        var now = time.GetUtcNow();
        var (day, month) = (DayStart(now), MonthStart(now));
        var userId = caller.UserId;
        long? today = userId is null ? null : await TokensAsync(db.Usage.Where(item => item.UserId == userId && item.CreatedAt >= day), cancellationToken);
#if (UseTenancy)
        var organizationId = caller.OrganizationId;
        long? organizationMonth = organizationId is null ? null : await TokensAsync(db.Usage.Where(item => item.OrganizationId == organizationId && item.CreatedAt >= month), cancellationToken);
#endif
        var spent = await db.Usage.Where(item => item.CreatedAt >= month).SumAsync(item => item.CostMicros, cancellationToken);
        return new AiUsageReport(
            today,
            NullIfOff(limits.TokensPerUserPerDay),
#if (UseTenancy)
            organizationMonth,
            NullIfOff(limits.TokensPerOrganizationPerMonth),
#endif
            FromMicros(spent),
            limits.MonthlyBudget > 0 ? limits.MonthlyBudget : null);
    }

    /// <summary>What a call cost, in millionths of the price currency; 0 for a model without a price.</summary>
    public long CostMicros(string model, long inputTokens, long outputTokens)
    {
        if (AiPricing.CostMicros(options.Value.Prices, model, inputTokens, outputTokens) is { } cost)
        {
            return cost;
        }

        LogNoPrice(logger, model);
        return 0;
    }

    public static DateTimeOffset DayStart(DateTimeOffset now) => new(now.UtcDateTime.Date, TimeSpan.Zero);

    public static DateTimeOffset MonthStart(DateTimeOffset now) => new(now.UtcDateTime.Year, now.UtcDateTime.Month, 1, 0, 0, 0, TimeSpan.Zero);

    public static long ToMicros(decimal amount) => (long)Math.Round(amount * 1_000_000m, MidpointRounding.AwayFromZero);

    public static decimal FromMicros(long micros) => micros / 1_000_000m;

    private static long? NullIfOff(long limit) => limit > 0 ? limit : null;

    private static Task<long> TokensAsync(IQueryable<AiUsageRecord> usage, CancellationToken cancellationToken) =>
        usage.SumAsync(item => item.InputTokens + item.OutputTokens, cancellationToken);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Model {Model} has no price in Ai:Prices; its calls are recorded at no cost")]
    private static partial void LogNoPrice(ILogger logger, string model);
}

/// <summary>Prices calls from <see cref="AiOptions.Prices"/>.</summary>
internal static class AiPricing
{
    /// <summary>
    /// Millionths of the price currency: tokens times the price per million tokens, which needs no
    /// division. Null when <paramref name="model"/> has no price.
    /// </summary>
    public static long? CostMicros(IReadOnlyDictionary<string, AiModelPrice> prices, string model, long inputTokens, long outputTokens)
    {
        if (!prices.TryGetValue(model, out var price) && !TryFindByPrefix(prices, model, out price))
        {
            return null;
        }

        return (long)Math.Round((inputTokens * price.InputPerMillion) + (outputTokens * price.OutputPerMillion), MidpointRounding.AwayFromZero);
    }

    /// <summary>Providers answer with dated model ids ("chat-model-2025-08-07"): the price of "chat-model" applies.</summary>
    private static bool TryFindByPrefix(IReadOnlyDictionary<string, AiModelPrice> prices, string model, out AiModelPrice price)
    {
        var match = prices
            .Where(entry => model.StartsWith(entry.Key + "-", StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(entry => entry.Key.Length)
            .Select(entry => entry.Value)
            .FirstOrDefault();
        price = match ?? new AiModelPrice();
        return match is not null;
    }
}

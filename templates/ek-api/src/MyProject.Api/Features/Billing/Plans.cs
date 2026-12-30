using System.ComponentModel.DataAnnotations;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Options;

namespace MyProject.Api.Features.Billing;

/// <summary>
/// What a plan can include. A plan lists the features it grants; code asks
/// <see cref="Entitlements.HasAsync"/> or gates an endpoint with
/// <see cref="EntitlementEndpoints.RequireEntitlement{TBuilder}"/>. Add a name here before a plan uses it:
/// a name no code knows fails at startup, so a typo in configuration cannot quietly grant nothing.
/// </summary>
internal static class PlanFeatures
{
#if (UseNotes)
    /// <summary><c>GET /notes/export</c>.</summary>
    public const string NoteExport = "note-export";
#if (UseAi)

    /// <summary>Every endpoint that calls a model: chat, summaries and questions over notes.</summary>
    public const string Ai = "ai";

    public static readonly string[] All = [NoteExport, Ai];
#else

    public static readonly string[] All = [NoteExport];
#endif
#else
    // Name what a plan can include here, for example: public const string Exports = "exports";

    public static readonly string[] All = [];
#endif
}

/// <summary>
/// What a plan can limit. A plan without a limit for a meter allows any amount of it. Add a name
/// here, and to <see cref="Monthly"/> when it counts per calendar month, before a plan uses it.
/// </summary>
internal static class Meters
{
#if (UseNotes)
    /// <summary>Notes created in a calendar month (UTC), imports included. Deleting a note does not give it back.</summary>
    public const string Notes = "notes";

#endif
    /// <summary>Members at once, pending invitations included.</summary>
    public const string Members = "members";

#if (UseNotes)
    public static readonly string[] All = [Notes, Members];
#else
    public static readonly string[] All = [Members];
#endif

    /// <summary>
    /// Meters counted per calendar month in <see cref="UsageCounter"/>. The others are counted from the
    /// data itself, each by its own <see cref="ICountedMeter"/>.
    /// </summary>
#if (UseNotes)
    public static readonly string[] Monthly = [Notes];
#else
    public static readonly string[] Monthly = [];
#endif
}

/// <summary>
/// Counts a meter that is not monthly from the data itself (members, courses, stored bytes), for the
/// billing page and for limit checks. Every meter outside <see cref="Meters.Monthly"/> needs one:
/// register it with <c>services.AddScoped&lt;ICountedMeter, YourMeter&gt;()</c>.
/// </summary>
internal interface ICountedMeter
{
    /// <summary>The meter, one of <see cref="Meters.All"/>.</summary>
    string Meter { get; }

    Task<long> CountAsync(Guid organizationId, CancellationToken cancellationToken);
}

/// <summary><see cref="Meters.Members"/>: members, and invitations still open.</summary>
internal sealed class MemberSeats(AppDbContext db, TimeProvider time) : ICountedMeter
{
    public string Meter => Meters.Members;

    public Task<long> CountAsync(Guid organizationId, CancellationToken cancellationToken) =>
        BillingEndpoints.SeatsUsedAsync(db, organizationId, time.GetUtcNow(), cancellationToken);
}

/// <summary>Plans and billing, bound from the <c>Billing</c> section.</summary>
internal sealed partial class BillingOptions
{
    public const string SectionName = "Billing";

    /// <summary>The plan of every organization that has no subscription, or whose subscription ended.</summary>
    [Required]
    public string DefaultPlan { get; set; } = "free";

    /// <summary>The plans, by id. Ids are lower case letters, digits and dashes, and are stored with each subscription: never rename one in use.</summary>
    public Dictionary<string, PlanOptions> Plans { get; set; } = new(StringComparer.Ordinal);
#if (UseStripe)

    public StripeOptions Stripe { get; set; } = new();
#elif (UseIyzico)

    public IyzicoOptions Iyzico { get; set; } = new();
#endif

    /// <summary>Whether the plans make sense together. <paramref name="error"/> says what does not.</summary>
    public static bool AreValid(BillingOptions options, out string error)
    {
        error = "";
        if (!options.Plans.ContainsKey(options.DefaultPlan))
        {
            error = $"Billing:DefaultPlan '{options.DefaultPlan}' is not one of Billing:Plans.";
            return false;
        }

        foreach (var (id, plan) in options.Plans)
        {
            if (!PlanIdPattern().IsMatch(id))
            {
                error = $"Plan id '{id}' must be lower case letters, digits and dashes.";
            }
            else if (string.IsNullOrWhiteSpace(plan.Name))
            {
                error = $"Plan '{id}' needs a Name.";
            }
            else if (plan.Features.FirstOrDefault(feature => !PlanFeatures.All.Contains(feature, StringComparer.Ordinal)) is { } feature)
            {
                error = $"Plan '{id}' lists the unknown feature '{feature}'. Known: {string.Join(", ", PlanFeatures.All)}.";
            }
            else if (plan.Limits.FirstOrDefault(limit => !Meters.All.Contains(limit.Key, StringComparer.Ordinal) || limit.Value < 0) is { Key: not null } limit)
            {
                error = $"Plan '{id}' has the unknown or negative limit '{limit.Key}'. Known: {string.Join(", ", Meters.All)}.";
            }
#if (UseStripe)
            else if (plan.StripePriceId is { Length: > 0 } price && options.Plans.Count(other => other.Value.StripePriceId == price) > 1)
            {
                error = $"Stripe price '{price}' belongs to more than one plan.";
            }
#elif (UseIyzico)
            else if (plan.IyzicoPricingPlanReferenceCode is { Length: > 0 } code && options.Plans.Count(other => other.Value.IyzicoPricingPlanReferenceCode == code) > 1)
            {
                error = $"iyzico pricing plan '{code}' belongs to more than one plan.";
            }
#endif

            if (error.Length > 0)
            {
                return false;
            }
        }

        return true;
    }

    [GeneratedRegex("^[a-z0-9]+(-[a-z0-9]+)*$")]
    private static partial Regex PlanIdPattern();
}

internal sealed class PlanOptions
{
    /// <summary>The name customers see.</summary>
    public string Name { get; set; } = "";

    /// <summary>Names from <see cref="PlanFeatures"/>.</summary>
    public string[] Features { get; set; } = [];

    /// <summary>Limits by name from <see cref="Meters"/>. A meter left out has no limit.</summary>
    public Dictionary<string, long> Limits { get; set; } = new(StringComparer.Ordinal);
#if (UseStripe)

    /// <summary>The Stripe price (<c>price_…</c>) customers pay for this plan. Without one the plan cannot be bought, only assigned.</summary>
    public string? StripePriceId { get; set; }
#elif (UseIyzico)

    /// <summary>The iyzico pricing plan's reference code. Without one the plan cannot be bought, only assigned.</summary>
    public string? IyzicoPricingPlanReferenceCode { get; set; }
#endif
}

/// <summary>A plan as code and clients see it.</summary>
/// <param name="Id">The plan's id, such as "pro".</param>
/// <param name="Name">The name customers see.</param>
/// <param name="Features">What it includes, from <see cref="PlanFeatures"/>.</param>
/// <param name="Limits">How much of each meter it allows; a meter left out has no limit.</param>
/// <param name="Purchasable">Whether an organization can subscribe to it through checkout.</param>
internal sealed record Plan(string Id, string Name, IReadOnlyList<string> Features, IReadOnlyDictionary<string, long> Limits, bool Purchasable)
{
    public bool Includes(string feature) => Features.Contains(feature, StringComparer.Ordinal);

    public long? LimitFor(string meter) => Limits.TryGetValue(meter, out var limit) ? limit : null;
}

/// <summary>The configured plans. Plans live in configuration, next to the code that enforces them, not in the database.</summary>
internal sealed class PlanCatalog(IOptionsMonitor<BillingOptions> options)
{
    public IReadOnlyList<Plan> All => [.. options.CurrentValue.Plans.Select(plan => ToPlan(plan.Key, plan.Value))];

    public Plan Default => Find(options.CurrentValue.DefaultPlan)!;

    public Plan? Find(string? id) =>
        id is not null && options.CurrentValue.Plans.TryGetValue(id, out var plan) ? ToPlan(id, plan) : null;
#if (UseStripe)

    /// <summary>The plan a Stripe price buys, or null for a price no plan names.</summary>
    public Plan? ForPrice(string? priceId) =>
        priceId is null ? null : All.FirstOrDefault(plan => PriceFor(plan) == priceId);

    public string? PriceFor(Plan plan) =>
        options.CurrentValue.Plans.TryGetValue(plan.Id, out var settings) ? NullIfEmpty(settings.StripePriceId) : null;
#elif (UseIyzico)

    /// <summary>The plan an iyzico pricing plan buys, or null for one no plan names.</summary>
    public Plan? ForPrice(string? pricingPlanReferenceCode) =>
        pricingPlanReferenceCode is null ? null : All.FirstOrDefault(plan => PriceFor(plan) == pricingPlanReferenceCode);

    public string? PriceFor(Plan plan) =>
        options.CurrentValue.Plans.TryGetValue(plan.Id, out var settings) ? NullIfEmpty(settings.IyzicoPricingPlanReferenceCode) : null;
#endif

#if (UseStripe)
    private static Plan ToPlan(string id, PlanOptions plan) =>
        new(id, plan.Name, plan.Features, plan.Limits, Purchasable: !string.IsNullOrEmpty(plan.StripePriceId));

    private static string? NullIfEmpty(string? value) => string.IsNullOrEmpty(value) ? null : value;
#elif (UseIyzico)
    private static Plan ToPlan(string id, PlanOptions plan) =>
        new(id, plan.Name, plan.Features, plan.Limits, Purchasable: !string.IsNullOrEmpty(plan.IyzicoPricingPlanReferenceCode));

    private static string? NullIfEmpty(string? value) => string.IsNullOrEmpty(value) ? null : value;
#else
    private static Plan ToPlan(string id, PlanOptions plan) =>
        new(id, plan.Name, plan.Features, plan.Limits, Purchasable: false);
#endif
}

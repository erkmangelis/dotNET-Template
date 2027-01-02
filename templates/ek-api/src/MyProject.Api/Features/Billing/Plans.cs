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

    /// <summary>The ISO 4217 code of the currency every plan's <see cref="PlanOptions.MonthlyPrice"/> is in, such as USD or EUR.</summary>
    [Required]
    [RegularExpression("^[A-Z]{3}$")]
    public string Currency { get; set; } = "USD";
#if (UseStripe)

    public StripeOptions Stripe { get; set; } = new();
#elif (UseIyzico)

    public IyzicoOptions Iyzico { get; set; } = new();
#elif (UseSimulatedBilling)

    public SimulatedBillingOptions Simulated { get; set; } = new();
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
            else if (plan.MonthlyPrice is < 0 or > PlanOptions.MaxPrice)
            {
                error = $"Plan '{id}' has a MonthlyPrice outside 0 to {PlanOptions.MaxPrice}.";
            }
            else if (plan.PerMember && plan.MonthlyPrice is null)
            {
                error = $"Plan '{id}' is priced PerMember but has no MonthlyPrice.";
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

    public const decimal MaxPrice = 1_000_000m;

    /// <summary>
    /// What the plan costs a month, in <see cref="BillingOptions.Currency"/>, for a pricing page. Null for a
    /// plan with no listed price, such as one a platform admin assigns.
#if (UseSimulatedBilling)
    /// A plan with a price above zero can be bought, and the simulated provider charges this amount.
#elif (UseBillingProvider)
    /// The provider's own price is what customers pay: keep the two the same.
#endif
    /// </summary>
    public decimal? MonthlyPrice { get; set; }

    /// <summary>Whether <see cref="MonthlyPrice"/> is for each member (<see cref="Meters.Members"/>) rather than for the organization.</summary>
    public bool PerMember { get; set; }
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
/// <param name="Price">What it costs a month, or null for a plan with no listed price.</param>
internal sealed record Plan(string Id, string Name, IReadOnlyList<string> Features, IReadOnlyDictionary<string, long> Limits, bool Purchasable, PlanPrice? Price = null)
{
    public bool Includes(string feature) => Features.Contains(feature, StringComparer.Ordinal);

    public long? LimitFor(string meter) => Limits.TryGetValue(meter, out var limit) ? limit : null;
}

/// <summary>What a plan costs a month.</summary>
/// <param name="Amount">In <paramref name="Currency"/>, in major units (9.99 is nine dollars ninety-nine).</param>
/// <param name="Currency">The ISO 4217 code, such as USD.</param>
/// <param name="PerMember">Whether the amount is for each member rather than for the organization.</param>
internal sealed record PlanPrice(decimal Amount, string Currency, bool PerMember)
{
    /// <summary>What an organization with <paramref name="members"/> members pays a month (at least one member is billed).</summary>
    public decimal For(long members) => PerMember ? Amount * Math.Max(1, members) : Amount;
}

/// <summary>The configured plans. Plans live in configuration, next to the code that enforces them, not in the database.</summary>
internal sealed class PlanCatalog(IOptionsMonitor<BillingOptions> options)
{
    public IReadOnlyList<Plan> All => [.. options.CurrentValue.Plans.Select(plan => ToPlan(plan.Key, plan.Value, options.CurrentValue.Currency))];

    public Plan Default => Find(options.CurrentValue.DefaultPlan)!;

    public Plan? Find(string? id) =>
        id is not null && options.CurrentValue.Plans.TryGetValue(id, out var plan) ? ToPlan(id, plan, options.CurrentValue.Currency) : null;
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
#elif (UseSimulatedBilling)

    /// <summary>The plan the simulated provider's "price" names: its price is the plan id itself.</summary>
    public Plan? ForPrice(string? price) => Find(price) is { Purchasable: true } plan ? plan : null;

    public string? PriceFor(Plan plan) => ForPrice(plan.Id)?.Id;
#endif

#if (UseStripe)
    private static Plan ToPlan(string id, PlanOptions plan, string currency) =>
        new(id, plan.Name, plan.Features, plan.Limits, Purchasable: !string.IsNullOrEmpty(plan.StripePriceId), PriceOf(plan, currency));

    private static string? NullIfEmpty(string? value) => string.IsNullOrEmpty(value) ? null : value;
#elif (UseIyzico)
    private static Plan ToPlan(string id, PlanOptions plan, string currency) =>
        new(id, plan.Name, plan.Features, plan.Limits, Purchasable: !string.IsNullOrEmpty(plan.IyzicoPricingPlanReferenceCode), PriceOf(plan, currency));

    private static string? NullIfEmpty(string? value) => string.IsNullOrEmpty(value) ? null : value;
#elif (UseSimulatedBilling)
    // The simulated provider sells every plan with a price above zero; a free plan is the default, not a purchase.
    private static Plan ToPlan(string id, PlanOptions plan, string currency) =>
        new(id, plan.Name, plan.Features, plan.Limits, Purchasable: plan.MonthlyPrice > 0, PriceOf(plan, currency));
#else
    private static Plan ToPlan(string id, PlanOptions plan, string currency) =>
        new(id, plan.Name, plan.Features, plan.Limits, Purchasable: false, PriceOf(plan, currency));
#endif

    private static PlanPrice? PriceOf(PlanOptions plan, string currency) =>
        plan.MonthlyPrice is { } amount ? new PlanPrice(amount, currency, plan.PerMember) : null;
}

namespace Ekin.Cli;

/// <summary>
/// Which option changes <c>ek update --set</c> makes by merge, and what it says about the rest.
/// Turning an option on adds code, settings and new tables, which a three-way merge brings in like a
/// template update. Turning one off, or swapping a value that decides where data lives or who the
/// users are, can strand data the app already holds, so those are explained, not merged.
/// </summary>
public static class OptionChanges
{
    /// <summary>Options whose value says how the whole project is cut or where its data lives: never changed by merge.</summary>
    private static readonly Dictionary<string, string> Structural = new(StringComparer.Ordinal)
    {
        ["architecture"] = "moves every feature into other projects and folders; a merge would leave two copies of each.",
        ["tenancy"] = "gives every row an organization (or a database of its own), and the rows you already have belong to none yet.",
        ["transport"] = "changes how every client talks to the server.",
    };

    /// <summary>Options that may go from one value that is on to another by merge: nothing stored depends on which one.</summary>
    private static readonly HashSet<string> Swappable = new(StringComparer.Ordinal) { "cache", "ai", "agents", "codec" };

    /// <summary>
    /// Null when <paramref name="option"/> may go from <paramref name="from"/> to <paramref name="to"/>
    /// by merge; otherwise why not and what to do instead.
    /// </summary>
    public static string? Refusal(CatalogOption option, string from, string to)
    {
        if (from == to)
        {
            return null;
        }

        var name = option.Name;
        if (name == ProjectUpdater.ExampleOption && to == ProjectUpdater.NoExample)
        {
            return $"--set {name}={to} takes the sample out: run 'ek remove-example' instead, which keeps your migrations.";
        }

        if (name == "agents")
        {
            return null;
        }

        if (Structural.TryGetValue(name, out var why))
        {
            return $"{name} cannot change after 'ek new': it {why} {ByHand(name, to)}";
        }

        var wasOff = IsOff(option, from);
        var isOff = IsOff(option, to);
        if (isOff)
        {
            return $"Turning {name} off ({from} to {to}) can take away code your app calls and tables that hold its data, so ek leaves it to you. {ByHand(name, to)}";
        }

        if (wasOff || Swappable.Contains(name))
        {
            return null;
        }

        var data = name switch
        {
            "db" => "Your data stays in the old database: move it with the tools of both databases, and see docs/database.md.",
            "auth" => "Accounts made the old way do not carry over: plan how people sign in again.",
            "billing" => "Subscriptions with the old provider stay there.",
            "jobs" => "Queued jobs of the old runner are not moved.",
            "fulltext" => "The old search index is not moved: rebuild it after the switch.",
            "messaging" => "Messages waiting in the old broker are not moved.",
            _ => "",
        };
        return $"Switching {name} from {from} to {to} changes where the app keeps what it already stored. {data} {ByHand(name, to)}".Replace("  ", " ", StringComparison.Ordinal);
    }

    /// <summary>Off is the default of a bool or the 'none' choice.</summary>
    public static bool IsOff(CatalogOption option, string value) => option.IsBool ? value == "false" : value == "none";

    private static string ByHand(string name, string value) =>
        $"To do it by hand, generate two scratch copies, as they are now and with the change (ek new --spec template-origin.json -o ../before; ek new --spec template-origin.json --{name} {value} -o ../after), compare them, and carry over what you need; add a migration for your data rather than replacing your migrations. See docs/upgrading.md.";

    /// <summary>The guide in a generated project that explains an option, if it has one.</summary>
    public static string? Guide(string option) => option switch
    {
        "auth" => "docs/account-security.md",
        "db" => "docs/database.md",
        "jobs" => "docs/background-work.md",
        "storage" => "docs/files.md",
        "documents" => "docs/documents.md",
        "realtime" => "docs/realtime.md",
        "notifications" => "docs/notifications.md",
        "webhooks" => "docs/webhooks.md",
        "messaging" => "docs/messaging.md",
        "billing" => "docs/billing.md",
        "fulltext" => "docs/search.md",
        "geo" => "docs/geospatial.md",
        "timeseries" => "docs/time-series.md",
        "docstore" => "docs/document-store.md",
        "ai" or "rag" => "docs/ai.md",
        "grpc" => "docs/grpc.md",
        "graphql" => "docs/graphql.md",
        "cache" => "docs/caching.md",
        "monitoring" => "docs/monitoring.md",
        "worker" => "docs/background-work.md",
        "media" => "docs/media.md",
        "web" => "docs/web.md",
        "aspire" => "docs/aspire.md",
        "helm" => "docs/kubernetes.md",
        "iac" => "docs/infrastructure.md",
        "presence" => "docs/rooms.md",
        "codec" => "docs/protocol.md",
        _ => null,
    };

    /// <summary>The migration name for turning options on: EnableStorage, EnableStorageAndWebhooks.</summary>
    public static string MigrationName(IEnumerable<string> options) =>
        "Enable" + string.Join("And", options.Select(option => string.Concat(option.Split('-').Select(part => char.ToUpperInvariant(part[0]) + part[1..]))));
}

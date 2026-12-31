using System.Text.RegularExpressions;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.TemplateEngine.Authoring.TemplateVerifier;

namespace Ekin.Templates.Tests;

/// <summary>
/// Pins every generated file for each option combination, so any change to the output shows up
/// as a snapshot diff in review. After an intended change, run scripts/accept-snapshots.sh.
/// </summary>
public sealed partial class TemplateSnapshotTests
{
    /// <summary>
    /// The combinations that change code. <c>--agents</c> only adds or removes AGENTS.md and
    /// CLAUDE.md, so these use <c>claude</c> and the agents tests below cover the other two values.
    /// </summary>
    public static TheoryData<string, string, string> Combinations => new()
    {
        { "none", "none", "none" },
        { "none", "none", "smtp" },
        { "none", "postgres", "none" },
        { "none", "postgres", "smtp" },
        { "identity", "postgres", "none" },
        { "identity", "postgres", "smtp" },
        { "external", "postgres", "none" },
        { "external", "postgres", "smtp" },
        { "oidc", "postgres", "none" },
        { "oidc", "postgres", "smtp" },
        { "none", "sqlserver", "none" },
        { "identity", "sqlserver", "none" },
        { "oidc", "sqlserver", "none" },
        { "none", "sqlite", "none" },
        { "identity", "sqlite", "none" },
        { "oidc", "sqlite", "none" },
    };

    [Theory]
    [MemberData(nameof(Combinations))]
    public Task Generated_files_match_the_snapshot(string auth, string db, string email) =>
        VerifyAsync(Scenario(auth, db, email, "claude"), auth, db, email, "claude");

    /// <summary>The <c>--jobs</c> choices, on the databases and sign-in modes whose code they change.</summary>
    public static TheoryData<string, string, string> JobCombinations => new()
    {
        { "hosted", "none", "none" },
        { "hosted", "identity", "postgres" },
        { "hangfire", "none", "postgres" },
        { "hangfire", "identity", "postgres" },
        { "hangfire", "oidc", "sqlserver" },
        { "hangfire", "none", "sqlite" },
    };

    [Theory]
    [MemberData(nameof(JobCombinations))]
    public Task Job_choices_match_their_snapshots(string jobs, string auth, string db) =>
        VerifyAsync(Scenario(auth, db, "none", "claude", jobs), auth, db, "none", "claude", jobs);

    [Fact]
    public void Hangfire_without_a_database_generates_the_postgres_output()
    {
        // Hangfire stores jobs in the database, so --db none must give the same files as --db postgres.
        AssertSameFiles(
            SnapshotFiles(Scenario("none", "postgres", "none", "claude", "hangfire")),
            SnapshotFiles(Scenario("none", "none", "none", "claude", "hangfire")),
            "--jobs hangfire --db none");
    }

    [Fact]
    public Task Hangfire_without_a_database_matches_its_snapshot() =>
        VerifyAsync(Scenario("none", "none", "none", "claude", "hangfire"), "none", "none", "none", "claude", "hangfire");

    [Theory]
    [InlineData("none")]
    [InlineData("shared")]
    [InlineData("copilot")]
    [InlineData("all")]
    public Task Other_agent_choices_match_their_snapshots(string agents) =>
        VerifyAsync(Scenario("identity", "postgres", "smtp", agents), "identity", "postgres", "smtp", agents);

    [Theory]
    [InlineData("none")]
    [InlineData("shared")]
    [InlineData("copilot")]
    [InlineData("all")]
    public void Agent_choices_only_add_or_remove_the_agent_files(string agents)
    {
        var claude = SnapshotFiles(Scenario("identity", "postgres", "smtp", "claude"));
        var other = SnapshotFiles(Scenario("identity", "postgres", "smtp", agents));

        // Snapshot paths start with the output folder. template-origin.json records the choice itself.
        static bool IsAgentFile(string path) =>
            path == "ek-api/template-origin.json"
            || Path.GetFileName(path) is "AGENTS.md" or "CLAUDE.md" or "AgentGuidanceTests.cs"
            || path.StartsWith("ek-api/.ai/", StringComparison.Ordinal)
            || path.StartsWith("ek-api/.github/instructions/", StringComparison.Ordinal)
            || path == "ek-api/.github/copilot-instructions.md";
        AssertSameFiles(
            claude.Where(file => !IsAgentFile(file.Key)).ToDictionary(),
            other.Where(file => !IsAgentFile(file.Key)).ToDictionary(),
            $"--agents {agents}");
    }

    [Theory]
    [InlineData("shared", false, false)]
    [InlineData("claude", true, false)]
    [InlineData("copilot", false, true)]
    [InlineData("all", true, true)]
    public void Each_agent_choice_has_its_adapters_and_the_shared_guidance(string agents, bool claude, bool copilot)
    {
        var files = SnapshotFiles(Scenario("identity", "postgres", "smtp", agents));

        Assert.Contains("ek-api/AGENTS.md", files.Keys);
        Assert.Contains("ek-api/tests/AGENTS.md", files.Keys);
        Assert.Contains("ek-api/.ai/workflows/add-feature.md", files.Keys);
        Assert.Contains("ek-api/.ai/tasks/README.md", files.Keys);
        Assert.Equal(claude, files.ContainsKey("ek-api/CLAUDE.md"));
        Assert.Equal(copilot, files.ContainsKey("ek-api/.github/copilot-instructions.md"));
        Assert.Equal(copilot, files.ContainsKey("ek-api/.github/instructions/tests.instructions.md"));
    }

    [Fact]
    public void No_agent_guidance_leaves_no_agent_files()
    {
        var files = SnapshotFiles(Scenario("identity", "postgres", "smtp", "none"));

        Assert.DoesNotContain(files.Keys, path => path.EndsWith("AGENTS.md", StringComparison.Ordinal) || path.Contains("/.ai/", StringComparison.Ordinal));
    }

    [Fact]
    public void Copilot_path_instructions_in_the_template_repeat_their_AGENTS_md()
    {
        // The generated project's AgentGuidanceTests check the same on its output; this catches drift
        // in the template source first, for the areas no snapshot covers.
        var template = RepositoryPaths.Template;
        foreach (var file in Directory.GetFiles(Path.Combine(template, ".github", "instructions"), "*.instructions.md"))
        {
            var text = File.ReadAllText(file).ReplaceLineEndings("\n");
            var glob = text.Split('"')[1];
            var source = Path.Combine(template, glob.Replace("/**", "", StringComparison.Ordinal), "AGENTS.md");
            Assert.Equal(File.ReadAllText(source).ReplaceLineEndings("\n"), text[(text.IndexOf("---\n\n", 4, StringComparison.Ordinal) + 5)..]);
        }
    }

    [Fact]
    public Task Accounts_without_a_database_match_their_snapshot() =>
        VerifyAsync(Scenario("identity", "none", "none", "claude"), "identity", "none", "none", "claude");

    [Fact]
    public void Accounts_without_a_database_generate_the_postgres_output()
    {
        // Every --auth mode but none turns PostgreSQL on, so --db none must give the same files as --db postgres.
        AssertSameFiles(
            SnapshotFiles(Scenario("identity", "postgres", "none", "claude")),
            SnapshotFiles(Scenario("identity", "none", "none", "claude")),
            "--auth identity --db none");
    }

    /// <summary><c>--worker</c> (which means <c>--jobs hangfire</c>) and <c>--aspire</c>, alone and together.</summary>
    public static TheoryData<string, string, bool, bool> CompositionCombinations => new()
    {
        { "identity", "postgres", true, true },
        { "none", "sqlite", true, false },
        { "none", "none", false, true },
    };

    [Theory]
    [MemberData(nameof(CompositionCombinations))]
    public Task Worker_and_aspire_match_their_snapshots(string auth, string db, bool worker, bool aspire) =>
        VerifyAsync(
            Scenario(auth, db, "none", "claude") + (worker ? ".worker" : "") + (aspire ? ".aspire" : ""),
            auth, db, "none", "claude", "none", worker, aspire);

    /// <summary><c>--storage s3</c> (which needs a database) and <c>--documents</c>, on the code they change.</summary>
    public static TheoryData<string, string, string, bool> FileCombinations => new()
    {
        { "none", "postgres", "s3", false },
        { "none", "none", "s3", false },
        { "identity", "sqlite", "s3", true },
        { "oidc", "sqlserver", "s3", false },
        { "none", "none", "none", true },
    };

    [Theory]
    [MemberData(nameof(FileCombinations))]
    public Task Storage_and_documents_match_their_snapshots(string auth, string db, string storage, bool documents) =>
        VerifyAsync(
            Scenario(auth, db, "none", "claude") + (storage == "none" ? "" : $".storage-{storage}") + (documents ? ".documents" : ""),
            auth, db, "none", "claude", storage: storage, documents: documents);

    [Fact]
    public void Storage_without_a_database_generates_the_postgres_output()
    {
        // File records live in the database, so --db none must give the same files as --db postgres.
        AssertSameFiles(
            SnapshotFiles(Scenario("none", "postgres", "none", "claude") + ".storage-s3"),
            SnapshotFiles(Scenario("none", "none", "none", "claude") + ".storage-s3"),
            "--storage s3 --db none");
    }

    /// <summary><c>--realtime</c>, <c>--notifications</c> (which needs accounts) and <c>--webhooks</c> (which needs a database).</summary>
    public static TheoryData<string, string, bool, bool, bool> CommunicationCombinations => new()
    {
        { "none", "none", true, false, false },
        { "none", "sqlite", false, false, true },
        { "identity", "postgres", true, true, true },
        { "identity", "postgres", false, true, false },
        { "none", "none", false, true, false },
        { "oidc", "sqlserver", true, true, false },
    };

    [Theory]
    [MemberData(nameof(CommunicationCombinations))]
    public Task Realtime_notifications_and_webhooks_match_their_snapshots(string auth, string db, bool realtime, bool notifications, bool webhooks) =>
        VerifyAsync(
            Scenario(auth, db, "none", "claude") + (realtime ? ".realtime" : "") + (notifications ? ".notifications" : "") + (webhooks ? ".webhooks" : ""),
            auth, db, "none", "claude", realtime: realtime, notifications: notifications, webhooks: webhooks);

    [Fact]
    public void Notifications_without_accounts_generate_the_identity_output()
    {
        // Notifications belong to users, so --auth none --db none must give local accounts on PostgreSQL.
        AssertSameFiles(
            SnapshotFiles(Scenario("identity", "postgres", "none", "claude") + ".notifications"),
            SnapshotFiles(Scenario("none", "none", "none", "claude") + ".notifications"),
            "--notifications true --auth none --db none");
    }

    /// <summary><c>--cache</c> (memory or Redis) and <c>--monitoring</c>, alone and with the options they touch.</summary>
    public static TheoryData<string, string, string, bool, bool, bool> OperationsCombinations => new()
    {
        { "none", "none", "memory", false, false, false },
        { "none", "none", "redis", false, false, false },
        { "none", "none", "none", true, false, false },
        { "identity", "postgres", "redis", true, false, false },
        { "none", "postgres", "redis", true, true, true },
        { "oidc", "sqlite", "memory", true, false, false },
    };

    [Theory]
    [MemberData(nameof(OperationsCombinations))]
    public Task Cache_and_monitoring_match_their_snapshots(string auth, string db, string cache, bool monitoring, bool worker, bool aspire) =>
        VerifyAsync(
            Scenario(auth, db, "none", "claude") + (worker ? ".worker" : "") + (aspire ? ".aspire" : "")
                + (cache == "none" ? "" : $".cache-{cache}") + (monitoring ? ".monitoring" : ""),
            auth, db, "none", "claude", "none", worker, aspire: aspire, cache: cache, monitoring: monitoring);

    /// <summary><c>--architecture</c> (layered or modular) and <c>--messaging</c>, alone and with the options they touch.</summary>
    public static TheoryData<string, string, string, string, bool> ArchitectureCombinations => new()
    {
        { "none", "none", "layered", "none", false },
        { "none", "none", "modular", "none", false },
        { "identity", "postgres", "layered", "none", false },
        { "identity", "postgres", "modular", "none", false },
        { "none", "postgres", "compact", "rabbitmq", false },
        { "oidc", "postgres", "layered", "rabbitmq", true },
        { "identity", "sqlserver", "modular", "rabbitmq", false },
        { "none", "sqlite", "compact", "rabbitmq", false },
    };

    [Theory]
    [MemberData(nameof(ArchitectureCombinations))]
    public Task Architecture_and_messaging_match_their_snapshots(string auth, string db, string architecture, string messaging, bool worker) =>
        VerifyAsync(
            Scenario(auth, db, "none", "claude") + (worker ? ".worker" : "")
                + (architecture == "compact" ? "" : $".{architecture}") + (messaging == "none" ? "" : $".messaging-{messaging}"),
            auth, db, "none", "claude", "none", worker, architecture: architecture, messaging: messaging);

    /// <summary><c>--tenancy shared</c>, on each database and architecture, with the options whose code it changes.</summary>
    public static TheoryData<string, string, string, string, string, string> TenancyCombinations => new()
    {
        { "none", "none", "compact", "none", "none", "none" },
        { "identity", "postgres", "compact", "none", "none", "none" },
        { "identity", "postgres", "compact", "s3", "hosted", "memory" },
        { "oidc", "sqlserver", "layered", "none", "hangfire", "none" },
        { "identity", "sqlite", "modular", "s3", "none", "redis" },
    };

    [Theory]
    [MemberData(nameof(TenancyCombinations))]
    public Task Tenancy_matches_its_snapshots(string auth, string db, string architecture, string storage, string jobs, string cache) =>
        VerifyAsync(
            Scenario(auth, db, "none", "claude", jobs) + (architecture == "compact" ? "" : $".{architecture}")
                + (storage == "none" ? "" : $".storage-{storage}") + (cache == "none" ? "" : $".cache-{cache}") + ".tenancy-shared",
            auth, db, "none", "claude", jobs, architecture: architecture, storage: storage, cache: cache, tenancy: "shared");

    /// <summary><c>--tenancy database</c>, on each database, with the options whose code it changes (jobs, files).</summary>
    public static TheoryData<string, string, string, string, string, string> TenantDatabaseCombinations => new()
    {
        { "identity", "postgres", "compact", "s3", "hangfire", "memory" },
        { "oidc", "sqlserver", "layered", "none", "hangfire", "none" },
        { "identity", "sqlite", "modular", "s3", "hosted", "none" },
    };

    [Theory]
    [MemberData(nameof(TenantDatabaseCombinations))]
    public Task Tenant_databases_match_their_snapshots(string auth, string db, string architecture, string storage, string jobs, string cache) =>
        VerifyAsync(
            Scenario(auth, db, "none", "claude", jobs) + (architecture == "compact" ? "" : $".{architecture}")
                + (storage == "none" ? "" : $".storage-{storage}") + (cache == "none" ? "" : $".cache-{cache}") + ".tenancy-database",
            auth, db, "none", "claude", jobs, architecture: architecture, storage: storage, cache: cache, tenancy: "database");

    [Fact]
    public void Tenancy_without_accounts_generates_the_identity_output()
    {
        // Organizations are made of users, so --auth none --db none must give local accounts on PostgreSQL.
        AssertSameFiles(
            SnapshotFiles(Scenario("identity", "postgres", "none", "claude") + ".tenancy-shared"),
            SnapshotFiles(Scenario("none", "none", "none", "claude") + ".tenancy-shared"),
            "--tenancy shared --auth none --db none");
    }

    /// <summary><c>--billing</c>, each mode, with the tenancy, database and jobs code it changes.</summary>
    public static TheoryData<string, string, string, string, string> BillingCombinations => new()
    {
        { "stripe", "postgres", "compact", "hosted", "shared" },
        { "iyzico", "sqlite", "modular", "none", "database" },
        { "plans", "sqlserver", "layered", "hangfire", "shared" },
    };

    [Theory]
    [MemberData(nameof(BillingCombinations))]
    public Task Billing_matches_its_snapshots(string billing, string db, string architecture, string jobs, string tenancy) =>
        VerifyAsync(
            Scenario("identity", db, "none", "claude", jobs) + (architecture == "compact" ? "" : $".{architecture}")
                + $".tenancy-{tenancy}.billing-{billing}",
            "identity", db, "none", "claude", jobs, architecture: architecture, tenancy: tenancy, billing: billing);

    [Fact]
    public void Billing_without_tenancy_generates_the_shared_tenancy_output()
    {
        // A plan belongs to an organization, so --billing alone means --tenancy shared, local accounts and PostgreSQL.
        AssertSameFiles(
            SnapshotFiles(Scenario("identity", "postgres", "none", "claude", "hosted") + ".tenancy-shared.billing-stripe"),
            SnapshotFiles(Scenario("none", "none", "none", "claude", "hosted") + ".billing-stripe-without-tenancy"),
            "--billing stripe --tenancy none --auth none --db none");
    }

    [Fact]
    public Task Billing_without_tenancy_matches_its_snapshot() =>
        VerifyAsync(Scenario("none", "none", "none", "claude", "hosted") + ".billing-stripe-without-tenancy", "none", "none", "none", "claude", "hosted", billing: "stripe");

    /// <summary><c>--fulltext</c>, <c>--geo</c>, <c>--timeseries</c> and <c>--docstore</c>, with the database, architecture and tenancy code they change.</summary>
    public static TheoryData<string, bool, bool, string, string, string, string, string> DataAndSearchCombinations => new()
    {
        { "postgres", true, true, "marten", "identity", "postgres", "compact", "shared" },
        { "meilisearch", false, false, "none", "none", "sqlite", "layered", "none" },
        { "meilisearch", true, false, "marten", "identity", "postgres", "modular", "database" },
    };

    [Theory]
    [MemberData(nameof(DataAndSearchCombinations))]
    public Task Data_and_search_match_their_snapshots(string fulltext, bool geo, bool timeseries, string docstore, string auth, string db, string architecture, string tenancy) =>
        VerifyAsync(
            Scenario(auth, db, "none", "claude", "hosted") + (architecture == "compact" ? "" : $".{architecture}")
                + (tenancy == "none" ? "" : $".tenancy-{tenancy}") + $".fulltext-{fulltext}" + (geo ? ".geo" : "") + (timeseries ? ".timeseries" : "")
                + (docstore == "none" ? "" : $".docstore-{docstore}"),
            auth, db, "none", "claude", "hosted", architecture: architecture, tenancy: tenancy, fulltext: fulltext, geo: geo, timeseries: timeseries, docstore: docstore);

    /// <summary><c>--ai</c> and <c>--rag</c>, with the database, sign-in, tenancy, billing and data options they change.</summary>
    public static TheoryData<string, bool, string, string, string, string, string, bool> AiCombinations => new()
    {
        { "openai", false, "none", "sqlite", "compact", "none", "none", false },
        { "ollama", true, "identity", "postgres", "compact", "shared", "stripe", false },
        { "openai", true, "oidc", "postgres", "modular", "database", "none", true },
    };

    [Theory]
    [MemberData(nameof(AiCombinations))]
    public Task Ai_matches_its_snapshots(string ai, bool rag, string auth, string db, string architecture, string tenancy, string billing, bool geo) =>
        VerifyAsync(
            Scenario(auth, db, "none", "claude", "hosted") + (architecture == "compact" ? "" : $".{architecture}")
                + (tenancy == "none" ? "" : $".tenancy-{tenancy}") + (billing == "none" ? "" : $".billing-{billing}") + (geo ? ".geo" : "")
                + $".ai-{ai}" + (rag ? ".rag" : ""),
            auth, db, "none", "claude", "hosted", architecture: architecture, tenancy: tenancy, billing: billing, geo: geo, ai: ai, rag: rag);

    /// <summary>
    /// <c>--grpc</c>, <c>--graphql</c>, <c>--helm</c> and <c>--iac</c>, with the database, sign-in,
    /// architecture, tenancy, worker and monitoring code they change.
    /// </summary>
    public static TheoryData<bool, bool, bool, string, string, string, string, string, bool> ApiStyleAndDeploymentCombinations => new()
    {
        { true, true, false, "none", "none", "postgres", "compact", "none", false },
        { true, true, true, "none", "identity", "postgres", "compact", "shared", true },
        { true, false, true, "none", "oidc", "sqlserver", "layered", "none", false },
        { false, true, true, "hetzner", "identity", "postgres", "modular", "none", false },
    };

    [Theory]
    [MemberData(nameof(ApiStyleAndDeploymentCombinations))]
    public Task Api_styles_and_deployment_match_their_snapshots(bool grpc, bool graphql, bool helm, string iac, string auth, string db, string architecture, string tenancy, bool workerAndMonitoring) =>
        VerifyAsync(
            Scenario(auth, db, "none", "claude", workerAndMonitoring ? "hangfire" : "hosted") + (architecture == "compact" ? "" : $".{architecture}")
                + (tenancy == "none" ? "" : $".tenancy-{tenancy}") + (grpc ? ".grpc" : "") + (graphql ? ".graphql" : "")
                + (helm ? ".helm" : "") + (iac == "none" ? "" : $".iac-{iac}") + (workerAndMonitoring ? ".worker.monitoring" : ""),
            auth, db, "none", "claude", workerAndMonitoring ? "hangfire" : "hosted", architecture: architecture, tenancy: tenancy,
            grpc: grpc, graphql: graphql, helm: helm, iac: iac, worker: workerAndMonitoring, monitoring: workerAndMonitoring);

    /// <summary>
    /// <c>--media</c> (which needs storage and Hangfire), alone, with the worker, webhooks and real-time
    /// events it reports through, and with tenancy on the modular layout.
    /// </summary>
    public static TheoryData<string, string, string, string, bool, bool> MediaCombinations => new()
    {
        { "none", "postgres", "compact", "none", false, false },
        { "identity", "postgres", "compact", "none", true, true },
        { "identity", "sqlite", "modular", "shared", false, true },
    };

    [Theory]
    [MemberData(nameof(MediaCombinations))]
    public Task Media_matches_its_snapshots(string auth, string db, string architecture, string tenancy, bool worker, bool events) =>
        VerifyAsync(
            Scenario(auth, db, "none", "claude", "hangfire") + (architecture == "compact" ? "" : $".{architecture}") + ".storage-s3"
                + (tenancy == "none" ? "" : $".tenancy-{tenancy}") + (events ? ".realtime.webhooks" : "") + (worker ? ".worker" : "") + ".media",
            auth, db, "none", "claude", "hangfire", worker: worker, storage: "s3", realtime: events, webhooks: events,
            architecture: architecture, tenancy: tenancy, media: true);

    /// <summary>
    /// <c>--example none</c>: no sample feature, bare and with accounts, organizations, plans, files,
    /// events and a worker, the options whose code the sample used to show.
    /// </summary>
    public static TheoryData<string, string, string, string, bool> BlankCombinations => new()
    {
        { "none", "none", "none", "none", false },
        { "identity", "postgres", "shared", "plans", true },
        { "oidc", "sqlserver", "database", "none", false },
    };

    [Theory]
    [MemberData(nameof(BlankCombinations))]
    public Task Starting_without_the_sample_matches_its_snapshots(string auth, string db, string tenancy, string billing, bool platform) =>
        VerifyAsync(
            Scenario(auth, db, "none", "claude", platform ? "hangfire" : "none") + (tenancy == "none" ? "" : $".tenancy-{tenancy}")
                + (billing == "none" ? "" : $".billing-{billing}") + (platform ? ".storage-s3.realtime.webhooks.worker" : "") + ".example-none",
            auth, db, "none", "claude", platform ? "hangfire" : "none", worker: platform, storage: platform ? "s3" : "none",
            realtime: platform, webhooks: platform, tenancy: tenancy, billing: billing, example: "none");

    /// <summary><c>--web</c>: the web app, with accounts, organizations and real-time audiences around it.</summary>
    [Fact]
    public Task The_web_app_matches_its_snapshot() =>
        VerifyAsync(
            Scenario("identity", "postgres", "none", "claude") + ".tenancy-shared.realtime.web",
            "identity", "postgres", "none", "claude", realtime: true, tenancy: "shared", web: true);

    /// <summary>The snapshot folder's name. <c>--jobs none</c> leaves the name as it was before the option existed.</summary>
    private static string Scenario(string auth, string db, string email, string agents, string jobs = "none") =>
        jobs == "none" ? $"auth-{auth}.db-{db}.email-{email}.agents-{agents}" : $"auth-{auth}.db-{db}.email-{email}.agents-{agents}.jobs-{jobs}";

    private static void AssertSameFiles(Dictionary<string, string> expected, Dictionary<string, string> actual, string what)
    {
        Assert.Equal(expected.Keys.Order(StringComparer.Ordinal), actual.Keys.Order(StringComparer.Ordinal));
        foreach (var (path, content) in expected)
        {
            Assert.True(content == actual[path], $"{path} differs with {what}.");
        }
    }

    private static Dictionary<string, string> SnapshotFiles(string scenario)
    {
        var root = Path.Combine(RepositoryPaths.Snapshots, $"_.{scenario}.verified");
        return Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories)
            .ToDictionary(file => Path.GetRelativePath(root, file), File.ReadAllText, StringComparer.Ordinal);
    }

    private static async Task VerifyAsync(
        string scenario,
        string auth,
        string db,
        string email,
        string agents,
        string jobs = "none",
        bool worker = false,
        bool aspire = false,
        string storage = "none",
        bool documents = false,
        bool realtime = false,
        bool notifications = false,
        bool webhooks = false,
        string cache = "none",
        bool monitoring = false,
        string architecture = "compact",
        string messaging = "none",
        string tenancy = "none",
        string billing = "none",
        string fulltext = "none",
        bool geo = false,
        bool timeseries = false,
        string docstore = "none",
        string ai = "none",
        bool rag = false,
        bool grpc = false,
        bool graphql = false,
        bool helm = false,
        string iac = "none",
        bool media = false,
        bool web = false,
        string example = "notes")
    {
        string[] templateArgs =
        [
            "--architecture", architecture, "--auth", auth, "--db", db, "--email", email, "--jobs", jobs,
            "--storage", storage, "--documents", documents ? "true" : "false",
            "--realtime", realtime ? "true" : "false", "--notifications", notifications ? "true" : "false", "--webhooks", webhooks ? "true" : "false",
            "--messaging", messaging, "--tenancy", tenancy, "--billing", billing,
            "--fulltext", fulltext, "--geo", geo ? "true" : "false", "--timeseries", timeseries ? "true" : "false", "--docstore", docstore,
            "--ai", ai, "--rag", rag ? "true" : "false",
            "--grpc", grpc ? "true" : "false", "--graphql", graphql ? "true" : "false",
            "--cache", cache, "--monitoring", monitoring ? "true" : "false",
            "--worker", worker ? "true" : "false", "--aspire", aspire ? "true" : "false",
            "--helm", helm ? "true" : "false", "--iac", iac, "--media", media ? "true" : "false", "--web", web ? "true" : "false", "--example", example, "--agents", agents,
        ];
        var options = new TemplateVerifierOptions(templateName: "ek-api")
        {
            TemplatePath = RepositoryPaths.Template,
            TemplateSpecificArgs = ["-n", "Acme.Notes", .. templateArgs],
            SnapshotsDirectory = RepositoryPaths.Snapshots,
            ScenarioName = scenario,
            DoNotAppendTemplateArgsToScenarioName = true,
            DoNotPrependCallerMethodNameToScenarioName = true,
            DoNotPrependTemplateNameToScenarioName = true,
            DisableDiffTool = true,
            VerifyCommandOutput = false,
            // Package versions change with every Dependabot update; the acceptance test covers them.
            // The PDF fonts are binary and never change with the options.
            VerificationExcludePatterns = ["**/Directory.Packages.props", "**/.config/dotnet-tools.json", "**/*.ttf", "**/package-lock.json"],
        }.WithCustomScrubbers(ScrubbersDefinition.Empty.AddScrubber(ScrubGuids));

        await new VerificationEngine(NullLogger.Instance).Execute(Options.Create(options));
    }

    private static void ScrubGuids(System.Text.StringBuilder content)
    {
        var scrubbed = GuidPattern().Replace(content.ToString(), "00000000-0000-0000-0000-000000000000");
        content.Clear().Append(scrubbed);
    }

    [GeneratedRegex("[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}")]
    private static partial Regex GuidPattern();
}

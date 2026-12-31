using System.Text;

namespace Ekin.Cli.Tests;

/// <summary>
/// <c>ek update --set</c>: what it merges, what it refuses and explains, and how it treats
/// migrations a database may already have. The merge itself runs on real generated projects in
/// <see cref="SetOptionGenerationTests"/> and in CI (scripts/acceptance.sh --turn-on).
/// </summary>
public sealed class SetOptionTests
{
    private static readonly Catalog Api = Catalogs.Embedded.Default;
    private static readonly Catalog Session = Catalogs.Embedded.Get("session");

    private static CatalogOption Option(string name, Catalog? catalog = null) => (catalog ?? Api).FindOption(name)!;

    [Theory]
    [InlineData("web", "false", "true")]
    [InlineData("storage", "none", "s3")]
    [InlineData("db", "none", "postgres")]
    [InlineData("auth", "none", "identity")]
    [InlineData("cache", "memory", "redis")]
    [InlineData("agents", "claude", "none")]
    [InlineData("example", "none", "notes")]
    public void Turning_an_option_on_or_swapping_a_harmless_one_is_merged(string option, string from, string to)
    {
        Assert.Null(OptionChanges.Refusal(Option(option), from, to));
    }

    [Theory]
    [InlineData("web", "true", "false", "Turning web off")]
    [InlineData("storage", "s3", "none", "Turning storage off")]
    [InlineData("db", "postgres", "sqlserver", "Your data stays in the old database")]
    [InlineData("auth", "identity", "oidc", "Accounts made the old way")]
    [InlineData("tenancy", "none", "shared", "cannot change after 'ek new'")]
    [InlineData("architecture", "compact", "modular", "cannot change after 'ek new'")]
    [InlineData("example", "notes", "none", "ek remove-example")]
    public void Turning_an_option_off_or_moving_data_is_explained_not_merged(string option, string from, string to, string says)
    {
        var refusal = OptionChanges.Refusal(Option(option), from, to);

        Assert.NotNull(refusal);
        Assert.Contains(says, refusal, StringComparison.Ordinal);
    }

    [Fact]
    public void Changing_the_session_transport_is_explained()
    {
        Assert.Contains("cannot change", OptionChanges.Refusal(Option("transport", Session), "websocket", "udp"), StringComparison.Ordinal);
        Assert.Null(OptionChanges.Refusal(Option("codec", Session), "json", "messagepack"));
    }

    [Fact]
    public void The_migration_is_named_after_the_options_turned_on()
    {
        Assert.Equal("EnableStorage", OptionChanges.MigrationName(["storage"]));
        Assert.Equal("EnableStorageAndWebhooks", OptionChanges.MigrationName(["storage", "webhooks"]));
    }

    [Theory]
    [InlineData("web=true", "web", "true")]
    [InlineData("web", "web", "true")]
    [InlineData("storage=s3", "storage", "s3")]
    public void Set_reads_a_name_and_a_value_or_a_bool_alone(string argument, string option, string value)
    {
        var set = CommandLine.Parse(["update", "--set", argument], Api).SetOptions(Api);

        Assert.Equal(value, set[option]);
    }

    [Fact]
    public void Set_reads_several_options()
    {
        var set = CommandLine.Parse(["update", "--set", "web=true,worker", "--set=storage=s3"], Api).SetOptions(Api);

        Assert.Equal(["storage", "web", "worker"], set.Keys.Order(StringComparer.Ordinal));
    }

    [Theory]
    [InlineData("nothing=true", "has no option 'nothing'")]
    [InlineData("storage", "give a value")]
    [InlineData("storage=ftp", "'ftp' is not a value of storage")]
    public void A_set_that_names_no_real_option_or_value_is_refused(string argument, string says)
    {
        var line = CommandLine.Parse(["update", "--set", argument], Api);

        Assert.Contains(says, Assert.Throws<UsageException>(() => line.SetOptions(Api)).Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Update_refuses_a_template_option_and_points_to_set()
    {
        // 1.8.0 took this silently and updated without the web app.
        var exception = Assert.Throws<UsageException>(() => CommandLine.Parse(["update", "--to", "1.8.0", "--web", "true"], Api));

        Assert.Contains("--set web=true", exception.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("update", "--preset")]
    [InlineData("remove-example", "--to")]
    [InlineData("list", "--dry-run")]
    [InlineData("feedback", "--allow-dirty")]
    public void A_command_refuses_a_flag_it_does_not_read(string command, string flag)
    {
        string[] args = flag is "--preset" or "--to" ? [command, flag, "x"] : [command, flag];

        var exception = Assert.Throws<UsageException>(() => CommandLine.Parse(args, Api));

        Assert.Contains($"does not take {flag}", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void New_still_takes_template_options_and_help_takes_anything()
    {
        Assert.Equal("true", CommandLine.Parse(["new", "Shop", "--web"], Api).TemplateOptions["web"]);
        Assert.Equal("help", CommandLine.Parse(["update", "--preset", "x", "--help"], Api).Command);
    }

    [Fact]
    public void Changes_to_a_migrations_folder_the_project_has_are_kept_out_and_named()
    {
        using var root = new TemporaryDirectory();
        Directory.CreateDirectory(Path.Combine(root.Path, "src/Shop.Api/Data/Migrations"));
        var before = Tree(
            "src/Shop.Api/Data/Migrations/1_InitialCreate.cs",
            "src/Shop.Api/Data/Migrations/AppDbContextModelSnapshot.cs",
            "src/Shop.Api/Program.cs");
        FileChange[] changes =
        [
            new("src/Shop.Api/Data/Migrations/1_InitialCreate.cs", ChangeKind.Updated, [1]),
            new("src/Shop.Api/Data/Migrations/AppDbContextModelSnapshot.cs", ChangeKind.Updated, [1]),
            new("src/Shop.Api/Data/Migrations/Webhooks/1_InitialCreate.cs", ChangeKind.Added, [1]),
            new("src/Shop.Api/Data/Migrations/Webhooks/WebhooksDbContextModelSnapshot.cs", ChangeKind.Added, [1]),
            new("src/Shop.Api/Program.cs", ChangeKind.Merged, [1]),
        ];

        var (remaining, kept) = ProjectUpdater.KeepExistingMigrations(root.Path, before, changes, "EnableWebhooks");

        Assert.Equal(
            ["src/Shop.Api/Data/Migrations/Webhooks/1_InitialCreate.cs", "src/Shop.Api/Data/Migrations/Webhooks/WebhooksDbContextModelSnapshot.cs", "src/Shop.Api/Program.cs"],
            remaining.Select(change => change.Path));
        var migration = Assert.Single(kept);
        Assert.Equal(new KeptMigrations("src/Shop.Api", "AppDbContext", "Data/Migrations", "EnableWebhooks"), migration);
        Assert.Equal("dotnet ef migrations add EnableWebhooks --project src/Shop.Api --context AppDbContext --output-dir Data/Migrations", migration.Command);
    }

    private static Dictionary<string, GeneratedFile> Tree(params string[] paths) =>
        paths.ToDictionary(path => path, _ => new GeneratedFile(Encoding.UTF8.GetBytes("x\n")), StringComparer.Ordinal);
}

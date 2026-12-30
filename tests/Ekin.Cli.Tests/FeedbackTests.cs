namespace Ekin.Cli.Tests;

public sealed class FeedbackTests : IDisposable
{
    private readonly string _project = Path.Combine(Path.GetTempPath(), "ek-feedback-" + Guid.NewGuid().ToString("N"));

    public FeedbackTests()
    {
        Directory.CreateDirectory(Path.Combine(_project, "src", "Secret.Api"));
        File.WriteAllText(Path.Combine(_project, ProjectUpdater.OriginFile), """
            {
              "specVersion": 1,
              "template": "Ekin.Templates.Api",
              "version": "1.8.0",
              "name": "Secret.Codename",
              "options": { "db": "postgres", "auth": "identity" }
            }
            """);
    }

    [Fact]
    public void A_bug_report_carries_the_versions_and_options_but_not_the_project_name()
    {
        var report = Feedback.Build(suggestion: false, Path.Combine(_project, "src", "Secret.Api"), "10.0.100");
        var fields = report.Fields.ToDictionary(field => field.Key, field => field.Value);
        var url = Feedback.Url(report);

        Assert.Equal(Feedback.BugForm, report.Form);
        Assert.Equal("10.0.100", fields["dotnet-version"]);
        Assert.Equal("ek-api", fields["ek-template"]);
        Assert.Contains("ek new <name> --auth identity --db postgres", fields["options"], StringComparison.Ordinal);
        Assert.Contains("made with 1.8.0", fields["options"], StringComparison.Ordinal);
        Assert.StartsWith($"{Feedback.Repository}/issues/new?template=bug-report.yml&ek-version=", url, StringComparison.Ordinal);
        Assert.DoesNotContain("Secret", url, StringComparison.Ordinal);
        Assert.DoesNotContain("Codename", url, StringComparison.Ordinal);
    }

    [Fact]
    public void Outside_a_project_the_report_has_no_options()
    {
        var empty = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "ek-feedback-empty-" + Guid.NewGuid().ToString("N"))).FullName;
        try
        {
            var report = Feedback.Build(suggestion: false, empty, dotnetVersion: null);

            Assert.DoesNotContain(report.Fields, field => field.Key is "options" or "ek-template" or "dotnet-version");
            Assert.Contains(report.Fields, field => field.Key == "os");
        }
        finally
        {
            Directory.Delete(empty);
        }
    }

    [Fact]
    public void A_suggestion_carries_only_the_ek_version()
    {
        var report = Feedback.Build(suggestion: true, _project, "10.0.100");

        Assert.Equal(Feedback.SuggestionForm, report.Form);
        Assert.Equal(["ek-version"], report.Fields.Select(field => field.Key));
    }

    [Fact]
    public void A_url_too_long_for_github_drops_the_options_first()
    {
        var report = new FeedbackReport(Feedback.BugForm, [new("ek-version", "1.8.0"), new("options", new string('x', 9000))]);

        var url = Feedback.Url(report);

        Assert.True(url.Length < 8000);
        Assert.Contains("ek-version=1.8.0", url, StringComparison.Ordinal);
        Assert.DoesNotContain("options=", url, StringComparison.Ordinal);
    }

    public void Dispose() => Directory.Delete(_project, recursive: true);
}

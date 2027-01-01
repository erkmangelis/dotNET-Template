using System.Text;

namespace Ekin.Cli.Tests;

/// <summary>The 1.9.1 checks ek update runs around the line merge: what the dispatch example's update showed it missed.</summary>
public sealed class UpdateReviewTests
{
    private static readonly ThreeWayMerge.MergeText Merge = ThreeWayMerge.GitMergeFile("1.5.0", "1.9.0");

    private static Dictionary<string, GeneratedFile> Tree(params (string Path, string Content)[] files) =>
        files.ToDictionary(file => file.Path, file => new GeneratedFile(Encoding.UTF8.GetBytes(file.Content)));

    private static FileChange PlanOne(string path, string baseline, string template, string project) =>
        Assert.Single(ThreeWayMerge.Plan(Tree((path, baseline)), Tree((path, template)), _ => Encoding.UTF8.GetBytes(project), Merge));

    // Like MessagingSetup.cs in the dispatch app: both sides added the same check near the top, and
    // both rewrote the routes further down, which conflicts.
    private const string Baseline = "options.UseEntityFrameworkCoreTransactions();\n\noptions.Policies.AutoApplyTransactions();\n\n// routes\noptions.PublishMessage<NoteCreated>();\n\noptions.Policies.UseDurableOutbox();\n";

    private static readonly string Project = Baseline
        .Replace("options.UseEntityFrameworkCoreTransactions();\n", "options.UseEntityFrameworkCoreTransactions();\noptions.AssertNoCombinedHandlers();\n", StringComparison.Ordinal)
        .Replace("options.PublishMessage<NoteCreated>();\n", "options.PublishMessage<ParcelBooked>();\noptions.ListenToRabbitQueue(queue)\n    .Sequential();\n", StringComparison.Ordinal);

    private static readonly string Template = Baseline
        .Replace("options.Policies.AutoApplyTransactions();\n", "options.Policies.AutoApplyTransactions();\noptions.AssertNoCombinedHandlers();\n", StringComparison.Ordinal)
        .Replace("options.PublishMessage<NoteCreated>();\n", "options.PublishMessage<NoteCreated>();\noptions.LocalQueueFor<AppEventMessage>().Sequential();\n", StringComparison.Ordinal);

    [Fact]
    public void A_line_both_sides_added_outside_the_conflicts_is_flagged_in_a_file_with_conflicts()
    {
        var change = PlanOne("Messaging/MessagingSetup.cs", Baseline, Template, Project);

        Assert.Equal(ChangeKind.Conflict, change.Kind);
        Assert.Contains(change.Notes, note => note.Contains("options.AssertNoCombinedHandlers();", StringComparison.Ordinal) && note.Contains("whichever side", StringComparison.Ordinal));
    }

    [Fact]
    public void The_your_project_side_of_a_conflict_is_the_project_text_as_it_is()
    {
        var change = PlanOne("Messaging/MessagingSetup.cs", Baseline, Template, Project);
        var ours = ProjectBuild.OurSide(Encoding.UTF8.GetString(change.Content!));

        // Keeping "your project" in every conflict gives the project's routes, with .Sequential() once.
        Assert.Contains("options.ListenToRabbitQueue(queue)\n    .Sequential();\n", ours, StringComparison.Ordinal);
        Assert.Single(ours.Split('\n'), line => line.Trim() == ".Sequential();");
        Assert.DoesNotContain(change.Notes, note => note.Contains("is not your file's text", StringComparison.Ordinal));
    }

    [Fact]
    public void A_your_project_side_that_is_not_the_project_text_is_flagged()
    {
        var merged = Encoding.UTF8.GetBytes("a\n<<<<<<< your project\nb\nb\n=======\nc\n>>>>>>> template\n");

        var notes = MergeCheck.ConflictNotes("a.cs", Encoding.UTF8.GetBytes("a\nb\n"), Encoding.UTF8.GetBytes("a\n"), Encoding.UTF8.GetBytes("a\nc\n"), merged);

        Assert.Contains(notes, note => note.Contains("is not your file's text", StringComparison.Ordinal));
    }

    [Fact]
    public void Lines_inside_the_conflicts_are_not_counted_twice()
    {
        // Both sides have the same call inside their side of one conflict: keeping either side gives one.
        var change = PlanOne("Setup.cs", "x\n", "x\napp.UseWebSockets();\ntemplate();\n", "x\napp.UseWebSockets();\nmine();\n");

        Assert.Equal(ChangeKind.Conflict, change.Kind);
        Assert.Empty(change.Notes);
    }

    [Fact]
    public void A_setup_call_the_template_adds_that_the_project_has_in_another_file_is_flagged()
    {
        var before = Tree(("src/Api/ApiDefaults.cs", "app.UseHttpsRedirection();\n"), ("src/Api/Program.cs", "var app = builder.Build();\n"));
        var after = Tree(("src/Api/ApiDefaults.cs", "app.UseHttpsRedirection();\napp.UseWebApp();\n"), ("src/Api/Program.cs", "var app = builder.Build();\n"));
        var changes = ThreeWayMerge.Plan(before, after, path => path == "src/Api/Program.cs"
            ? Encoding.UTF8.GetBytes("var app = builder.Build();\napp.UseWebApp();\n")
            : before[path].Content, Merge);
        var calls = new Dictionary<string, Dictionary<string, int>> { ["app.UseWebApp();"] = new() { ["src/Api/Program.cs"] = 1 } };

        var change = Assert.Single(ThreeWayMerge.NoteSetupElsewhere(changes, before, after, calls));

        Assert.Equal(ChangeKind.Updated, change.Kind);
        Assert.True(change.NeedsReview);
        Assert.Contains(change.Notes, note => note.Contains("app.UseWebApp();", StringComparison.Ordinal) && note.Contains("src/Api/Program.cs", StringComparison.Ordinal));
    }

    [Fact]
    public void A_setup_call_the_template_had_in_the_other_file_before_is_not_flagged()
    {
        // The template moved the call: the project's copy is the template's, not one of its own.
        var before = Tree(("src/Api/ApiDefaults.cs", "x\n"), ("src/Api/Program.cs", "app.UseWebApp();\n"));
        var after = Tree(("src/Api/ApiDefaults.cs", "x\napp.UseWebApp();\n"), ("src/Api/Program.cs", "app.UseWebApp();\n"));
        var changes = ThreeWayMerge.Plan(before, after, path => before[path].Content, Merge);
        var calls = new Dictionary<string, Dictionary<string, int>> { ["app.UseWebApp();"] = new() { ["src/Api/Program.cs"] = 1 } };

        Assert.All(ThreeWayMerge.NoteSetupElsewhere(changes, before, after, calls), change => Assert.Empty(change.Notes));
    }

    [Theory]
    [InlineData("app.UseWebApp();", true)]
    [InlineData("options.AssertNoCombinedHandlers();", true)]
    [InlineData("builder.Services.AddOptions<WebOptions>();", true)]
    [InlineData("Assert.Equal(HttpStatusCode.OK, response.StatusCode);", false)]
    [InlineData("var app = builder.Build();", false)]
    [InlineData("return Results.Ok();", false)]
    public void Setup_calls_are_calls_on_something_as_a_statement(string line, bool expected) =>
        Assert.Equal(expected, MergeCheck.IsSetupCall(line));

    [Fact]
    public void Left_out_files_need_no_review()
    {
        var changes = new List<FileChange>
        {
            new("web/src/main.ts", ChangeKind.Added, [1]),
            new("README.md", ChangeKind.Added, [1]),
        };

        var result = ThreeWayMerge.LeaveOut(changes, change => change.Path.StartsWith("web/src/", StringComparison.Ordinal) ? "a starter file" : null);

        Assert.Equal(ChangeKind.LeftOut, result[0].Kind);
        Assert.Null(result[0].Content);
        Assert.False(result[0].NeedsReview);
        Assert.Equal(ChangeKind.Added, result[1].Kind);
    }

    [Theory]
    [InlineData("src/App.Api/Features/Notes/NoteService.cs", true)]
    [InlineData("src/Modules/Notes/App.Notes/NoteStore.cs", true)]
    [InlineData("src/App.Api/Data/NoteConfiguration.cs", true)]
    [InlineData("tests/App.Api.IntegrationTests/NoteOwnershipTests.cs", true)]
    [InlineData("loadtest/notes.js", true)]
    [InlineData("src/App.Api/Features/Notifications/Notifier.cs", false)]
    [InlineData("docs/notebook.md", false)]
    public void Sample_paths_are_the_notes_feature_and_its_files(string path, bool expected) =>
        Assert.Equal(expected, ProjectUpdater.IsSamplePath(path));

    [Fact]
    public void A_file_that_talks_about_the_sample_is_the_sample_s()
    {
        var names = new HashSet<string>(["NoteService", "NoteCreated", "CreateNoteRequest"]);

        Assert.True(ProjectUpdater.IsSampleFile("docs/add-a-feature.md", Encoding.UTF8.GetBytes("Copy NoteService and its NoteCreated event."), names));
        Assert.True(ProjectUpdater.IsSampleFile("docs/x.md", Encoding.UTF8.GetBytes("See src/App.Api/Features/Notes."), names));
        Assert.False(ProjectUpdater.IsSampleFile("docs/x.md", Encoding.UTF8.GetBytes("Note: NoteService is one example."), names));
        Assert.False(ProjectUpdater.IsSampleFile("tests/Messaging/RecordingSink.cs", Encoding.UTF8.GetBytes("internal sealed class RecordingSink;"), names));
    }

    [Fact]
    public void The_example_removed_mark_goes_next_to_the_options_and_reads_back()
    {
        const string Origin = "{\n  \"specVersion\": 1,\n  \"version\": \"1.9.1\",\n  \"name\": \"App\",\n  \"options\": {\n    \"example\": \"notes\"\n  }\n}\n";

        var marked = Encoding.UTF8.GetString(ProjectSpec.WithExampleRemoved(Encoding.UTF8.GetBytes(Origin), removed: true));
        var unmarked = Encoding.UTF8.GetString(ProjectSpec.WithExampleRemoved(Encoding.UTF8.GetBytes(marked), removed: false));

        Assert.Contains("\"name\": \"App\",\n  \"exampleRemoved\": true,\n  \"options\"", marked, StringComparison.Ordinal);
        Assert.True(ProjectSpec.Parse(marked).ExampleRemoved);
        Assert.False(ProjectSpec.Parse(Origin).ExampleRemoved);
        Assert.Equal(Origin, unmarked);
    }

    [Fact]
    public void A_copy_with_our_side_of_every_conflict_drops_the_markers_and_the_template_side()
    {
        const string Text = "a\n<<<<<<< your project\nmine\n=======\ntheirs\n>>>>>>> template 1.9.1\nb\n";

        Assert.Equal("a\nmine\nb\n", ProjectBuild.OurSide(Text));
    }
}

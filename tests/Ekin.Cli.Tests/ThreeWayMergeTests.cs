using System.Text;

namespace Ekin.Cli.Tests;

public sealed class ThreeWayMergeTests
{
    private static readonly ThreeWayMerge.MergeText Merge = ThreeWayMerge.GitMergeFile("0.1.0", "0.5.0");

    private static Dictionary<string, GeneratedFile> Tree(params (string Path, string Content)[] files) =>
        files.ToDictionary(file => file.Path, file => new GeneratedFile(Encoding.UTF8.GetBytes(file.Content)));

    private static IReadOnlyList<FileChange> Plan(
        Dictionary<string, GeneratedFile> before, Dictionary<string, GeneratedFile> after, Dictionary<string, GeneratedFile> project) =>
        ThreeWayMerge.Plan(before, after, path => project.GetValueOrDefault(path)?.Content, Merge);

    private static string Text(FileChange change) => Encoding.UTF8.GetString(change.Content!);

    [Fact]
    public void A_file_the_project_never_changed_takes_the_new_version()
    {
        var change = Assert.Single(Plan(Tree(("a.txt", "one\n")), Tree(("a.txt", "two\n")), Tree(("a.txt", "one\n"))));

        Assert.Equal(ChangeKind.Updated, change.Kind);
        Assert.Equal("two\n", Text(change));
    }

    [Fact]
    public void Files_the_template_did_not_change_are_left_alone()
    {
        Assert.Empty(Plan(Tree(("a.txt", "one\n")), Tree(("a.txt", "one\n")), Tree(("a.txt", "mine\n"))));
    }

    [Fact]
    public void Changes_on_different_lines_are_merged()
    {
        var before = Tree(("a.txt", "1\n2\n3\n4\n5\n6\n"));
        var after = Tree(("a.txt", "1\n2\n3\n4\n5\nsix\n"));
        var project = Tree(("a.txt", "one\n2\n3\n4\n5\n6\n"));

        var change = Assert.Single(Plan(before, after, project));

        Assert.Equal(ChangeKind.Merged, change.Kind);
        Assert.Equal("one\n2\n3\n4\n5\nsix\n", Text(change));
    }

    [Fact]
    public void A_clean_merge_that_declares_a_type_twice_is_flagged()
    {
        // The project added its own IRoomGate; the template later added one with the same name further down.
        var baseline = "namespace App;\n\npublic interface IRoomGame\n{\n    void Tick();\n}\n\n// end of games\n\n// end of file\n";
        var project = baseline.Replace("// end of games\n", "// end of games\npublic interface IRoomGate\n{\n    bool CanJoin(string room);\n}\n", StringComparison.Ordinal);
        var template = baseline.Replace("// end of file\n", "// end of file\ninternal interface IRoomGate\n{\n    bool CanOpen(string room);\n}\n", StringComparison.Ordinal);

        var change = Assert.Single(Plan(Tree(("Rooms/IRoomGame.cs", baseline)), Tree(("Rooms/IRoomGame.cs", template)), Tree(("Rooms/IRoomGame.cs", project))));

        Assert.Equal(ChangeKind.MergedCheck, change.Kind);
        Assert.True(change.NeedsReview);
        Assert.Contains(change.Notes, note => note.Contains("'IRoomGate'", StringComparison.Ordinal));
    }

    [Fact]
    public void A_clean_merge_that_keeps_a_line_both_sides_added_is_flagged()
    {
        var baseline = "updates:\n  - package-ecosystem: nuget\n    ignore:\n      - dependency-name: \"Npgsql\"\n  - package-ecosystem: npm\n    directory: /\n    schedule: weekly\n";
        var project = baseline + "      - dependency-name: \"dotnet-ef\"\n";
        var template = baseline.Replace("      - dependency-name: \"Npgsql\"\n", "      - dependency-name: \"Npgsql\"\n      - dependency-name: \"dotnet-ef\"\n", StringComparison.Ordinal);

        var change = Assert.Single(Plan(Tree(("dependabot.yml", baseline)), Tree(("dependabot.yml", template)), Tree(("dependabot.yml", project))));

        Assert.Equal(ChangeKind.MergedCheck, change.Kind);
        Assert.Contains(change.Notes, note => note.Contains("dotnet-ef", StringComparison.Ordinal));
    }

    [Fact]
    public void A_short_ignore_entry_both_sides_added_is_flagged()
    {
        // The quiz had its own web app; turning --web on added a second node_modules block.
        var baseline = "bin/\nobj/\n\n# Secrets\n.env\n\n# end\n";
        var project = baseline.Replace("bin/\n", "bin/\n# Web\nnode_modules/\nwwwroot/\n", StringComparison.Ordinal);
        var template = baseline.Replace("# end\n", "# end\n# The web app\nnode_modules/\n**/wwwroot/\n", StringComparison.Ordinal);

        var change = Assert.Single(Plan(Tree((".gitignore", baseline)), Tree((".gitignore", template)), Tree((".gitignore", project))));

        Assert.Equal(ChangeKind.MergedCheck, change.Kind);
        Assert.Contains(change.Notes, note => note.Contains("node_modules/", StringComparison.Ordinal));
    }

    [Fact]
    public void A_ci_step_both_sides_added_is_flagged()
    {
        var baseline = "jobs:\n  build:\n    steps:\n      - run: dotnet build\n\n\n\n  test:\n    steps:\n      - run: dotnet test\n";
        var project = baseline.Replace("      - run: dotnet build\n", "      - run: dotnet build\n      - name: Build the web app\n        run: npm ci && npm run build\n", StringComparison.Ordinal);
        var template = baseline + "  web:\n    steps:\n      - name: Build the web app\n        run: npm ci && npm run build\n";

        var change = Assert.Single(Plan(Tree(("ci.yml", baseline)), Tree(("ci.yml", template)), Tree(("ci.yml", project))));

        Assert.Equal(ChangeKind.MergedCheck, change.Kind);
        Assert.Contains(change.Notes, note => note.Contains("Build the web app", StringComparison.Ordinal));
    }

    [Fact]
    public void An_added_file_declaring_a_type_the_project_has_elsewhere_is_flagged()
    {
        var before = Tree(("Program.cs", "var app = 1;\n"));
        var after = Tree(("Program.cs", "var app = 1;\n"), ("Infrastructure/WebApp.cs", "internal static class WebApp\n{\n}\n\ninternal sealed partial class Program;\n"));
        var project = Tree(("Program.cs", "var app = 1;\n"));
        var projectTypes = new Dictionary<string, string> { ["WebApp"] = "Web/WebApp.cs", ["Program"] = "Program.cs" };

        var change = Assert.Single(ThreeWayMerge.Plan(before, after, path => project.GetValueOrDefault(path)?.Content, Merge, projectTypes));

        Assert.Equal(ChangeKind.Added, change.Kind);
        Assert.True(change.NeedsReview);
        var note = Assert.Single(change.Notes);
        Assert.Contains("'WebApp' is also declared in Web/WebApp.cs", note, StringComparison.Ordinal);
    }

    [Fact]
    public void An_added_file_whose_types_the_template_had_before_is_not_flagged()
    {
        // A type the template moved from one file to another is the template's, not a repeat.
        var before = Tree(("A.cs", "class Moved\n{\n}\n"));
        var after = Tree(("A.cs", "// moved\n"), ("B.cs", "class Moved\n{\n}\n"));
        var project = Tree(("A.cs", "class Moved\n{\n}\n"));

        var changes = ThreeWayMerge.Plan(before, after, path => project.GetValueOrDefault(path)?.Content, Merge, new Dictionary<string, string> { ["Moved"] = "A.cs" });

        Assert.All(changes, change => Assert.Empty(change.Notes));
    }

    [Fact]
    public void A_doc_the_project_changed_that_took_template_text_is_flagged()
    {
        var change = Assert.Single(Plan(
            Tree(("docs/a.md", "# A\n\nintro\n\nend\n")),
            Tree(("docs/a.md", "# A\n\nintro\n\nend\n\nnew template part\n")),
            Tree(("docs/a.md", "# A, our app\n\nintro\n\nend\n"))));

        Assert.Equal(ChangeKind.MergedCheck, change.Kind);
    }

    [Fact]
    public void Lines_only_one_side_added_are_not_flagged()
    {
        var before = Tree(("a.cs", "class A\n{\n}\n\n\n\nclass B\n{\n}\n"));
        var after = Tree(("a.cs", "class A\n{\n}\n\n\n\nclass B\n{\n    public int Total { get; set; }\n}\n"));
        var project = Tree(("a.cs", "class A\n{\n    public int Count { get; set; }\n}\n\n\n\nclass B\n{\n}\n"));

        var change = Assert.Single(Plan(before, after, project));

        Assert.Equal(ChangeKind.Merged, change.Kind);
        Assert.Empty(change.Notes);
    }

    [Fact]
    public void Changes_to_the_same_line_get_conflict_markers_naming_both_sides()
    {
        var change = Assert.Single(Plan(Tree(("a.txt", "x\n")), Tree(("a.txt", "template\n")), Tree(("a.txt", "mine\n"))));

        Assert.Equal(ChangeKind.Conflict, change.Kind);
        Assert.Contains("<<<<<<< your project\nmine\n=======\ntemplate\n>>>>>>> template 0.5.0\n", Text(change));
    }

    [Fact]
    public void A_new_template_file_is_added()
    {
        var change = Assert.Single(Plan(Tree(), Tree(("docs/new.md", "new\n")), Tree()));

        Assert.Equal(ChangeKind.Added, change.Kind);
    }

    [Fact]
    public void A_file_the_project_already_has_in_the_new_version_is_left_alone()
    {
        Assert.Empty(Plan(Tree(("a.txt", "old\n")), Tree(("a.txt", "new\n")), Tree(("a.txt", "new\n"))));
    }

    [Fact]
    public void A_removed_template_file_goes_only_if_the_project_never_changed_it()
    {
        var unchanged = Assert.Single(Plan(Tree(("a.txt", "x\n")), Tree(), Tree(("a.txt", "x\n"))));
        var changed = Assert.Single(Plan(Tree(("a.txt", "x\n")), Tree(), Tree(("a.txt", "mine\n"))));

        Assert.Equal(ChangeKind.Removed, unchanged.Kind);
        Assert.Equal(ChangeKind.Kept, changed.Kind);
        Assert.Null(changed.Content);
    }

    [Fact]
    public void A_file_the_project_deleted_stays_deleted()
    {
        var change = Assert.Single(Plan(Tree(("a.txt", "x\n")), Tree(("a.txt", "y\n")), Tree()));

        Assert.Equal(ChangeKind.StaysDeleted, change.Kind);
        Assert.True(change.NeedsReview);
    }

    [Fact]
    public void A_new_template_file_where_the_project_has_its_own_is_a_conflict()
    {
        var change = Assert.Single(Plan(Tree(), Tree(("a.txt", "template\n")), Tree(("a.txt", "mine\n"))));

        Assert.Equal(ChangeKind.Conflict, change.Kind);
    }

    [Fact]
    public void Binary_files_both_sides_changed_are_kept_for_review()
    {
        var change = Assert.Single(Plan(Tree(("a.bin", "a\0")), Tree(("a.bin", "b\0")), Tree(("a.bin", "c\0"))));

        Assert.Equal(ChangeKind.Kept, change.Kind);
    }

    [Fact]
    public void Fresh_guids_are_aligned_with_the_project_before_comparing()
    {
        const string Project = "<UserSecretsId>Acme-11111111-1111-1111-1111-111111111111</UserSecretsId>\n";
        var before = Tree(("Api.csproj", "<UserSecretsId>Acme-22222222-2222-2222-2222-222222222222</UserSecretsId>\n"));
        var after = Tree(("Api.csproj", "<UserSecretsId>Acme-33333333-3333-3333-3333-333333333333</UserSecretsId>\n<Nullable>enable</Nullable>\n"));
        var project = Tree(("Api.csproj", Project));

        ThreeWayMerge.AlignGuids(before, after, path => project.GetValueOrDefault(path)?.Content);
        var change = Assert.Single(Plan(before, after, project));

        Assert.Equal(ChangeKind.Updated, change.Kind);
        Assert.Equal(Project + "<Nullable>enable</Nullable>\n", Text(change));
    }

    [Fact]
    public void Guids_that_are_the_same_in_both_versions_are_not_touched()
    {
        var before = Tree(("a.json", "\"id\": \"44444444-4444-4444-4444-444444444444\"\n"));
        var after = Tree(("a.json", "\"id\": \"44444444-4444-4444-4444-444444444444\"\n"));
        var project = Tree(("a.json", "\"id\": \"55555555-5555-5555-5555-555555555555\"\n"));

        ThreeWayMerge.AlignGuids(before, after, path => project.GetValueOrDefault(path)?.Content);

        Assert.Contains("44444444", Encoding.UTF8.GetString(before["a.json"].Content));
    }
}

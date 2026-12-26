using System.Text.RegularExpressions;

namespace MyProject.Server.UnitTests;

/// <summary>
/// The agent guidance (AGENTS.md files, .ai/ recipes and any assistant adapters) must describe the
/// project as it is. These tests fail when a file or folder the guidance names is gone, when a
/// scoped AGENTS.md is not listed in the root one, or when an adapter's copy of the rules drifts
/// from the AGENTS.md it repeats.
/// </summary>
public sealed partial class AgentGuidanceTests
{
    private static readonly string[] _skippedFolders = ["bin", "obj", ".git", "TestResults", "node_modules"];

    private static readonly string _root = FindRoot();

    // A path in backticks is checked when it starts with one of these folders, or with any folder the
    // project has. The fixed ones are checked even when the project does not have them.
    private static readonly string[] _rootFolders = [.. new[] { "src", "tests", "docs", "scripts", ".ai", ".github" }
        .Concat(Directory.GetDirectories(_root).Select(Path.GetFileName).OfType<string>())
        .Except(_skippedFolders).Distinct()];
    private static readonly string[] _files = [.. RepositoryFiles()];

    [Fact]
    public void Paths_named_in_the_guidance_exist()
    {
        var missing = new List<string>();
        foreach (var file in GuidanceFiles())
        {
            var text = WithoutCodeBlocks(File.ReadAllText(file));
            var named = CodeSpan().Matches(text).Select(match => match.Groups[1].Value)
                .Where(LooksLikeRepositoryPath)
                .Concat(MarkdownLink().Matches(text).Select(match => match.Groups[1].Value).Where(IsLocalLink));
            foreach (var path in named.Distinct(StringComparer.Ordinal))
            {
                if (!Exists(path, Path.GetDirectoryName(file)!))
                {
                    missing.Add($"{Relative(file)} names {path}");
                }
            }
        }

        Assert.True(missing.Count == 0, "Guidance names paths that do not exist:\n" + string.Join('\n', missing));
    }

    [Fact]
    public void Every_scoped_AGENTS_md_is_listed_in_the_root_one()
    {
        var root = File.ReadAllText(Path.Combine(_root, "AGENTS.md"));
        var unlisted = _files
            .Where(file => Path.GetFileName(file) == "AGENTS.md" && Path.GetDirectoryName(file) != _root)
            .Select(Relative)
            .Where(path => !root.Contains($"`{path}`", StringComparison.Ordinal))
            .ToList();

        Assert.True(unlisted.Count == 0, "Add these to \"Scoped guidance\" in AGENTS.md: " + string.Join(", ", unlisted));
    }

    [Fact]
    public void Imports_in_CLAUDE_md_exist()
    {
        var claude = Path.Combine(_root, "CLAUDE.md");
        if (!File.Exists(claude))
        {
            return;
        }

        foreach (var line in File.ReadLines(claude).Where(line => line.StartsWith('@')))
        {
            Assert.True(File.Exists(Path.Combine(_root, line[1..].Trim())), $"CLAUDE.md imports {line}, which does not exist.");
        }
    }

    [Fact]
    public void Copilot_instructions_repeat_the_AGENTS_md_files_exactly()
    {
        var instructions = Path.Combine(_root, ".github", "instructions");
        if (!Directory.Exists(instructions))
        {
            return;
        }

        foreach (var file in Directory.GetFiles(instructions, "*.instructions.md"))
        {
            var match = Frontmatter().Match(File.ReadAllText(file).ReplaceLineEndings("\n"));
            Assert.True(match.Success, $"{Relative(file)} needs an applyTo front matter.");
            var glob = match.Groups["glob"].Value;
            Assert.True(_files.Any(path => Glob(glob).IsMatch(Relative(path))), $"{Relative(file)} applies to {glob}, which matches no file.");

            var source = Path.Combine(_root, glob.Replace("/**", string.Empty, StringComparison.Ordinal), "AGENTS.md");
            Assert.True(File.Exists(source), $"{Relative(file)} has no AGENTS.md to repeat at {Relative(source)}.");
            Assert.True(
                File.ReadAllText(source).ReplaceLineEndings("\n") == match.Groups["body"].Value,
                $"{Relative(file)} must repeat {Relative(source)} word for word after its front matter. Copy it again.");
        }
    }

    [Fact]
    public void Copilot_instructions_give_the_same_commands_as_AGENTS_md()
    {
        var copilot = Path.Combine(_root, ".github", "copilot-instructions.md");
        if (!File.Exists(copilot))
        {
            return;
        }

        var root = File.ReadAllText(Path.Combine(_root, "AGENTS.md")).ReplaceLineEndings("\n");
        var commands = root[root.IndexOf("## Commands", StringComparison.Ordinal)..];
        var block = FencedBlock().Match(commands);
        Assert.True(block.Success, "AGENTS.md has no command block under \"## Commands\".");
        Assert.Contains(block.Value, File.ReadAllText(copilot).ReplaceLineEndings("\n"), StringComparison.Ordinal);
    }

    private static IEnumerable<string> GuidanceFiles() => _files.Where(file =>
        Path.GetFileName(file) is "AGENTS.md" or "CLAUDE.md" or "copilot-instructions.md"
        || file.EndsWith(".instructions.md", StringComparison.Ordinal)
        || (Relative(file).StartsWith(".ai/", StringComparison.Ordinal) && file.EndsWith(".md", StringComparison.Ordinal)));

    private static bool LooksLikeRepositoryPath(string text) =>
        PathLike().IsMatch(text) && text.Contains('/', StringComparison.Ordinal) && _rootFolders.Contains(text.Split('/')[0]);

    private static bool IsLocalLink(string target) =>
        !target.Contains("://", StringComparison.Ordinal) && !target.StartsWith('#') && !target.StartsWith("mailto:", StringComparison.Ordinal);

    private static bool Exists(string path, string directory)
    {
        path = path.Split('#')[0].TrimEnd('/');
        if (path.Contains('*', StringComparison.Ordinal))
        {
            var glob = Glob(path);
            return _files.Any(file => glob.IsMatch(Relative(file)));
        }

        return new[] { Path.Combine(_root, path), Path.Combine(directory, path) }.Any(candidate => File.Exists(candidate) || Directory.Exists(candidate));
    }

    private static Regex Glob(string pattern) => new(
        "^" + Regex.Escape(pattern).Replace(@"\*\*", ".*", StringComparison.Ordinal).Replace(@"\*", "[^/]*", StringComparison.Ordinal) + "$",
        RegexOptions.CultureInvariant);

    private static string WithoutCodeBlocks(string text) => FencedBlock().Replace(text.ReplaceLineEndings("\n"), string.Empty);

    private static string Relative(string path) => Path.GetRelativePath(_root, path).Replace('\\', '/');

    private static IEnumerable<string> RepositoryFiles()
    {
        var pending = new Stack<string>([_root]);
        while (pending.TryPop(out var directory))
        {
            foreach (var child in Directory.EnumerateDirectories(directory).Where(child => !_skippedFolders.Contains(Path.GetFileName(child))))
            {
                pending.Push(child);
            }

            foreach (var file in Directory.EnumerateFiles(directory))
            {
                yield return file;
            }
        }
    }

    private static string FindRoot()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
        {
            if (File.Exists(Path.Combine(directory.FullName, "AGENTS.md")) && directory.EnumerateFiles("*.slnx").Any())
            {
                return directory.FullName;
            }
        }

        throw new InvalidOperationException("Could not find the repository root (the folder with AGENTS.md and the solution).");
    }

    [GeneratedRegex("`([^`\n]+)`")]
    private static partial Regex CodeSpan();

    [GeneratedRegex(@"\]\(([^)\s]+)\)")]
    private static partial Regex MarkdownLink();

    [GeneratedRegex(@"^[A-Za-z0-9_.\-/*]+$")]
    private static partial Regex PathLike();

    [GeneratedRegex("```[a-z]*\n.*?```", RegexOptions.Singleline)]
    private static partial Regex FencedBlock();

    [GeneratedRegex("^---\napplyTo: \"(?<glob>[^\"]+)\"\n---\n\n(?<body>.*)$", RegexOptions.Singleline)]
    private static partial Regex Frontmatter();
}

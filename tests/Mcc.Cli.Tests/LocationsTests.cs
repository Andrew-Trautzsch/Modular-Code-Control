namespace Mcc.Cli.Tests;

public sealed class LocationsTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("mcc-loc-").FullName;

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private string Dir(params string[] parts)
    {
        var path = Path.Combine([_root, .. parts]);
        Directory.CreateDirectory(path);
        return path;
    }

    private string FileAt(string content, params string[] parts)
    {
        var path = Path.Combine([_root, .. parts]);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content);
        return path;
    }

    [Fact]
    public void Finds_the_repository_root_from_a_subdirectory()
    {
        Dir("repo", ".git");
        var deep = Dir("repo", "src", "deep");

        Assert.Equal(Path.Combine(_root, "repo"), Locations.FindRepositoryRoot(deep));
    }

    [Fact]
    public void Worktrees_with_a_git_file_count_as_repositories()
    {
        FileAt("gitdir: elsewhere", "wt", ".git");

        Assert.Equal(Path.Combine(_root, "wt"), Locations.FindRepositoryRoot(Path.Combine(_root, "wt")));
    }

    [Fact]
    public void Tools_directory_option_wins_then_environment_then_repo()
    {
        var repo = Dir("repo");
        Dir("repo", ".mcc", "tools");
        Dir("repo", "tools");

        Assert.Equal(Path.GetFullPath("opt"), Locations.FindToolsDirectory("opt", "env", repo));
        Assert.Equal(Path.GetFullPath("env"), Locations.FindToolsDirectory(null, "env", repo));
        Assert.Equal(Path.Combine(repo, ".mcc", "tools"), Locations.FindToolsDirectory(null, null, repo));
    }

    [Fact]
    public void Repo_tools_folder_is_the_last_resort()
    {
        var repo = Dir("repo");
        Dir("repo", "tools");

        Assert.Equal(Path.Combine(repo, "tools"), Locations.FindToolsDirectory(null, " ", repo));
        Assert.Null(Locations.FindToolsDirectory(null, null, Dir("empty")));
        Assert.Null(Locations.FindToolsDirectory(null, null, null));
    }

    [Fact]
    public void Instances_are_found_by_name_in_the_repo_then_home()
    {
        var repo = Dir("repo");
        var home = Dir("home");
        var inRepo = FileAt("x", "repo", ".mcc", "instances", "pr-review.yaml");
        var inHome = FileAt("x", "home", ".mcc", "instances", "local-only.yml");

        Assert.Equal(inRepo, Locations.FindInstance("pr-review", repo, home, out _));
        Assert.Equal(inHome, Locations.FindInstance("local-only", repo, home, out _));
    }

    [Fact]
    public void Instances_can_be_given_as_a_path()
    {
        var file = FileAt("x", "configs", "custom.yaml");

        Assert.Equal(file, Locations.FindInstance(file, null, Dir("home"), out _));
    }

    [Fact]
    public void Missing_instance_reports_where_it_looked()
    {
        var repo = Dir("repo");

        Assert.Null(Locations.FindInstance("nope", repo, Dir("home"), out var searched));
        Assert.Contains(Path.Combine(repo, ".mcc", "instances", "nope.yaml"), searched);
        Assert.Equal(4, searched.Count);
    }

    [Fact]
    public void Telemetry_defaults_to_the_home_directory()
    {
        var home = Dir("home");

        Assert.Equal(Path.Combine(home, ".mcc", "telemetry"), Locations.TelemetryDirectory(null, null, home));
        Assert.Equal(Path.GetFullPath("env-dir"), Locations.TelemetryDirectory(null, "env-dir", home));
        Assert.Equal(Path.GetFullPath("opt-dir"), Locations.TelemetryDirectory("opt-dir", "env-dir", home));
    }
}

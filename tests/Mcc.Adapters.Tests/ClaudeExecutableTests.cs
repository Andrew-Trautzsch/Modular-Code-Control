using Mcc.Adapters.ClaudeCode;

namespace Mcc.Adapters.Tests;

public sealed class ClaudeExecutableTests : IDisposable
{
    private static readonly string ExeName = OperatingSystem.IsWindows() ? "claude.exe" : "claude";
    private readonly string _root = Path.Combine(Path.GetTempPath(), "mcc-tests", Guid.NewGuid().ToString("N"));

    public ClaudeExecutableTests() => Directory.CreateDirectory(_root);

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private string FakeInstall(string relativeDir)
    {
        var dir = Path.Combine(_root, relativeDir);
        Directory.CreateDirectory(dir);
        var path = Path.Combine(dir, ExeName);
        File.WriteAllText(path, "");
        return path;
    }

    [Fact]
    public void Finds_claude_on_path()
    {
        var expected = FakeInstall("bin");
        var path = string.Join(Path.PathSeparator, Path.Combine(_root, "empty"), Path.Combine(_root, "bin"));

        Assert.Equal(expected, ClaudeExecutable.Find(path, Path.Combine(_root, "home")));
    }

    [Fact]
    public void Falls_back_to_the_native_install_location_when_path_is_stale()
    {
        var expected = FakeInstall(Path.Combine("home", ".local", "bin"));

        Assert.Equal(expected, ClaudeExecutable.Find(Path.Combine(_root, "empty"), Path.Combine(_root, "home")));
    }

    [Fact]
    public void Path_wins_over_the_fallback()
    {
        var onPath = FakeInstall("bin");
        FakeInstall(Path.Combine("home", ".local", "bin"));

        Assert.Equal(onPath, ClaudeExecutable.Find(Path.Combine(_root, "bin"), Path.Combine(_root, "home")));
    }

    [Fact]
    public void Returns_null_when_not_installed()
    {
        Assert.Null(ClaudeExecutable.Find(null, Path.Combine(_root, "home")));
    }

    [Fact]
    public void Quoted_path_entries_work()
    {
        var expected = FakeInstall("my tools");

        Assert.Equal(expected, ClaudeExecutable.Find($"\"{Path.Combine(_root, "my tools")}\"", _root));
    }
}

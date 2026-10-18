using Mcc.Runner.Context;
using Mcc.Runner.Git;

namespace Mcc.Runner.Tests;

public class ChangeContextBuilderTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Clean_repo_compared_to_head_has_no_changes()
    {
        using var repo = await TempGitRepo.CreateAsync();
        var head = await repo.Write("a.txt", "one\n").CommitAllAsync();

        var change = await ChangeContextBuilder.BuildAsync(repo.Root, "HEAD", Ct);

        Assert.False(change.HasChanges);
        Assert.Equal(head, change.HeadSha);
        Assert.Equal(head, change.CommitSha);
        Assert.Equal(Path.GetFullPath(repo.Root), Path.GetFullPath(change.RepositoryRoot));
    }

    [Fact]
    public async Task Uncommitted_changes_are_reviewed_and_have_no_commit_sha()
    {
        using var repo = await TempGitRepo.CreateAsync();
        await repo.Write("src/a.cs", "line1\nline2\nline3\n").CommitAllAsync();
        repo.Write("src/a.cs", "line1\nCHANGED\nline3\n");

        var change = await ChangeContextBuilder.BuildAsync(repo.Root, "HEAD", Ct);

        Assert.Equal([new ChangedFile("src/a.cs", ChangeKind.Modified)], change.ChangedFiles);
        Assert.Null(change.CommitSha); // lines refer to the working tree, which no commit captures
        Assert.Contains("+CHANGED", change.Diff, StringComparison.Ordinal);
        Assert.True(change.IsInDiff("src/a.cs", 2, 2));
    }

    [Fact]
    public async Task Branch_compared_to_main_includes_commits_since_the_branch_point()
    {
        using var repo = await TempGitRepo.CreateAsync();
        await repo.Write("keep.txt", "k\n").Write("old.txt", "x\n").Write("gone.txt", "g\n").CommitAllAsync("base");
        await repo.RunAsync("checkout", "--quiet", "-b", "feature");
        repo.Write("new.txt", "n\n").Write("keep.txt", "k2\n").Delete("gone.txt");
        await repo.RunAsync("mv", "old.txt", "renamed.txt");
        var head = await repo.CommitAllAsync("feature work");

        var change = await ChangeContextBuilder.BuildAsync(repo.Root, "main", Ct);

        Assert.Equal(head, change.CommitSha); // clean working tree: lines refer to HEAD
        Assert.Equal("main", change.BaseRef);
        var byPath = change.ChangedFiles.ToDictionary(f => f.Path);
        Assert.Equal(ChangeKind.Added, byPath["new.txt"].Kind);
        Assert.Equal(ChangeKind.Modified, byPath["keep.txt"].Kind);
        Assert.Equal(ChangeKind.Deleted, byPath["gone.txt"].Kind);
        Assert.Equal(ChangeKind.Renamed, byPath["renamed.txt"].Kind);
        Assert.Equal("old.txt", byPath["renamed.txt"].OldPath);
    }

    [Fact]
    public async Task Changes_on_main_after_the_branch_point_are_not_included()
    {
        using var repo = await TempGitRepo.CreateAsync();
        await repo.Write("a.txt", "a\n").CommitAllAsync();
        await repo.RunAsync("checkout", "--quiet", "-b", "feature");
        await repo.Write("feature.txt", "f\n").CommitAllAsync();
        await repo.RunAsync("checkout", "--quiet", "main");
        await repo.Write("main-only.txt", "m\n").CommitAllAsync();
        await repo.RunAsync("checkout", "--quiet", "feature");

        var change = await ChangeContextBuilder.BuildAsync(repo.Root, "main", Ct);

        Assert.Equal(["feature.txt"], change.ChangedFiles.Select(f => f.Path));
    }

    [Fact]
    public async Task Untracked_files_are_not_included()
    {
        using var repo = await TempGitRepo.CreateAsync();
        await repo.Write("a.txt", "a\n").CommitAllAsync();
        repo.Write("untracked.txt", "u\n");

        var change = await ChangeContextBuilder.BuildAsync(repo.Root, "HEAD", Ct);

        Assert.False(change.HasChanges);
    }

    [Fact]
    public async Task Works_from_a_subdirectory_and_with_spaces_in_names()
    {
        using var repo = await TempGitRepo.CreateAsync();
        await repo.Write("docs/my notes.md", "a\n").CommitAllAsync();
        repo.Write("docs/my notes.md", "b\n");

        var change = await ChangeContextBuilder.BuildAsync(Path.Combine(repo.Root, "docs"), "HEAD", Ct);

        Assert.Equal("docs/my notes.md", change.ChangedFiles.Single().Path);
        Assert.True(change.IsInDiff("docs/my notes.md", 1, 1));
    }

    [Fact]
    public async Task Repository_name_comes_from_the_origin_remote()
    {
        using var repo = await TempGitRepo.CreateAsync();
        await repo.Write("a.txt", "a\n").CommitAllAsync();
        await repo.RunAsync("remote", "add", "origin", "https://github.com/acme/widgets.git");

        Assert.Equal("acme/widgets", (await ChangeContextBuilder.BuildAsync(repo.Root, "HEAD", Ct)).Repository);
    }

    [Theory]
    [InlineData("does-not-exist")]
    [InlineData("--output=evil.txt")]
    [InlineData("")]
    public async Task Bad_base_refs_are_rejected(string baseRef)
    {
        using var repo = await TempGitRepo.CreateAsync();
        await repo.Write("a.txt", "a\n").CommitAllAsync();

        await Assert.ThrowsAsync<GitException>(() => ChangeContextBuilder.BuildAsync(repo.Root, baseRef, Ct));
        Assert.False(File.Exists(Path.Combine(repo.Root, "evil.txt")));
    }

    [Fact]
    public async Task Repo_without_commits_is_an_error()
    {
        using var repo = await TempGitRepo.CreateAsync();

        var ex = await Assert.ThrowsAsync<GitException>(() => ChangeContextBuilder.BuildAsync(repo.Root, "HEAD", Ct));
        Assert.Contains("no commits", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Directory_outside_a_repo_is_an_error()
    {
        var dir = Directory.CreateTempSubdirectory("mcc-norepo-").FullName;
        try
        {
            await Assert.ThrowsAsync<GitException>(() => ChangeContextBuilder.BuildAsync(dir, "HEAD", Ct));
        }
        finally
        {
            Directory.Delete(dir);
        }
    }

    [Fact]
    public void Parses_name_status_output()
    {
        var files = ChangeContextBuilder.ParseNameStatus("M\0a.cs\0A\0b.cs\0R095\0old.cs\0new.cs\0D\0c.cs\0");

        Assert.Equal(
            [
                new ChangedFile("a.cs", ChangeKind.Modified),
                new ChangedFile("b.cs", ChangeKind.Added),
                new ChangedFile("new.cs", ChangeKind.Renamed, "old.cs"),
                new ChangedFile("c.cs", ChangeKind.Deleted),
            ],
            files);
    }

    [Theory]
    [InlineData("https://github.com/acme/widgets.git", "acme/widgets")]
    [InlineData("https://github.com/acme/widgets", "acme/widgets")]
    [InlineData("git@github.com:acme/widgets.git", "acme/widgets")]
    [InlineData("ssh://git@github.com/acme/widgets.git", "acme/widgets")]
    [InlineData("not a url", null)]
    public void Parses_repository_names(string url, string? expected) =>
        Assert.Equal(expected, ChangeContextBuilder.ParseRepositoryName(url));
}

using System.Net;
using System.Text;

namespace Mcc.GitHub.Tests;

public sealed class GitHubRepositoryWriterTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly GitHubRepository Repo = new(FakeGitRepository.Owner, FakeGitRepository.Name);

    private static FakeGitRepository Seed() => new(new Dictionary<string, string>
    {
        ["README.md"] = "# Tools\n",
        ["tools/review/tool.yaml"] = "id: review\nversion: 1.0.0\n",
        ["tools/review/SKILL.md"] = "Old instructions.\n",
        ["tools/review/scripts/old.py"] = "print('old')\n",
        ["tools/review/.gitkeep"] = "",
        ["tools/other/tool.yaml"] = "id: other\n",
    });

    private static GitHubRepositoryWriter Writer(FakeGitRepository repo) => new(new HttpClient(repo), new Uri("https://api.test"), "t");

    private static RepositoryFile Text(string path, string content) => new(path, Encoding.UTF8.GetBytes(content));

    private static ProposedChange Change(params RepositoryFile[] files) => new(
        "mcc/tools/review-1.1.0", "Promote review 1.1.0", "Promote review to 1.1.0", "Opened by MCC.", files,
        ReplaceDirectory: "tools/review", IsManaged: path => !path.Split('/').Any(s => s.StartsWith('.')));

    [Fact]
    public async Task Opens_a_pull_request_with_one_commit_replacing_the_directory()
    {
        var repo = Seed();
        var mainBefore = repo.Refs["main"];

        var pr = await Writer(repo).ProposeAsync(Repo, "main", Change(
            Text("tools/review/tool.yaml", "id: review\r\nversion: 1.1.0\r\n"),
            Text("tools/review/SKILL.md", "﻿New instructions.\r\n")), Ct);

        Assert.Equal(1, pr.Number);
        Assert.False(pr.Reused);
        Assert.Equal("https://github.com/octo/tools-repo/pull/1", pr.Url);
        var (number, head, @base, title, _) = Assert.Single(repo.Pulls);
        Assert.Equal(("mcc/tools/review-1.1.0", "main", "Promote review to 1.1.0"), (head, @base, title));

        var files = repo.Files("mcc/tools/review-1.1.0");
        Assert.Equal("id: review\nversion: 1.1.0\n", files["tools/review/tool.yaml"]); // LF, as the repo stores text
        Assert.Equal("New instructions.\n", files["tools/review/SKILL.md"]); // no BOM
        Assert.DoesNotContain("tools/review/scripts/old.py", files.Keys); // not in the new version
        Assert.Contains("tools/review/.gitkeep", files.Keys); // not part of the tool, so left alone
        Assert.Equal("id: other\n", files["tools/other/tool.yaml"]);
        Assert.Equal("# Tools\n", files["README.md"]);

        Assert.Equal(mainBefore, repo.Refs["main"]);
        Assert.Equal([mainBefore], repo.Commit("mcc/tools/review-1.1.0").Parents);
    }

    [Fact]
    public async Task Proposing_what_the_base_branch_already_has_opens_nothing()
    {
        var repo = Seed();

        var pr = await Writer(repo).ProposeAsync(Repo, "main", Change(
            Text("tools/review/tool.yaml", "id: review\r\nversion: 1.0.0\r\n"),
            Text("tools/review/SKILL.md", "Old instructions.\n"),
            Text("tools/review/scripts/old.py", "print('old')\n")), Ct);

        Assert.True(pr.IsNoChanges);
        Assert.Empty(repo.Pulls);
        Assert.Equal(["main"], repo.Refs.Keys);
    }

    [Fact]
    public async Task Proposing_again_updates_the_branch_and_reuses_the_open_pull_request()
    {
        var repo = Seed();
        var writer = Writer(repo);
        await writer.ProposeAsync(Repo, "main", Change(Text("tools/review/tool.yaml", "v1\n")), Ct);

        var again = await writer.ProposeAsync(Repo, "main", Change(Text("tools/review/tool.yaml", "v2\n")), Ct);

        Assert.True(again.Reused);
        Assert.Equal(1, again.Number);
        Assert.Single(repo.Pulls);
        Assert.Equal("v2\n", repo.Files("mcc/tools/review-1.1.0")["tools/review/tool.yaml"]);
        Assert.Equal([repo.Refs["main"]], repo.Commit("mcc/tools/review-1.1.0").Parents); // still one commit on main
    }

    [Fact]
    public async Task Binary_files_are_uploaded_as_blobs_and_modes_are_kept()
    {
        var repo = Seed();
        repo.SetMode("main", "tools/review/scripts/old.py", "100755");
        var bytes = new byte[] { 0, 1, 2, 0xFF };

        await Writer(repo).ProposeAsync(Repo, "main", Change(
            Text("tools/review/scripts/old.py", "print('new')\r\n"),
            new RepositoryFile("tools/review/data.bin", bytes)), Ct);

        Assert.Contains(repo.Calls, c => c is ("POST", var p) && p.EndsWith("/git/blobs", StringComparison.Ordinal));
        Assert.Equal(bytes, repo.FileBytes("mcc/tools/review-1.1.0", "tools/review/data.bin"));
        Assert.Equal("100755", repo.Mode("mcc/tools/review-1.1.0", "tools/review/scripts/old.py"));
    }

    [Fact]
    public async Task Missing_permissions_say_what_the_token_needs()
    {
        var repo = Seed();
        repo.Failures["/git/commits"] = HttpStatusCode.Forbidden;

        var ex = await Assert.ThrowsAsync<GitHubApiException>(() =>
            Writer(repo).ProposeAsync(Repo, "main", Change(Text("tools/review/tool.yaml", "x\n")), Ct));

        Assert.Equal(HttpStatusCode.Forbidden, ex.Status);
        Assert.Contains("Contents and Pull requests", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_unknown_base_branch_is_an_error()
    {
        var ex = await Assert.ThrowsAsync<GitHubApiException>(() =>
            Writer(Seed()).ProposeAsync(Repo, "develop", Change(Text("tools/review/tool.yaml", "x\n")), Ct));

        Assert.Equal(HttpStatusCode.NotFound, ex.Status);
    }

    [Fact]
    public async Task Reads_the_default_branch()
    {
        var repo = Seed();
        repo.DefaultBranch = "trunk";

        Assert.Equal("trunk", await Writer(repo).GetDefaultBranchAsync(Repo, Ct));
    }

    [Theory]
    [InlineData("Andrew-Trautzsch/Modular-Code-Control", true)]
    [InlineData("octo/repo.js", true)]
    [InlineData("octo", false)]
    [InlineData("octo/repo/extra", false)]
    [InlineData("../repo", false)]
    [InlineData("", false)]
    public void Repository_names_are_parsed_strictly(string value, bool valid) =>
        Assert.Equal(valid, GitHubRepository.TryParse(value, out _));
}
